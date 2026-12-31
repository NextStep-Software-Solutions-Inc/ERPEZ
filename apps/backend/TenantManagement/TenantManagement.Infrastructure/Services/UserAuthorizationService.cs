using System.Collections.Concurrent;
using System.Security.Claims;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Interfaces;
using ERPEZ.TenantManagement.Domain.Constants;
using ERPEZ.TenantManagement.Domain.Enums;
using ERPEZ.TenantManagement.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ERPEZ.TenantManagement.Infrastructure.Services;

/// <summary>
/// Implementation of IUserAuthorizationService utilizing TenantManagement DB and IMemoryCache.
/// Resolves permissions in-memory via TenantManagementPermissionsRegistry without permission database tables.
/// Enforces fail-closed validation, cross-tenant isolation, and local node cache invalidation.
/// </summary>
public class UserAuthorizationService(
    ApplicationDbContext dbContext,
    IMemoryCache memoryCache,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null,
    Microsoft.Extensions.Configuration.IConfiguration? configuration = null) : IUserAuthorizationService
{
    private const string cacheKeyPrefix = "perms:";
    private static readonly TimeSpan slidingExpiration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan absoluteExpiration = TimeSpan.FromMinutes(15);
    // Tracks every operating-role variant cached per identity so invalidation clears all of them.
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> trackedCacheKeys = new();

    public async Task<bool> HasPermissionAsync(
        string externalIdentityId,
        Guid? tenantId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(externalIdentityId) || string.IsNullOrWhiteSpace(permission))
        {
            // Fail closed
            return false;
        }

        var permissions = await GetPermissionsAsync(externalIdentityId, tenantId, cancellationToken);
        if (permissions.Contains(permission))
        {
            return true;
        }

        // Legacy / scoped permission equivalence
        if (permission.Equals("admin.members.manage", StringComparison.OrdinalIgnoreCase) && permissions.Contains(TenantPermissions.membersManage))
            return true;
        if (permission.Equals(TenantPermissions.membersManage, StringComparison.OrdinalIgnoreCase) && permissions.Contains("admin.members.manage"))
            return true;
        if (permission.Equals("admin.roles.manage", StringComparison.OrdinalIgnoreCase) && permissions.Contains(TenantPermissions.rolesManage))
            return true;
        if (permission.Equals(TenantPermissions.rolesManage, StringComparison.OrdinalIgnoreCase) && permissions.Contains("admin.roles.manage"))
            return true;
        // WP-0.2: admin.tenants.manage <-> platform.tenants.manage equivalence removed to prevent tenant-to-platform escalation.

        return false;
    }

    public async Task<IReadOnlySet<string>> GetPermissionsAsync(
        string externalIdentityId,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(externalIdentityId))
        {
            // Fail closed
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        string? activeOperatingRole = null;
        if (httpContextAccessor?.HttpContext?.Request.Headers.TryGetValue("X-Operating-Role", out var opRoleHeader) == true)
        {
            activeOperatingRole = opRoleHeader.FirstOrDefault()?.Trim();
        }

        // The active operating role changes the effective permission set, so it must be part of the cache key.
        var tenantKey = tenantId?.ToString() ?? "platform";
        var cacheKey = BuildCacheKey(tenantKey, externalIdentityId, activeOperatingRole);

        if (memoryCache.TryGetValue(cacheKey, out HashSet<string>? cachedPerms) && cachedPerms != null)
        {
            return cachedPerms;
        }

        var permissionsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Resolve caller email from signed token claims only; client-supplied identity headers are never trusted.
        var callerEmail = httpContextAccessor?.HttpContext?.User.FindFirstValue(ClaimTypes.Email)
            ?? httpContextAccessor?.HttpContext?.User.FindFirstValue("email")
            ?? httpContextAccessor?.HttpContext?.User.FindFirstValue("primary_email_address");
        var normalizedCallerEmail = callerEmail?.Trim().ToLowerInvariant();

        // 1. Resolve Platform Scope Roles (if any active platform role assignment exists)
        var platformRoles = await dbContext.TenantMembers!
            .AsNoTracking()
            .Where(tm => (tm.ExternalIdentityId == externalIdentityId ||
                          tm.UserId == externalIdentityId ||
                          (!string.IsNullOrEmpty(normalizedCallerEmail) && tm.Email.ToLower() == normalizedCallerEmail)) &&
                         tm.Status == Status.Active &&
                         !tm.IsDeleted)
            .SelectMany(tm => tm.RoleAssignments)
            .Select(ra => ra.Role)
            .Where(r => !r.IsDeleted && r.Scope == RoleScope.Platform)
            .Select(r => r.Name)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (platformRoles.Count > 0)
        {
            var platformPerms = TenantManagementPermissionsRegistry.GetPermissionsForRoles(platformRoles);
            foreach (var p in platformPerms)
            {
                permissionsSet.Add(p);
            }
        }

        // 2. Resolve Tenant Scope Roles (strictly isolated to the requested tenantId)
        if (tenantId.HasValue)
        {
            var assignedTenantRoles = await dbContext.TenantMembers!
                .AsNoTracking()
                .Where(tm => (tm.ExternalIdentityId == externalIdentityId ||
                              tm.UserId == externalIdentityId ||
                              (!string.IsNullOrEmpty(normalizedCallerEmail) && tm.Email.ToLower() == normalizedCallerEmail)) &&
                             tm.TenantId == tenantId.Value &&
                             tm.Status == Status.Active &&
                             !tm.IsDeleted)
                .SelectMany(tm => tm.RoleAssignments)
                .Select(ra => ra.Role)
                .Where(r => !r.IsDeleted && r.Scope == RoleScope.Tenant)
                .Select(r => new { r.Name, r.Permissions })
                .ToListAsync(cancellationToken);

            // Resolve permissions from hardcoded registry
            var roleNames = assignedTenantRoles.Select(r => r.Name);
            var registryPermissions = TenantManagementPermissionsRegistry.GetPermissionsForRoles(roleNames);
            foreach (var p in registryPermissions)
            {
                permissionsSet.Add(p);
            }

            // Append custom role permissions if defined
            foreach (var role in assignedTenantRoles)
            {
                if (role.Permissions != null && role.Permissions.Count > 0)
                {
                    foreach (var p in role.Permissions)
                    {
                        permissionsSet.Add(p);
                    }
                }
            }

            // Operating Role Authority (System Administrator / Tenant Administrator or platform admin operating in tenant)
            var isConfiguredPlatformAdmin = PlatformAdminEmailPolicy.IsConfiguredPlatformAdmin(httpContextAccessor?.HttpContext?.User, configuration);

            var isBoundedRole = !string.IsNullOrWhiteSpace(activeOperatingRole) &&
                                !string.Equals(activeOperatingRole, "Platform Administrator", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(activeOperatingRole, "System Administrator", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(activeOperatingRole, "Tenant Administrator", StringComparison.OrdinalIgnoreCase);

            var userHasVerifiedAdminRole = assignedTenantRoles.Any(r =>
                string.Equals(r.Name, "Tenant Administrator", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Name, "System Administrator", StringComparison.OrdinalIgnoreCase)) ||
                platformRoles.Any(r => string.Equals(r, "Platform Administrator", StringComparison.OrdinalIgnoreCase)) ||
                isConfiguredPlatformAdmin;

            var isPrivilegedAdmin = userHasVerifiedAdminRole && !isBoundedRole &&
                (string.IsNullOrWhiteSpace(activeOperatingRole) ||
                 string.Equals(activeOperatingRole, "System Administrator", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(activeOperatingRole, "Tenant Administrator", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(activeOperatingRole, "Platform Administrator", StringComparison.OrdinalIgnoreCase));

            if (isPrivilegedAdmin)
            {
                foreach (var p in TenantPermissions.all)
                {
                    permissionsSet.Add(p);
                }
            }
        }

        var cacheOptions = new MemoryCacheEntryOptions
        {
            SlidingExpiration = slidingExpiration,
            AbsoluteExpirationRelativeToNow = absoluteExpiration
        };

        memoryCache.Set(cacheKey, permissionsSet, cacheOptions);

        return permissionsSet;
    }

    public void InvalidateUserPermissions(string externalIdentityId, Guid? tenantId)
    {
        if (string.IsNullOrWhiteSpace(externalIdentityId))
        {
            return;
        }

        var tenantKey = tenantId?.ToString() ?? "platform";
        RemoveTrackedKeys(tenantKey, externalIdentityId);

        // Also invalidate platform cache if tenant-scoped
        if (tenantId.HasValue)
        {
            RemoveTrackedKeys("platform", externalIdentityId);
        }
    }

    private string BuildCacheKey(string tenantKey, string externalIdentityId, string? activeOperatingRole)
    {
        var roleKey = string.IsNullOrWhiteSpace(activeOperatingRole)
            ? "none"
            : activeOperatingRole.Trim().ToLowerInvariant();
        var cacheKey = $"{cacheKeyPrefix}{tenantKey}:{externalIdentityId}:{roleKey}";

        trackedCacheKeys.GetOrAdd(BuildIdentityKey(tenantKey, externalIdentityId), _ => new ConcurrentDictionary<string, byte>())
            .TryAdd(cacheKey, 0);

        return cacheKey;
    }

    private void RemoveTrackedKeys(string tenantKey, string externalIdentityId)
    {
        if (trackedCacheKeys.TryRemove(BuildIdentityKey(tenantKey, externalIdentityId), out var keys))
        {
            foreach (var key in keys.Keys)
            {
                memoryCache.Remove(key);
            }
        }
    }

    private static string BuildIdentityKey(string tenantKey, string externalIdentityId) =>
        $"{tenantKey}:{externalIdentityId}";
}
