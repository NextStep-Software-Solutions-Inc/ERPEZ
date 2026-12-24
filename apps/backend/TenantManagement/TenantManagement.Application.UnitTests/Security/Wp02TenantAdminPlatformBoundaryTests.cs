using ERPEZ.TenantManagement.Domain.Constants;
using ERPEZ.TenantManagement.Domain.Entities;
using ERPEZ.TenantManagement.Domain.Enums;
using ERPEZ.TenantManagement.Infrastructure.Persistence;
using ERPEZ.TenantManagement.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace ERPEZ.TenantManagement.Application.UnitTests.Security;

/// <summary>
/// WP-0.2: Tenant Administrator must never satisfy platform.tenants.manage or admin.tenants.manage.
/// </summary>
public class Wp02TenantAdminPlatformBoundaryTests : IDisposable
{
    private readonly ApplicationDbContext dbContext;
    private readonly MemoryCache memoryCache = new(new MemoryCacheOptions());

    public Wp02TenantAdminPlatformBoundaryTests()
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
    public async Task TenantAdministrator_ShouldNotSatisfyPlatformTenantsManageOrAdminTenantsManage()
    {
        var tenantId = Guid.NewGuid();
        var role = new Role { Id = Guid.NewGuid(), Name = "Tenant Administrator", Scope = RoleScope.Tenant, IsSystemRole = true };
        dbContext.Tenants!.Add(new Tenant { Id = tenantId, Name = "Agency A" });
        dbContext.Roles!.Add(role);
        dbContext.TenantMembers!.Add(new TenantMember
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ExternalIdentityId = "tenant-admin-1",
            UserId = "tenant-admin-1",
            Email = "admin@agency-a.gov.ph",
            Status = Status.Active,
            RoleAssignments = [new TenantMemberRoleAssignment { RoleId = role.Id }]
        });
        await dbContext.SaveChangesAsync();

        var service = new UserAuthorizationService(dbContext, memoryCache);

        (await service.HasPermissionAsync("tenant-admin-1", tenantId, PlatformPermissions.tenantsManage)).Should().BeFalse();
        (await service.HasPermissionAsync("tenant-admin-1", tenantId, "admin.tenants.manage")).Should().BeFalse();
        (await service.HasPermissionAsync("tenant-admin-1", tenantId, TenantPermissions.membersManage)).Should().BeTrue();
    }
}
