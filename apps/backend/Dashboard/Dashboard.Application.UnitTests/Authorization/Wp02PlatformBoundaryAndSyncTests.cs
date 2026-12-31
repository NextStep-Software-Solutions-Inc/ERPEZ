using System.Data;
using System.Security.Claims;
using ERPEZ.Domain.Entities.AMS;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Constants;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.2 (v2): explicit Platform Admin read-only allowlist, hard block on statutory tenant approvals
/// and tenant-admin workspace mutation permissions, System Administrator operational boundary,
/// assignment-aware manifest integrity, live DB target verification, concurrency lock policy,
/// and pre-commit durable audit failure safety.
/// </summary>
public class Wp02PlatformBoundaryAndSyncTests
{
    private readonly Mock<IUserAuthorizationService> authServiceMock = new();
    private readonly Mock<ITenantContextService> tenantContextMock = new();
    private readonly Guid tenantId = Guid.NewGuid();

    public Wp02PlatformBoundaryAndSyncTests()
    {
        tenantContextMock.Setup(t => t.TenantId).Returns(tenantId);
        authServiceMock
            .Setup(a => a.HasPermissionAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
    }

    [Theory]
    [InlineData(Permissions.Procurement.bacManage)]
    [InlineData(Permissions.Procurement.poManage)]
    [InlineData(Permissions.Procurement.contractManage)]
    [InlineData(Permissions.Procurement.ntpManage)]
    [InlineData(Permissions.Procurement.directAcquisitionManage)]
    [InlineData(Permissions.Procurement.awardApprove)]
    [InlineData(Permissions.Procurement.contractApprove)]
    [InlineData(Permissions.Procurement.ntpIssue)]
    [InlineData(Permissions.Procurement.directAcquisitionApprove)]
    [InlineData("tenant.members.manage")]
    [InlineData("tenant.roles.manage")]
    [InlineData(Permissions.Admin.membersManage)]
    [InlineData(Permissions.Admin.rolesManage)]
    [InlineData(Permissions.Admin.operationalRolesManage)]
    public async Task PlatformAdmin_CannotBypassTenantManagementWorkspaceAdminOrStatutoryApprovalPermissions(string permission)
    {
        var handler = new PermissionAuthorizationHandler(authServiceMock.Object, tenantContextMock.Object);
        var principal = CreatePlatformAdminPrincipal();
        var ctx = new AuthorizationHandlerContext([new PermissionRequirement(permission)], principal, null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeFalse($"Platform Admin must not bypass '{permission}'");
    }

    [Theory]
    [InlineData("tenant.members.manage", "Platform Administrator")]
    [InlineData("tenant.roles.manage", "Platform Administrator")]
    [InlineData(Permissions.Admin.rolesManage, "System Administrator")]
    [InlineData(Permissions.Admin.membersManage, "Tenant Administrator")]
    public async Task PlatformAdmin_WithOperatingRoleHeader_StillCannotBypassTenantAdminMutationPermissions(
        string permission,
        string operatingRoleHeader)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Operating-Role"] = operatingRoleHeader;

        var handler = new PermissionAuthorizationHandler(
            authServiceMock.Object,
            tenantContextMock.Object,
            new HttpContextAccessor { HttpContext = httpContext });

        var ctx = new AuthorizationHandlerContext(
            [new PermissionRequirement(permission)],
            CreatePlatformAdminPrincipal(),
            null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeFalse(
            $"Platform Admin without a tenant-scoped admin role must not bypass '{permission}' via X-Operating-Role={operatingRoleHeader}");
    }

    [Theory]
    [InlineData("tenant.members.manage")]
    [InlineData(Permissions.Admin.rolesManage)]
    public async Task TenantScopedSystemAdministrator_CanStillAccessTenantAdminPermissionsInOwnTenant(string permission)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "tenant-admin-1"),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim(ClaimTypes.Role, "System Administrator")
        ], "TestAuth"));

        var handler = new PermissionAuthorizationHandler(authServiceMock.Object, tenantContextMock.Object);
        var ctx = new AuthorizationHandlerContext([new PermissionRequirement(permission)], principal, null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("tenant.members.manage")]
    [InlineData(Permissions.Admin.rolesManage)]
    public async Task CrossTenantSystemAdministrator_IsDeniedTenantAdminPermissionsInOtherTenant(string permission)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "other-tenant-admin"),
            new Claim("tenant_id", Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "System Administrator")
        ], "TestAuth"));

        var handler = new PermissionAuthorizationHandler(authServiceMock.Object, tenantContextMock.Object);
        var ctx = new AuthorizationHandlerContext([new PermissionRequirement(permission)], principal, null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeFalse();
    }

    [Theory]
    [InlineData("procurement.secret_vault.view")]
    [InlineData("custom.fake.view")]
    [InlineData("tenant.internal.view_all")]
    public async Task PlatformAdmin_ArbitraryUnknownViewPermission_ShouldFailClosed(string arbitraryViewPermission)
    {
        var handler = new PermissionAuthorizationHandler(authServiceMock.Object, tenantContextMock.Object);
        var principal = CreatePlatformAdminPrincipal();
        var ctx = new AuthorizationHandlerContext([new PermissionRequirement(arbitraryViewPermission)], principal, null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeFalse("naming a permission *.view must never grant access outside the explicit allowlist");
    }

    [Fact]
    public async Task PlatformAdmin_AllowlistedReadOnlyPermission_ShouldSucceedAndEmitAuditLog()
    {
        var loggerMock = new Mock<ILogger<PermissionAuthorizationHandler>>();
        var httpContext = new DefaultHttpContext();
        var routeData = new RouteData();
        routeData.Values["id"] = "noa-123";
        httpContext.Features.Set<IRoutingFeature>(new RoutingFeature { RouteData = routeData });

        var handler = new PermissionAuthorizationHandler(
            authServiceMock.Object,
            tenantContextMock.Object,
            new HttpContextAccessor { HttpContext = httpContext },
            configuration: null,
            logger: loggerMock.Object);

        var ctx = new AuthorizationHandlerContext(
            [new PermissionRequirement(Permissions.Procurement.awardView)],
            CreatePlatformAdminPrincipal(),
            null);

        await handler.HandleAsync(ctx);

        ctx.HasSucceeded.Should().BeTrue();
        loggerMock.Verify(
            l => l.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) =>
                    v.ToString()!.Contains("PlatformSupportReadOnlyAccess") &&
                    v.ToString()!.Contains("platform-admin-1") &&
                    v.ToString()!.Contains(tenantId.ToString()) &&
                    v.ToString()!.Contains(Permissions.Procurement.awardView) &&
                    v.ToString()!.Contains("id=noa-123")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task TenantSystemAdministrator_ImplicitFallback_ShouldExcludePlatformAndStatutoryApprovalKeys()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new ApplicationDbContext(options);
        using var cache = new MemoryCache(new MemoryCacheOptions());

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "tenant-sysadmin-1"),
            new Claim(ClaimTypes.Role, "System Administrator")
        ], "TestAuth"));
        var httpContext = new DefaultHttpContext { User = principal };
        var service = new DashboardUserAuthorizationService(db, cache, new HttpContextAccessor { HttpContext = httpContext });

        var perms = await service.GetPermissionsAsync("tenant-sysadmin-1", tenantId);

        perms.Should().Contain(Permissions.Procurement.contractManage);
        perms.Should().Contain(Permissions.Procurement.awardView);
        perms.Should().NotContain(Permissions.Platform.pricingView);
        perms.Should().NotContain(Permissions.Platform.databaseSiloManage);
        perms.Should().NotContain(Permissions.Admin.tenantsManage);
        perms.Should().NotContain(Permissions.Procurement.awardApprove);
        perms.Should().NotContain(Permissions.Procurement.contractApprove);
        perms.Should().NotContain(Permissions.Procurement.ntpIssue);
        perms.Should().NotContain(Permissions.Procurement.directAcquisitionApprove);
    }

    [Fact]
    public async Task RolePermissionSyncService_V2_DeterministicHash_PreservesCustomRoles_RejectsStaleHash_AndIsIdempotent()
    {
        using var db = CreateSeededDb(out var sysAdmin, out var execApprover, out var customRole, out _, out _);
        var dbId = CreateLocalDbIdentity();
        var sync = new RolePermissionSyncService(db);

        // 1. Deterministic hash across repeated dry runs (specVersion = wp02-sync-v2)
        var dry1 = await sync.DryRunAsync(dbId, "Test");
        var dry2 = await sync.DryRunAsync(dbId, "Test");
        dry1.Manifest.SpecVersion.Should().Be("wp02-sync-v2");
        dry1.ManifestHash.Should().Be(dry2.ManifestHash);
        dry1.CanonicalJson.Should().Be(dry2.CanonicalJson);
        RolePermissionSyncService.ComputeSha256Hex(dry1.CanonicalJson).Should().Be(dry1.ManifestHash);
        dry1.Manifest.AssignmentSnapshot.AssignmentFingerprint.Should().Be(dry2.Manifest.AssignmentSnapshot.AssignmentFingerprint);
        dry1.Manifest.AssignmentSnapshot.TotalActiveAssignments.Should().Be(2);
        dry1.Manifest.Summary.RevokeCount.Should().Be(2);
        dry1.Manifest.Summary.CustomRolesPreservedCount.Should().Be(1);

        // 2. Stale/mismatched hash aborts with zero writes
        var preHash = await sync.ComputeRolePermissionsSnapshotHashAsync();
        var staleAct = () => sync.ApplyAsync(
            "0000000000000000000000000000000000000000000000000000000000000000",
            "tester",
            dbId,
            "Test");
        await staleAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*manifest hash mismatch*");
        (await sync.ComputeRolePermissionsSnapshotHashAsync()).Should().Be(preHash);

        // 3. Approved hash applies cleanly, preserves custom role & extra permission
        var applied = await sync.ApplyAsync(dry1.ManifestHash, "tester", dbId, "Test");
        applied.SpecVersion.Should().Be("wp02-sync-v2");
        applied.ManifestHash.Should().Be(dry1.ManifestHash);
        applied.AssignmentFingerprint.Should().Be(dry1.Manifest.AssignmentSnapshot.AssignmentFingerprint);
        applied.PreSyncSnapshotSha256.Should().Be(preHash);
        applied.AppliedRevokes.Should().Be(2);
        applied.AppliedGrants.Should().Be(15); // 8 for Executive Approver + 7 for System Administrator

        var activeSysAdminPerms = await db.AmsRolePermissions!.Where(p => p.RoleId == sysAdmin.Id && !p.IsDeleted).Select(p => p.PermissionKey).ToListAsync();
        activeSysAdminPerms.Should().Contain("custom.agency.extra_perm");
        activeSysAdminPerms.Should().NotContain(Permissions.Platform.fleetManage);
        activeSysAdminPerms.Should().NotContain(Permissions.Admin.tenantsManage);
        activeSysAdminPerms.Should().NotContain(Permissions.Procurement.awardApprove);

        var activeCustomPerms = await db.AmsRolePermissions!.Where(p => p.RoleId == customRole.Id && !p.IsDeleted).Select(p => p.PermissionKey).ToListAsync();
        activeCustomPerms.Should().BeEquivalentTo([Permissions.Procurement.ppmpView]);

        // 4. Idempotent second dry run reports zero pending operations
        var afterDry = await sync.DryRunAsync(dbId, "Test");
        afterDry.Manifest.Summary.GrantCount.Should().Be(0);
        afterDry.Manifest.Summary.RevokeCount.Should().Be(0);
    }

    [Fact]
    public async Task RolePermissionSyncService_AssignmentDriftBetweenDryRunAndApply_InvalidatesHashAndAbortsWithZeroWrites()
    {
        using var db = CreateSeededDb(out _, out var execApprover, out _, out var officeA, out _);
        var dbId = CreateLocalDbIdentity();
        var sync = new RolePermissionSyncService(db);

        var dry = await sync.DryRunAsync(dbId, "Test");
        var preHash = await sync.ComputeRolePermissionsSnapshotHashAsync();

        // Simulate a new UserRoleAssignment inserted after dry-run approval
        var newUser = new User
        {
            Id = Guid.NewGuid(),
            Username = "new_approver",
            Email = "new_approver@example.local",
            OfficeId = officeA.Id
        };
        db.Users!.Add(newUser);
        db.UserRoleAssignments!.Add(new UserRoleAssignment
        {
            Id = Guid.NewGuid(),
            UserId = newUser.Id,
            RoleId = execApprover.Id
        });
        await db.SaveChangesAsync();

        // Recomputing dry-run shows changed assignment fingerprint and manifest hash
        var dryAfterDrift = await sync.DryRunAsync(dbId, "Test");
        dryAfterDrift.Manifest.AssignmentSnapshot.AssignmentFingerprint
            .Should().NotBe(dry.Manifest.AssignmentSnapshot.AssignmentFingerprint);
        dryAfterDrift.ManifestHash.Should().NotBe(dry.ManifestHash);

        // Apply with old approved hash MUST abort with zero writes
        var applyAct = () => sync.ApplyAsync(dry.ManifestHash, "tester", dbId, "Test");
        await applyAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*manifest hash mismatch*");
        (await sync.ComputeRolePermissionsSnapshotHashAsync()).Should().Be(preHash);
    }

    [Fact]
    public async Task RolePermissionSyncService_LiveDatabaseClusterMigrationAndLoopbackIdentityChecks_FailClosedBeforeWrites()
    {
        using var db = CreateSeededDb(out _, out _, out _, out _, out _);
        var sync = new RolePermissionSyncService(db);
        var preHash = await sync.ComputeRolePermissionsSnapshotHashAsync();

        // 1. Wrong PostgreSQL cluster identifier aborts
        var wrongCluster = CreateLocalDbIdentity() with { ClusterSystemIdentifier = "9999999999999999999" };
        var wrongClusterAct = () => sync.ApplyAsync("abc", "tester", wrongCluster, "Test");
        await wrongClusterAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cluster identity mismatch*");

        // 2. Inaccessible / empty cluster identifier fails closed
        var missingCluster = CreateLocalDbIdentity() with { ClusterSystemIdentifier = "" };
        var missingClusterAct = () => sync.ApplyAsync("abc", "tester", missingCluster, "Test");
        await missingClusterAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Unable to establish live PostgreSQL cluster system identifier*");

        // 3. Wrong database name aborts
        var wrongDb = CreateLocalDbIdentity() with { Database = "ERPEZ-DASHBOARD_DB" };
        var wrongDbAct = () => sync.DryRunAsync(wrongDb, "Test");
        await wrongDbAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Target database identity mismatch*");

        // 4. Wrong migration identity aborts
        var wrongMigration = CreateLocalDbIdentity() with { LatestMigrationId = "20250101000000_WrongMigration" };
        var wrongMigAct = () => sync.ApplyAsync("abc", "tester", wrongMigration, "Test");
        await wrongMigAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Target migration identity mismatch*");

        // 5. Non-loopback connection host aborts
        var remoteHost = CreateLocalDbIdentity() with { Host = "38.54.16.240" };
        var remoteHostAct = () => sync.ApplyAsync("abc", "tester", remoteHost, "Test", requireLoopbackHost: true);
        await remoteHostAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a permitted local loopback host*");

        // 6. Non-loopback inet_server_addr aborts even when connection host says localhost (detects port forwarding)
        var forwardedServerAddr = CreateLocalDbIdentity() with { Host = "localhost", ServerAddress = "38.54.16.240" };
        var forwardedAct = () => sync.ApplyAsync("abc", "tester", forwardedServerAddr, "Test", requireLoopbackHost: true);
        await forwardedAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*inet_server_addr*not a local loopback address*");

        // 7. Empty inet_server_addr fails closed
        var emptyServerAddr = CreateLocalDbIdentity() with { ServerAddress = "" };
        var emptyAddrAct = () => sync.ApplyAsync("abc", "tester", emptyServerAddr, "Test", requireLoopbackHost: true);
        await emptyAddrAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*inet_server_addr*not a local loopback address*");

        (await sync.ComputeRolePermissionsSnapshotHashAsync()).Should().Be(preHash);
    }

    [Fact]
    public async Task RolePermissionSyncService_LockTimeoutDuringAcquire_AbortsAndRollsBackWithZeroPermissionChanges()
    {
        using var db = CreateSeededDb(out _, out _, out _, out _, out _);
        var dbId = CreateLocalDbIdentity();
        var sync = new RolePermissionSyncService(db);
        var dry = await sync.DryRunAsync(dbId, "Test");
        var preHash = await sync.ComputeRolePermissionsSnapshotHashAsync();

        var timeoutAct = () => sync.ApplyAsync(
            dry.ManifestHash,
            "tester",
            dbId,
            "Test",
            onBeforeLock: () => throw new TimeoutException("55P03: canceling statement due to lock timeout"));

        await timeoutAct.Should().ThrowAsync<TimeoutException>().WithMessage("*lock timeout*");
        (await sync.ComputeRolePermissionsSnapshotHashAsync()).Should().Be(preHash);
    }

    [Fact]
    public async Task RolePermissionSyncService_AuditBundle_PersistedBeforeCommit_AndSurvivesPostCommitFailure()
    {
        var auditDir1 = Path.Combine(Path.GetTempPath(), $"wp02-audit-test-{Guid.NewGuid():N}");
        var auditDir2 = Path.Combine(Path.GetTempPath(), $"wp02-audit-test-{Guid.NewGuid():N}");
        var auditDir3 = Path.Combine(Path.GetTempPath(), $"wp02-audit-test-{Guid.NewGuid():N}");

        try
        {
            // Case A: Failure BEFORE commit -> pre-commit audit files exist, DB remains unchanged
            using (var dbA = CreateSeededDb(out _, out _, out _, out _, out _))
            {
                var dbId = CreateLocalDbIdentity();
                var syncA = new RolePermissionSyncService(dbA);
                var dryA = await syncA.DryRunAsync(dbId, "Test", expectedDatabaseName: dbId.Database);
                var preHashA = await syncA.ComputeRolePermissionsSnapshotHashAsync();

                var failBeforeCommit = () => syncA.ApplyAsync(
                    dryA.ManifestHash,
                    "tester",
                    dbId,
                    "Test",
                    auditBundleDirectory: auditDir1,
                    expectedDatabaseName: dbId.Database,
                    onBeforeCommit: () =>
                    {
                        File.Exists(Path.Combine(auditDir1, "approved_manifest.json")).Should().BeTrue();
                        File.Exists(Path.Combine(auditDir1, "approved_manifest.sha256")).Should().BeTrue();
                        File.Exists(Path.Combine(auditDir1, "pre_sync_snapshot.json")).Should().BeTrue();
                        File.Exists(Path.Combine(auditDir1, "pre_sync_snapshot.sha256")).Should().BeTrue();
                        File.Exists(Path.Combine(auditDir1, "apply_pending.json")).Should().BeTrue();
                        File.Exists(Path.Combine(auditDir1, "post_sync_result.json")).Should().BeFalse();
                        throw new IOException("Simulated failure before DB commit");
                    });

                await failBeforeCommit.Should().ThrowAsync<IOException>();
                (await syncA.ComputeRolePermissionsSnapshotHashAsync()).Should().Be(preHashA);
                File.Exists(Path.Combine(auditDir1, "apply_pending.json")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir1, "post_sync_result.json")).Should().BeFalse();
            }

            // Case B: Failure AFTER commit (before post_sync_result write) -> durable pre-commit snapshot & manifest remain for reconciliation
            using (var dbB = CreateSeededDb(out _, out _, out _, out _, out _))
            {
                var dbId = CreateLocalDbIdentity();
                var syncB = new RolePermissionSyncService(dbB);
                var dryB = await syncB.DryRunAsync(dbId, "Test", expectedDatabaseName: dbId.Database);
                var preHashB = await syncB.ComputeRolePermissionsSnapshotHashAsync();

                var failAfterCommit = () => syncB.ApplyAsync(
                    dryB.ManifestHash,
                    "tester",
                    dbId,
                    "Test",
                    auditBundleDirectory: auditDir2,
                    expectedDatabaseName: dbId.Database,
                    onAfterCommitBeforePostAudit: () => throw new IOException("Simulated crash after DB commit"));

                await failAfterCommit.Should().ThrowAsync<IOException>();
                (await syncB.ComputeRolePermissionsSnapshotHashAsync()).Should().NotBe(preHashB);
                File.Exists(Path.Combine(auditDir2, "approved_manifest.json")).Should().BeTrue();
                File.ReadAllText(Path.Combine(auditDir2, "pre_sync_snapshot.sha256")).Trim().Should().Be(preHashB);
                File.Exists(Path.Combine(auditDir2, "apply_pending.json")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir2, "post_sync_result.json")).Should().BeFalse();
            }

            // Case C: Successful commit -> post_sync_result.json + .sha256 written and apply_pending.json cleared
            using (var dbC = CreateSeededDb(out _, out _, out _, out _, out _))
            {
                var dbId = CreateLocalDbIdentity();
                var syncC = new RolePermissionSyncService(dbC);
                var dryC = await syncC.DryRunAsync(dbId, "Test", expectedDatabaseName: dbId.Database);

                var res = await syncC.ApplyAsync(
                    dryC.ManifestHash,
                    "tester",
                    dbId,
                    "Test",
                    auditBundleDirectory: auditDir3,
                    expectedDatabaseName: dbId.Database);

                res.AppliedGrants.Should().Be(15);
                res.AppliedRevokes.Should().Be(2);
                File.Exists(Path.Combine(auditDir3, "approved_manifest.json")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir3, "pre_sync_snapshot.json")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir3, "post_sync_result.json")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir3, "post_sync_result.sha256")).Should().BeTrue();
                File.Exists(Path.Combine(auditDir3, "apply_pending.json")).Should().BeFalse();
            }
        }
        finally
        {
            foreach (var dir in new[] { auditDir1, auditDir2, auditDir3 })
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }
    }

    [Fact]
    public void RolePermissionSyncService_EnforcesSerializableIsolationLockTimeoutAndTableLocksAgainstConcurrentAssignmentInserts()
    {
        RolePermissionSyncService.syncTransactionIsolationLevel.Should().Be(IsolationLevel.Serializable);
        RolePermissionSyncService.lockTimeoutSql.Should().Be("SET LOCAL lock_timeout = '5s';");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("LOCK TABLE");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("\"AmsRoles\"");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("\"AmsRolePermissions\"");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("\"UserRoleAssignments\"");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("planning.\"Users\"");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("planning.\"Offices\"");
        RolePermissionSyncService.concurrencyLockSql.Should().Contain("SHARE ROW EXCLUSIVE MODE");
        RolePermissionSyncService.IsLoopbackServerAddress("127.0.0.1").Should().BeTrue();
        RolePermissionSyncService.IsLoopbackServerAddress("::1").Should().BeTrue();
        RolePermissionSyncService.IsLoopbackServerAddress("::1/128").Should().BeTrue();
        RolePermissionSyncService.IsLoopbackServerAddress("38.54.16.240").Should().BeFalse();
        RolePermissionSyncService.IsLoopbackServerAddress("").Should().BeFalse();
    }

    private static SyncDatabaseIdentity CreateLocalDbIdentity() =>
        new(
            Host: "localhost",
            Port: 5432,
            Database: RolePermissionSyncService.defaultExpectedLocalDatabase,
            ServerVersion: "18.1",
            LatestMigrationId: RolePermissionSyncService.defaultExpectedMigrationId,
            ClusterSystemIdentifier: RolePermissionSyncService.defaultExpectedClusterSystemIdentifier,
            ServerAddress: "::1");

    private static ApplicationDbContext CreateSeededDb(
        out AmsRole sysAdmin,
        out AmsRole execApprover,
        out AmsRole customRole,
        out Office officeA,
        out User user1)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new ApplicationDbContext(options);

        sysAdmin = new AmsRole { Id = Guid.NewGuid(), Name = "System Administrator", IsSystemRole = true, IsActive = true };
        execApprover = new AmsRole { Id = Guid.NewGuid(), Name = "Executive Approver", IsSystemRole = true, IsActive = true };
        customRole = new AmsRole { Id = Guid.NewGuid(), Name = "Custom Auditor", IsSystemRole = false, IsActive = true };
        db.AmsRoles!.AddRange(sysAdmin, execApprover, customRole);

        officeA = new Office
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Procurement Office",
            Code = "PROC"
        };
        db.Offices!.Add(officeA);

        user1 = new User
        {
            Id = Guid.NewGuid(),
            Username = "sysadmin_user",
            Email = "sysadmin@example.local",
            OfficeId = officeA.Id
        };
        var user2 = new User
        {
            Id = Guid.NewGuid(),
            Username = "shared_approver",
            Email = "approver@example.local",
            OfficeId = null
        };
        db.Users!.AddRange(user1, user2);

        db.UserRoleAssignments!.AddRange(
            new UserRoleAssignment { Id = Guid.NewGuid(), UserId = user1.Id, RoleId = sysAdmin.Id },
            new UserRoleAssignment { Id = Guid.NewGuid(), UserId = user2.Id, RoleId = execApprover.Id });

        db.AmsRolePermissions!.AddRange(
            new AmsRolePermission { Id = Guid.NewGuid(), RoleId = sysAdmin.Id, PermissionKey = Permissions.Platform.fleetManage },
            new AmsRolePermission { Id = Guid.NewGuid(), RoleId = sysAdmin.Id, PermissionKey = Permissions.Admin.tenantsManage },
            new AmsRolePermission { Id = Guid.NewGuid(), RoleId = sysAdmin.Id, PermissionKey = "custom.agency.extra_perm" },
            new AmsRolePermission { Id = Guid.NewGuid(), RoleId = execApprover.Id, PermissionKey = Permissions.Procurement.ppmpApprove },
            new AmsRolePermission { Id = Guid.NewGuid(), RoleId = customRole.Id, PermissionKey = Permissions.Procurement.ppmpView });

        db.SaveChanges();
        return db;
    }

    private static ClaimsPrincipal CreatePlatformAdminPrincipal() =>
        new(new ClaimsIdentity(
        [
            new Claim("sub", "platform-admin-1"),
            new Claim("is_super_admin", "true"),
            new Claim(ClaimTypes.Role, "Platform Administrator")
        ], "TestAuth"));
}
