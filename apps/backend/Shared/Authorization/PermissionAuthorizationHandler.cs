using System.Security.Claims;
using ERPEZ.Shared.Constants;
using ERPEZ.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Shared.Authorization;

/// <summary>
/// Authorization handler that validates functional permissions via IUserAuthorizationService.
/// Enforces the global fail-closed security invariant.
/// </summary>
public class PermissionAuthorizationHandler(
    IUserAuthorizationService authorizationService,
    ITenantContextService tenantContext,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null,
    Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
    ILogger<PermissionAuthorizationHandler>? logger = null) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        // 1. Resolve External Identity (Keycloak sub claim)
        var externalIdentityId = context.User.FindFirstValue(ClaimTypes.NameIdentifier) 
            ?? context.User.FindFirstValue("sub");

        if (string.IsNullOrWhiteSpace(externalIdentityId))
        {
            // Fail closed: No authenticated subject found
            return;
        }

        // 2. SuperAdmin / Platform Administrator verified identity check
        var isSuperAdminClaim = context.User.FindFirstValue("is_super_admin") 
            ?? context.User.FindFirstValue("super_admin")
            ?? context.User.FindFirstValue("is_platform_admin");

        var userRole = context.User.FindFirstValue(ClaimTypes.Role) ?? context.User.FindFirstValue("role");
        // Check active operating role header (from Operating Role Switcher)
        string? activeOperatingRole = null;
        if (httpContextAccessor?.HttpContext?.Request.Headers.TryGetValue("X-Operating-Role", out var opRoleHeader) == true)
        {
            activeOperatingRole = opRoleHeader.FirstOrDefault()?.Trim();
        }

        // Identity is resolved from signed token claims only; client-supplied identity headers are never trusted.
        var isPlatformAdminByEmail = PlatformAdminEmailPolicy.IsConfiguredPlatformAdmin(context.User, configuration);

        var isVerifiedPlatformAdmin = isPlatformAdminByEmail ||
            (bool.TryParse(isSuperAdminClaim, out var isSuperAdmin) && isSuperAdmin) ||
            context.User.IsInRole("SuperAdmin") ||
            context.User.IsInRole("Platform Administrator") ||
            context.User.IsInRole("platform_administrator") ||
            string.Equals(userRole, "Platform Administrator", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(userRole, "platform_administrator", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(userRole, "SuperAdmin", StringComparison.OrdinalIgnoreCase);

        // Operating as Platform Administrator is only permitted if caller's identity is verified as a platform admin.
        // WP-0.2: Platform Administrator bypass is strictly limited to explicit platform permissions and the explicit
        // read-only support allowlist. Statutory tenant approvals and all tenant mutation/manage permissions never bypass.
        var isOperatingAsPlatformAdmin = isVerifiedPlatformAdmin &&
            (string.IsNullOrWhiteSpace(activeOperatingRole) || string.Equals(activeOperatingRole, "Platform Administrator", StringComparison.OrdinalIgnoreCase));

        if (isOperatingAsPlatformAdmin && !Permissions.IsStatutoryTenantApprovalPermission(requirement.Permission))
        {
            if (Permissions.IsPlatformPermission(requirement.Permission))
            {
                context.Succeed(requirement);
                return;
            }

            if (Permissions.IsPlatformSupportReadOnlyAllowed(requirement.Permission))
            {
                var resourceId = ResolveResourceIdentifier(httpContextAccessor?.HttpContext);
                logger?.LogInformation(
                    "PlatformSupportReadOnlyAccess ActorSub={ActorSub} TenantId={TenantId} Permission={Permission} ResourceId={ResourceId} TimestampUtc={TimestampUtc}",
                    externalIdentityId,
                    tenantContext.TenantId,
                    requirement.Permission,
                    resourceId,
                    DateTime.UtcNow);
                context.Succeed(requirement);
                return;
            }
        }

        // 3. Resolve Tenant Context
        var activeTenantId = tenantContext.TenantId;

        var orgRole = context.User.FindFirstValue("org_role");
        var claimTenantRaw = context.User.FindFirstValue("tenant_id") ?? context.User.FindFirstValue("tenantId");
        var isTokenScopedToActiveTenant = activeTenantId.HasValue &&
                                          Guid.TryParse(claimTenantRaw, out var claimTenantId) &&
                                          claimTenantId == activeTenantId.Value;

        // Workspace System Administrator & Tenant Administrator Role Authority:
        // Caller MUST actually possess a tenant-scoped administrator role for the active tenant
        // before honoring an administrative operating role from the X-Operating-Role header.
        // WP-0.2: Platform Administrator is intentionally excluded here so platform accounts cannot
        // bypass tenant-admin workspace mutation permissions (tenant.members.manage, admin.roles.manage, etc.).
        var userPossessesAdminRole = isTokenScopedToActiveTenant &&
                                     (context.User.IsInRole("System Administrator") ||
                                      context.User.IsInRole("Tenant Administrator") ||
                                      string.Equals(userRole, "System Administrator", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(userRole, "Tenant Administrator", StringComparison.OrdinalIgnoreCase) ||
                                      ERPEZ.Shared.Constants.RoleConstants.IsAnyAdmin(orgRole));

        var isWorkspaceOrTenantAdmin = userPossessesAdminRole &&
            (string.IsNullOrWhiteSpace(activeOperatingRole) ||
             string.Equals(activeOperatingRole, "System Administrator", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(activeOperatingRole, "Tenant Administrator", StringComparison.OrdinalIgnoreCase));

        if (isWorkspaceOrTenantAdmin &&
            (requirement.Permission == "tenant.members.manage" ||
             requirement.Permission == "tenant.members.view" ||
             requirement.Permission == "tenant.workspace.view" ||
             requirement.Permission == "tenant.roles.view" ||
             requirement.Permission == "tenant.roles.manage" ||
             requirement.Permission == ERPEZ.Shared.Constants.Permissions.Admin.membersManage ||
             requirement.Permission == ERPEZ.Shared.Constants.Permissions.Admin.rolesManage ||
             requirement.Permission == ERPEZ.Shared.Constants.Permissions.Admin.operationalRolesManage ||
             requirement.Permission == ERPEZ.Shared.Constants.Permissions.Planning.viewGlobalDashboard ||
             requirement.Permission == ERPEZ.Shared.Constants.Permissions.Planning.viewOfficeDashboard))
        {
            context.Succeed(requirement);
            return;
        }

        // 4. Validate Permission via cached Authorization Service
        var hasPermission = await authorizationService.HasPermissionAsync(
            externalIdentityId, 
            activeTenantId, 
            requirement.Permission);

        if (!hasPermission &&
            string.Equals(requirement.Permission, ERPEZ.Shared.Constants.Permissions.Planning.viewOfficeDashboard, StringComparison.OrdinalIgnoreCase))
        {
            hasPermission = await authorizationService.HasPermissionAsync(
                externalIdentityId,
                activeTenantId,
                ERPEZ.Shared.Constants.Permissions.Planning.viewGlobalDashboard);
        }

        if (hasPermission)
        {
            context.Succeed(requirement);
        }
        // Otherwise, fail closed (do not succeed requirement)
    }

    private static string? ResolveResourceIdentifier(Microsoft.AspNetCore.Http.HttpContext? httpContext)
    {
        var routeValues = httpContext?.GetRouteData()?.Values;
        if (routeValues == null)
        {
            return null;
        }

        foreach (var key in new[] { "id", "projectId", "documentId", "resolutionId", "scheduleId", "contractId", "noaId", "ntpId" })
        {
            if (routeValues.TryGetValue(key, out var val) && val != null)
            {
                var str = val.ToString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    return $"{key}={str}";
                }
            }
        }

        return null;
    }
}
