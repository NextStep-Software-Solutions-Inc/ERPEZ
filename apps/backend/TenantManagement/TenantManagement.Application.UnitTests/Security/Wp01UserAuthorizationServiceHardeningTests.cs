using System.Security.Claims;
using ERPEZ.TenantManagement.Domain.Entities;
using ERPEZ.TenantManagement.Domain.Enums;
using ERPEZ.TenantManagement.Infrastructure.Persistence;
using ERPEZ.TenantManagement.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace ERPEZ.TenantManagement.Application.UnitTests.Security;

/// <summary>
/// WP-0.1: Tenant Management authorization must not honor hardcoded identities or
/// client-supplied identity headers, and must cache permissions per operating role.
/// </summary>
public class Wp01UserAuthorizationServiceHardeningTests : IDisposable
{
    private readonly ApplicationDbContext dbContext;
    private readonly MemoryCache memoryCache = new(new MemoryCacheOptions());

    public Wp01UserAuthorizationServiceHardeningTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        dbContext = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        dbContext.Database.EnsureDeleted();
        dbContext.Dispose();
        memoryCache.Dispose();
    }

    [Fact]
    public async Task DevSuperAdminIdentifier_WithoutAssignedRoles_ShouldReceiveNoPermissions()
    {
        var service = new UserAuthorizationService(dbContext, memoryCache);

        var permissions = await service.GetPermissionsAsync("dev_superadmin", null);

        permissions.Should().BeEmpty("a hardcoded subject identifier must never bypass role resolution");
    }

    [Fact]
    public async Task SpoofedUserEmailHeader_ShouldNotResolveAnotherMembersPlatformRole()
    {
        await SeedPlatformAdministratorAsync("real-platform-admin", "platform.admin@erpez.dev");
        var accessor = CreateAccessor("attacker-sub", headers: new() { ["X-User-Email"] = "platform.admin@erpez.dev" });
        var service = new UserAuthorizationService(dbContext, memoryCache, accessor);

        var permissions = await service.GetPermissionsAsync("attacker-sub", null);

        permissions.Should().BeEmpty("identity must come from token claims, not the X-User-Email header");
    }

    [Fact]
    public async Task PlatformAdministrator_ResolvedByOwnIdentity_ShouldStillReceivePlatformPermissions()
    {
        await SeedPlatformAdministratorAsync("real-platform-admin", "platform.admin@erpez.dev");
        var service = new UserAuthorizationService(dbContext, memoryCache, CreateAccessor("real-platform-admin"));

        var permissions = await service.GetPermissionsAsync("real-platform-admin", null);

        permissions.Should().NotBeEmpty("legitimate platform role assignments must keep working");
    }

    [Fact]
    public async Task DifferentOperatingRoles_ShouldBeCachedSeparatelyAndInvalidatedTogether()
    {
        var tenantId = Guid.NewGuid();
        const string identity = "multi-role-user";

        var defaultService = new UserAuthorizationService(dbContext, memoryCache, CreateAccessor(identity));
        var boundedService = new UserAuthorizationService(
            dbContext, memoryCache, CreateAccessor(identity, new() { ["X-Operating-Role"] = "Planning Officer" }));

        await defaultService.GetPermissionsAsync(identity, tenantId);
        await boundedService.GetPermissionsAsync(identity, tenantId);

        memoryCache.TryGetValue($"perms:{tenantId}:{identity}:none", out _).Should().BeTrue();
        memoryCache.TryGetValue($"perms:{tenantId}:{identity}:planning officer", out _).Should().BeTrue(
            "switching the operating role must not reuse a cached permission set from another role");

        defaultService.InvalidateUserPermissions(identity, tenantId);

        memoryCache.TryGetValue($"perms:{tenantId}:{identity}:none", out _).Should().BeFalse();
        memoryCache.TryGetValue($"perms:{tenantId}:{identity}:planning officer", out _).Should().BeFalse();
    }

    private async Task SeedPlatformAdministratorAsync(string externalIdentityId, string email)
    {
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Platform Tenant" };
        var platformRole = new Role
        {
            Id = Guid.NewGuid(),
            Name = "Platform Administrator",
            Scope = RoleScope.Platform,
            IsSystemRole = true
        };

        dbContext.Tenants!.Add(tenant);
        dbContext.Roles!.Add(platformRole);
        dbContext.TenantMembers!.Add(new TenantMember
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            ExternalIdentityId = externalIdentityId,
            UserId = externalIdentityId,
            Email = email,
            Status = Status.Active,
            RoleAssignments = [new TenantMemberRoleAssignment { RoleId = platformRole.Id }]
        });

        await dbContext.SaveChangesAsync();
    }

    private static IHttpContextAccessor CreateAccessor(string subject, Dictionary<string, string>? headers = null)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], "TestAuth"))
        };

        foreach (var (name, value) in headers ?? [])
        {
            httpContext.Request.Headers[name] = value;
        }

        return new FixedHttpContextAccessor(httpContext);
    }

    /// <summary>
    /// The framework HttpContextAccessor shares a static AsyncLocal, so tests that need two
    /// independent request contexts at once use this isolated accessor instead.
    /// </summary>
    private sealed class FixedHttpContextAccessor(HttpContext httpContext) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = httpContext;
    }
}
