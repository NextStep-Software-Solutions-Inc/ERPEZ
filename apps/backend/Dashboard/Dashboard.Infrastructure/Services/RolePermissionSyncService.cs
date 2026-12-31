using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ERPEZ.Domain.Entities.AMS;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Controlled, explicit, manifest-verified role-permission synchronization service (WP-0.2 v2).
/// NEVER invoked automatically during application startup.
/// Operates strictly on IsSystemRole == true roles using explicit GRANT and REVOKE manifests,
/// preserving custom roles (IsSystemRole == false) and unrelated permissions.
/// Enforces:
/// 1. Assignment-aware manifest integrity (SHA-256 fingerprint over active UserRoleAssignments + User/Office/Tenant links).
/// 2. Live PostgreSQL cluster & database identity verification (pg_control_system().system_identifier,
///    inet_server_addr() loopback, current_database(), inet_server_port(), server_version, latest migration).
/// 3. Serializable transaction + SET LOCAL lock_timeout = '5s' + SHARE ROW EXCLUSIVE five-table lock.
/// 4. Pre-commit durable fsynced audit records (approved_manifest, pre_sync_snapshot, apply_pending) before CommitAsync.
/// </summary>
public sealed class RolePermissionSyncService(ApplicationDbContext dbContext)
{
    public const string specVersion = "wp02-sync-v2";
    public const string defaultExpectedLocalDatabase = "ERPEZ-DASHBOARD-LOCAL-DEV";
    public const string defaultExpectedClusterSystemIdentifier = "7602483529402039948";
    public const string defaultExpectedMigrationId = "20261020032823_AddLetterheadAlignmentToAgency";
    public const string noOfficeTenantScope = "(no-office/shared)";
    public const string noOfficeIdPlaceholder = "(none)";
    public const IsolationLevel syncTransactionIsolationLevel = IsolationLevel.Serializable;

    /// <summary>
    /// PostgreSQL transaction-scoped lock timeout executed immediately before table lock acquisition
    /// so lock contention fails fast and rolls back with zero permission changes.
    /// </summary>
    public const string lockTimeoutSql = "SET LOCAL lock_timeout = '5s';";

    /// <summary>
    /// PostgreSQL table lock statement executed inside the Serializable sync transaction.
    /// SHARE ROW EXCLUSIVE allows concurrent SELECT reads while blocking all concurrent
    /// INSERT, UPDATE, and DELETE operations on roles, permissions, role assignments, users, and offices.
    /// </summary>
    public const string concurrencyLockSql =
        "LOCK TABLE public.\"AmsRoles\", public.\"AmsRolePermissions\", public.\"UserRoleAssignments\", planning.\"Users\", planning.\"Offices\" IN SHARE ROW EXCLUSIVE MODE;";

    private static readonly HashSet<string> loopbackHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "127.0.0.1",
        "::1"
    };

    private static readonly UTF8Encoding utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static JsonSerializerOptions CanonicalJsonOptions { get; } = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static JsonSerializerOptions ReadableJsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    /// <summary>
    /// Explicit WP-0.2 canonical grants per system role.
    /// Statutory HoPE approvals are granted strictly to Executive Approver (Decision 1).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ExplicitGrantManifest { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Executive Approver"] =
            [
                Permissions.Procurement.awardView,
                Permissions.Procurement.awardApprove,
                Permissions.Procurement.contractView,
                Permissions.Procurement.contractApprove,
                Permissions.Procurement.ntpView,
                Permissions.Procurement.ntpIssue,
                Permissions.Procurement.directAcquisitionView,
                Permissions.Procurement.directAcquisitionApprove
            ],
            ["BAC Member"] =
            [
                Permissions.Procurement.awardView,
                Permissions.Procurement.contractView,
                Permissions.Procurement.ntpView
            ],
            ["Procurement Officer"] =
            [
                Permissions.Procurement.awardView,
                Permissions.Procurement.contractView,
                Permissions.Procurement.contractManage,
                Permissions.Procurement.ntpView,
                Permissions.Procurement.ntpManage,
                Permissions.Procurement.directAcquisitionView,
                Permissions.Procurement.directAcquisitionManage
            ],
            ["System Administrator"] =
            [
                Permissions.Procurement.awardView,
                Permissions.Procurement.contractView,
                Permissions.Procurement.contractManage,
                Permissions.Procurement.ntpView,
                Permissions.Procurement.ntpManage,
                Permissions.Procurement.directAcquisitionView,
                Permissions.Procurement.directAcquisitionManage
            ]
        };

    /// <summary>
    /// Explicit WP-0.2 canonical revocations per system role.
    /// Removes platform.* and admin.tenants.manage from tenant-level System Administrator.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ExplicitRevokeManifest { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["System Administrator"] =
            [
                Permissions.Platform.databaseSiloManage,
                Permissions.Platform.fleetManage,
                Permissions.Platform.pricingManage,
                Permissions.Platform.pricingView,
                Permissions.Platform.subscribersView,
                Permissions.Admin.tenantsManage
            ]
        };

    /// <summary>
    /// Resolves and verifies the live PostgreSQL cluster and database identity directly from the active connection:
    /// - current_database() == expectedDatabaseName
    /// - pg_control_system().system_identifier == expectedClusterSystemIdentifier (fails closed if inaccessible/empty)
    /// - max("MigrationId") == expectedMigrationId
    /// - connection-string host is loopback AND live inet_server_addr() is loopback (127.0.0.1 or ::1)
    /// Expected values must be supplied independently and are never learned from the live connection.
    /// </summary>
    public async Task<SyncDatabaseIdentity> ResolveAndVerifyLiveDatabaseIdentityAsync(
        string expectedDatabaseName = defaultExpectedLocalDatabase,
        string expectedClusterSystemIdentifier = defaultExpectedClusterSystemIdentifier,
        string expectedMigrationId = defaultExpectedMigrationId,
        bool requireLoopbackHost = true,
        SyncDatabaseIdentity? fallbackForNonRelational = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedDatabaseName))
        {
            throw new ArgumentException("Expected target database name is required.", nameof(expectedDatabaseName));
        }

        if (string.IsNullOrWhiteSpace(expectedClusterSystemIdentifier))
        {
            throw new ArgumentException("Expected PostgreSQL cluster system identifier is required.", nameof(expectedClusterSystemIdentifier));
        }

        if (string.IsNullOrWhiteSpace(expectedMigrationId))
        {
            throw new ArgumentException("Expected latest migration ID is required.", nameof(expectedMigrationId));
        }

        SyncDatabaseIdentity resolved;

        if (dbContext.Database.IsRelational())
        {
            var conn = dbContext.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose)
            {
                await conn.OpenAsync(cancellationToken);
            }

            try
            {
                var host = "unknown";
                if (!string.IsNullOrWhiteSpace(conn.ConnectionString))
                {
                    try
                    {
                        var builder = new NpgsqlConnectionStringBuilder(conn.ConnectionString);
                        if (!string.IsNullOrWhiteSpace(builder.Host))
                        {
                            host = builder.Host.Trim();
                        }
                    }
                    catch
                    {
                        host = conn.DataSource ?? "unknown";
                    }
                }

                await using var cmd = conn.CreateCommand();
                // pg_control_system() is queried directly with no fallback so inaccessible cluster identity fails closed.
                cmd.CommandText = """
                    SELECT
                        current_database()::text,
                        COALESCE(inet_server_port(), 0)::int,
                        current_setting('server_version')::text,
                        COALESCE((SELECT max("MigrationId") FROM public."__EFMigrationsHistory"), '')::text,
                        (SELECT system_identifier::text FROM pg_control_system()),
                        COALESCE(host(inet_server_addr())::text, '');
                    """;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new InvalidOperationException("Live database identity query returned no rows. Failing closed.");
                }

                var liveDb = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
                var livePort = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                var liveVersion = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
                var liveMigration = reader.IsDBNull(3) ? string.Empty : reader.GetString(3).Trim();
                var liveClusterId = reader.IsDBNull(4) ? string.Empty : reader.GetString(4).Trim();
                var liveServerAddr = reader.IsDBNull(5) ? string.Empty : reader.GetString(5).Trim();

                resolved = new SyncDatabaseIdentity(
                    Host: host,
                    Port: livePort,
                    Database: liveDb,
                    ServerVersion: liveVersion,
                    LatestMigrationId: liveMigration,
                    ClusterSystemIdentifier: liveClusterId,
                    ServerAddress: liveServerAddr);
            }
            finally
            {
                if (shouldClose && conn.State == ConnectionState.Open)
                {
                    await conn.CloseAsync();
                }
            }
        }
        else
        {
            resolved = fallbackForNonRelational
                ?? throw new InvalidOperationException(
                    "Non-relational database context requires an explicit SyncDatabaseIdentity for verification.");
        }

        if (string.IsNullOrWhiteSpace(resolved.ClusterSystemIdentifier))
        {
            throw new InvalidOperationException(
                "Unable to establish live PostgreSQL cluster system identifier. Failing closed before any writes.");
        }

        if (!string.Equals(resolved.ClusterSystemIdentifier, expectedClusterSystemIdentifier.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Target PostgreSQL cluster identity mismatch: expected '{expectedClusterSystemIdentifier.Trim()}', but live connection resolved to '{resolved.ClusterSystemIdentifier}'. Aborting before any writes.");
        }

        if (!string.Equals(resolved.Database, expectedDatabaseName.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Target database identity mismatch: expected '{expectedDatabaseName.Trim()}', but live connection resolved to '{resolved.Database}'. Aborting before any writes.");
        }

        if (string.IsNullOrWhiteSpace(resolved.LatestMigrationId) ||
            !string.Equals(resolved.LatestMigrationId, expectedMigrationId.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Target migration identity mismatch: expected '{expectedMigrationId.Trim()}', but live database resolved to '{resolved.LatestMigrationId}'. Aborting before any writes.");
        }

        if (requireLoopbackHost)
        {
            if (!loopbackHosts.Contains(resolved.Host))
            {
                throw new InvalidOperationException(
                    $"Target database host '{resolved.Host}' is not a permitted local loopback host (localhost/127.0.0.1/::1). Aborting before any writes.");
            }

            if (!IsLoopbackServerAddress(resolved.ServerAddress))
            {
                throw new InvalidOperationException(
                    $"Live PostgreSQL inet_server_addr '{resolved.ServerAddress}' is not a local loopback address (127.0.0.1 or ::1). Aborting before any writes.");
            }
        }

        return resolved;
    }

    /// <summary>
    /// Computes a deterministic dry-run synchronization manifest without modifying database state.
    /// Live PostgreSQL cluster/database/migration identity is verified directly from the connection and
    /// active role assignments (with User and Office/Tenant linkage) are fingerprinted into the canonical manifest hash.
    /// </summary>
    public async Task<RolePermissionSyncManifestResult> DryRunAsync(
        SyncDatabaseIdentity? databaseIdentity,
        string environment,
        string expectedDatabaseName = defaultExpectedLocalDatabase,
        string expectedClusterSystemIdentifier = defaultExpectedClusterSystemIdentifier,
        string expectedMigrationId = defaultExpectedMigrationId,
        bool requireLoopbackHost = true,
        CancellationToken cancellationToken = default)
    {
        var liveIdentity = await ResolveAndVerifyLiveDatabaseIdentityAsync(
            expectedDatabaseName,
            expectedClusterSystemIdentifier,
            expectedMigrationId,
            requireLoopbackHost,
            databaseIdentity,
            cancellationToken);

        var manifest = await BuildManifestAsync(liveIdentity, environment, cancellationToken);
        var canonicalJson = JsonSerializer.Serialize(manifest, CanonicalJsonOptions);
        var hash = ComputeSha256Hex(canonicalJson);
        return new RolePermissionSyncManifestResult(manifest, canonicalJson, hash);
    }

    /// <summary>
    /// Applies ONLY the approved manifest operations inside an atomic Serializable transaction with
    /// SET LOCAL lock_timeout = '5s' and SHARE ROW EXCLUSIVE five-table locks, after verifying:
    /// 1. Live cluster ID, database name, migration ID, host, and inet_server_addr() match expected local targets.
    /// 2. Live role permissions AND active UserRoleAssignments fingerprint still produce the exact approved manifest SHA-256 hash.
    /// 3. Pre-commit durable audit files (approved_manifest, pre_sync_snapshot, apply_pending) are flushed to disk BEFORE CommitAsync.
    /// Aborts with zero writes on any identity mismatch, lock timeout, assignment drift, permission drift, or pre-commit audit failure.
    /// </summary>
    public async Task<RolePermissionSyncApplyResult> ApplyAsync(
        string expectedManifestHash,
        string actor,
        SyncDatabaseIdentity? databaseIdentity,
        string environment,
        string? auditBundleDirectory = null,
        string expectedDatabaseName = defaultExpectedLocalDatabase,
        string expectedClusterSystemIdentifier = defaultExpectedClusterSystemIdentifier,
        string expectedMigrationId = defaultExpectedMigrationId,
        bool requireLoopbackHost = true,
        Action? onBeforeLock = null,
        Action? onBeforeCommit = null,
        Action? onAfterCommitBeforePostAudit = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedManifestHash))
        {
            throw new ArgumentException("An approved manifest SHA-256 hash is required.", nameof(expectedManifestHash));
        }

        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("Actor identity is required for audit logging.", nameof(actor));
        }

        var isRelational = dbContext.Database.IsRelational();
        await using var transaction = isRelational
            ? await dbContext.Database.BeginTransactionAsync(syncTransactionIsolationLevel, cancellationToken)
            : null;

        onBeforeLock?.Invoke();

        if (isRelational)
        {
            // Fail fast on lock contention and block concurrent inserts/updates/deletes across all five tables.
            await dbContext.Database.ExecuteSqlRawAsync(lockTimeoutSql, cancellationToken);
            await dbContext.Database.ExecuteSqlRawAsync(concurrencyLockSql, cancellationToken);
        }

        // Recompute live DB identity + permissions + assignment fingerprint inside the locked transaction.
        var live = await DryRunAsync(
            databaseIdentity,
            environment,
            expectedDatabaseName,
            expectedClusterSystemIdentifier,
            expectedMigrationId,
            requireLoopbackHost,
            cancellationToken);

        if (!string.Equals(live.ManifestHash, expectedManifestHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Synchronization aborted: manifest hash mismatch (expected '{expectedManifestHash.Trim()}', live '{live.ManifestHash}'). Underlying role permissions or user role assignments changed since dry-run approval.");
        }

        var preSyncSnapshot = await CaptureRolePermissionsSnapshotAsync(cancellationToken);
        var preSyncSnapshotJson = JsonSerializer.Serialize(preSyncSnapshot, CanonicalJsonOptions);
        var preSyncSnapshotHash = ComputeSha256Hex(preSyncSnapshotJson);

        var appliedGrants = 0;
        var appliedRevokes = 0;
        var nowUtc = DateTime.UtcNow;

        foreach (var op in live.Manifest.Operations)
        {
            if (string.Equals(op.Operation, "GRANT", StringComparison.Ordinal))
            {
                var exists = await dbContext.AmsRolePermissions!
                    .IgnoreQueryFilters()
                    .AnyAsync(p => p.RoleId == op.RoleId && !p.IsDeleted && p.PermissionKey == op.PermissionKey, cancellationToken);
                if (!exists)
                {
                    await dbContext.AmsRolePermissions!.AddAsync(new AmsRolePermission
                    {
                        Id = Guid.NewGuid(),
                        RoleId = op.RoleId,
                        PermissionKey = op.PermissionKey,
                        CreatedAt = nowUtc,
                        CreatedBy = $"wp02-sync:{actor}"
                    }, cancellationToken);
                    appliedGrants++;
                }
            }
            else if (string.Equals(op.Operation, "REVOKE", StringComparison.Ordinal))
            {
                var rows = await dbContext.AmsRolePermissions!
                    .IgnoreQueryFilters()
                    .Where(p => p.RoleId == op.RoleId && !p.IsDeleted && p.PermissionKey == op.PermissionKey)
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                {
                    row.IsDeleted = true;
                    row.DeletedAt = nowUtc;
                    row.DeletedBy = $"wp02-sync:{actor}";
                    row.UpdatedAt = nowUtc;
                    row.UpdatedBy = $"wp02-sync:{actor}";
                    appliedRevokes++;
                }
            }
        }

        // Durable pre-commit audit write: MUST succeed and flush to disk BEFORE database commit.
        // If writing fails here, no transaction commit occurs and DB remains unchanged.
        if (!string.IsNullOrWhiteSpace(auditBundleDirectory))
        {
            WritePreCommitAuditBundle(
                auditBundleDirectory,
                live,
                preSyncSnapshotJson,
                preSyncSnapshotHash,
                actor,
                nowUtc);
        }

        // Test/verification hook invoked strictly after pre-commit audit durability and before DB commit.
        onBeforeCommit?.Invoke();

        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        // Test/verification hook invoked strictly after DB commit and before post-sync audit marker write.
        onAfterCommitBeforePostAudit?.Invoke();

        var result = new RolePermissionSyncApplyResult(
            SpecVersion: specVersion,
            ManifestHash: live.ManifestHash,
            AssignmentFingerprint: live.Manifest.AssignmentSnapshot.AssignmentFingerprint,
            Actor: actor,
            AppliedAtUtc: nowUtc,
            AppliedGrants: appliedGrants,
            AppliedRevokes: appliedRevokes,
            PreSyncSnapshotSha256: preSyncSnapshotHash);

        if (!string.IsNullOrWhiteSpace(auditBundleDirectory))
        {
            WritePostCommitAuditResult(auditBundleDirectory, result);
        }

        return result;
    }

    /// <summary>
    /// Computes a deterministic SHA-256 hash of all active AmsRolePermissions rows for rollback verification.
    /// </summary>
    public async Task<string> ComputeRolePermissionsSnapshotHashAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await CaptureRolePermissionsSnapshotAsync(cancellationToken);
        var json = JsonSerializer.Serialize(snapshot, CanonicalJsonOptions);
        return ComputeSha256Hex(json);
    }

    public static bool IsLoopbackServerAddress(string? rawServerAddress)
    {
        if (string.IsNullOrWhiteSpace(rawServerAddress))
        {
            return false;
        }

        var trimmed = rawServerAddress.Trim();
        var slashIdx = trimmed.IndexOf('/');
        var ipPart = slashIdx >= 0 ? trimmed[..slashIdx] : trimmed;

        return IPAddress.TryParse(ipPart, out var ip) && IPAddress.IsLoopback(ip);
    }

    private async Task<RolePermissionSyncManifest> BuildManifestAsync(
        SyncDatabaseIdentity databaseIdentity,
        string environment,
        CancellationToken cancellationToken)
    {
        var allRoles = await dbContext.AmsRoles!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => !r.IsDeleted)
            .OrderBy(r => r.Id)
            .ToListAsync(cancellationToken);

        var activePermissions = await dbContext.AmsRolePermissions!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => !p.IsDeleted)
            .ToListAsync(cancellationToken);

        var assignmentSnapshot = await CaptureAssignmentSnapshotAsync(allRoles, cancellationToken);

        var permsByRoleId = activePermissions
            .GroupBy(p => p.RoleId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.PermissionKey).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList());

        var systemRoles = new List<SyncRoleState>();
        var operations = new List<SyncOperation>();
        var preservedCustomRoles = new List<PreservedCustomRole>();
        var conflicts = new List<SyncConflict>();
        var retainedCount = 0;

        foreach (var role in allRoles)
        {
            var current = permsByRoleId.TryGetValue(role.Id, out var list) ? list : [];

            if (!role.IsSystemRole)
            {
                preservedCustomRoles.Add(new PreservedCustomRole(role.Id, role.Name, current));
                foreach (var illegalPlatformPerm in current.Where(Permissions.IsPlatformPermission))
                {
                    conflicts.Add(new SyncConflict(
                        role.Id,
                        role.Name,
                        illegalPlatformPerm,
                        "Custom role holds a platform.* permission; flagged for manual review without automatic modification."));
                }
                continue;
            }

            var currentSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            var proposedSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);

            if (ExplicitGrantManifest.TryGetValue(role.Name, out var grants))
            {
                foreach (var key in grants.OrderBy(x => x, StringComparer.Ordinal))
                {
                    if (!currentSet.Contains(key))
                    {
                        operations.Add(new SyncOperation("GRANT", role.Id, role.Name, key));
                        proposedSet.Add(key);
                    }
                }
            }

            if (ExplicitRevokeManifest.TryGetValue(role.Name, out var revokes))
            {
                foreach (var key in revokes.OrderBy(x => x, StringComparer.Ordinal))
                {
                    if (currentSet.Contains(key))
                    {
                        operations.Add(new SyncOperation("REVOKE", role.Id, role.Name, key));
                        proposedSet.Remove(key);
                    }
                }
            }

            // Flag any non-System-Administrator system role holding a platform.* permission as a conflict.
            foreach (var leftoverPlatformPerm in proposedSet.Where(Permissions.IsPlatformPermission))
            {
                conflicts.Add(new SyncConflict(
                    role.Id,
                    role.Name,
                    leftoverPlatformPerm,
                    "System role holds a platform.* permission outside the explicit revoke manifest; requires manual review."));
            }

            retainedCount += currentSet.Intersect(proposedSet, StringComparer.OrdinalIgnoreCase).Count();

            systemRoles.Add(new SyncRoleState(
                RoleId: role.Id,
                RoleName: role.Name,
                IsSystemRole: role.IsSystemRole,
                CurrentPermissions: current,
                ProposedPermissions: proposedSet.OrderBy(x => x, StringComparer.Ordinal).ToList()));
        }

        var sortedOps = operations
            .OrderBy(o => o.Operation, StringComparer.Ordinal)
            .ThenBy(o => o.RoleName, StringComparer.Ordinal)
            .ThenBy(o => o.PermissionKey, StringComparer.Ordinal)
            .ToList();

        return new RolePermissionSyncManifest(
            SpecVersion: specVersion,
            Environment: environment,
            DatabaseIdentity: databaseIdentity,
            Summary: new SyncSummary(
                GrantCount: sortedOps.Count(o => o.Operation == "GRANT"),
                RevokeCount: sortedOps.Count(o => o.Operation == "REVOKE"),
                RetainedCount: retainedCount,
                CustomRolesPreservedCount: preservedCustomRoles.Count,
                ConflictCount: conflicts.Count),
            AssignmentSnapshot: assignmentSnapshot,
            SystemRoles: systemRoles.OrderBy(r => r.RoleId).ToList(),
            Operations: sortedOps,
            PreservedCustomRoles: preservedCustomRoles.OrderBy(c => c.RoleId).ToList(),
            Conflicts: conflicts.OrderBy(c => c.RoleName, StringComparer.Ordinal).ThenBy(c => c.PermissionKey, StringComparer.Ordinal).ToList());
    }

    private async Task<SyncAssignmentSnapshot> CaptureAssignmentSnapshotAsync(
        IReadOnlyList<AmsRole> activeRoles,
        CancellationToken cancellationToken)
    {
        var roleNameById = activeRoles.ToDictionary(r => r.Id, r => r.Name);

        var activeAssignments = await dbContext.UserRoleAssignments!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => !a.IsDeleted)
            .Select(a => new { a.RoleId, a.UserId })
            .ToListAsync(cancellationToken);

        var users = await dbContext.Users!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => !u.IsDeleted)
            .Select(u => new { u.Id, u.OfficeId })
            .ToListAsync(cancellationToken);

        var offices = await dbContext.Offices!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(o => !o.IsDeleted)
            .Select(o => new { o.Id, o.TenantId })
            .ToListAsync(cancellationToken);

        var userOfficeById = users.ToDictionary(u => u.Id, u => u.OfficeId);
        var officeTenantById = offices.ToDictionary(o => o.Id, o => o.TenantId);

        var resolvedTuples = new List<(Guid RoleId, string RoleName, Guid UserId, string OfficeId, string TenantScope)>();
        foreach (var a in activeAssignments)
        {
            if (!roleNameById.TryGetValue(a.RoleId, out var roleName))
            {
                continue;
            }

            Guid? officeId = userOfficeById.TryGetValue(a.UserId, out var foundOfficeId) ? foundOfficeId : null;
            var officeStr = officeId.HasValue ? officeId.Value.ToString("D") : noOfficeIdPlaceholder;
            var tenantScope = officeId.HasValue && officeTenantById.TryGetValue(officeId.Value, out var tenantId)
                ? tenantId.ToString("D")
                : noOfficeTenantScope;

            resolvedTuples.Add((a.RoleId, roleName, a.UserId, officeStr, tenantScope));
        }

        // Canonical sorted distinct lines for deterministic SHA-256 assignment fingerprint (no raw PII/emails).
        var canonicalLines = resolvedTuples
            .Select(t => $"{t.RoleId:D}|{t.UserId:D}|{t.OfficeId}|{t.TenantScope}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();

        var assignmentFingerprint = ComputeSha256Hex(string.Join("\n", canonicalLines));

        var countsByRoleAndTenant = resolvedTuples
            .GroupBy(t => (t.RoleId, t.RoleName, t.TenantScope))
            .Select(g => new RoleTenantAssignmentCount(
                RoleId: g.Key.RoleId,
                RoleName: g.Key.RoleName,
                TenantScope: g.Key.TenantScope,
                AssignedUserCount: g.Select(x => x.UserId).Distinct().Count()))
            .OrderBy(c => c.RoleName, StringComparer.Ordinal)
            .ThenBy(c => c.TenantScope, StringComparer.Ordinal)
            .ThenBy(c => c.RoleId)
            .ToList();

        return new SyncAssignmentSnapshot(
            TotalActiveAssignments: canonicalLines.Count,
            AssignmentFingerprint: assignmentFingerprint,
            CountsByRoleAndTenant: countsByRoleAndTenant);
    }

    private async Task<List<RolePermissionSnapshotEntry>> CaptureRolePermissionsSnapshotAsync(CancellationToken cancellationToken)
    {
        return await dbContext.AmsRolePermissions!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => !p.IsDeleted)
            .OrderBy(p => p.RoleId)
            .ThenBy(p => p.PermissionKey)
            .Select(p => new RolePermissionSnapshotEntry(p.RoleId, p.PermissionKey))
            .ToListAsync(cancellationToken);
    }

    private static void WritePreCommitAuditBundle(
        string auditBundleDirectory,
        RolePermissionSyncManifestResult live,
        string preSyncSnapshotJson,
        string preSyncSnapshotHash,
        string actor,
        DateTime startedAtUtc)
    {
        Directory.CreateDirectory(auditBundleDirectory);

        var manifestReadable = JsonSerializer.Serialize(live.Manifest, ReadableJsonOptions);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "approved_manifest.json"), manifestReadable);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "approved_manifest.sha256"), live.ManifestHash);

        WriteFileDurable(Path.Combine(auditBundleDirectory, "pre_sync_snapshot.json"), preSyncSnapshotJson);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "pre_sync_snapshot.sha256"), preSyncSnapshotHash);

        var pendingMarker = new SyncPendingMarker(
            SpecVersion: specVersion,
            Status: "PENDING_COMMIT",
            ManifestHash: live.ManifestHash,
            AssignmentFingerprint: live.Manifest.AssignmentSnapshot.AssignmentFingerprint,
            PreSyncSnapshotSha256: preSyncSnapshotHash,
            Actor: actor,
            DatabaseIdentity: live.Manifest.DatabaseIdentity,
            StartedAtUtc: startedAtUtc);

        var pendingJson = JsonSerializer.Serialize(pendingMarker, ReadableJsonOptions);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "apply_pending.json"), pendingJson);
    }

    private static void WritePostCommitAuditResult(
        string auditBundleDirectory,
        RolePermissionSyncApplyResult applyResult)
    {
        var postResultJson = JsonSerializer.Serialize(applyResult, ReadableJsonOptions);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "post_sync_result.json"), postResultJson);
        WriteFileDurable(Path.Combine(auditBundleDirectory, "post_sync_result.sha256"), ComputeSha256Hex(postResultJson));

        // Remove pending marker only AFTER post_sync_result.json and .sha256 are durably flushed.
        var pendingPath = Path.Combine(auditBundleDirectory, "apply_pending.json");
        if (File.Exists(pendingPath))
        {
            File.Delete(pendingPath);
        }
    }

    private static void WriteFileDurable(string path, string content)
    {
        var bytes = utf8NoBom.GetBytes(content);
        using var fs = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            options: FileOptions.WriteThrough);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(flushToDisk: true);
    }

    public static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }
}

public sealed record SyncDatabaseIdentity(
    string Host,
    int Port,
    string Database,
    string ServerVersion,
    string LatestMigrationId,
    string ClusterSystemIdentifier,
    string ServerAddress);

public sealed record SyncSummary(
    int GrantCount,
    int RevokeCount,
    int RetainedCount,
    int CustomRolesPreservedCount,
    int ConflictCount);

public sealed record RoleTenantAssignmentCount(
    Guid RoleId,
    string RoleName,
    string TenantScope,
    int AssignedUserCount);

public sealed record SyncAssignmentSnapshot(
    int TotalActiveAssignments,
    string AssignmentFingerprint,
    IReadOnlyList<RoleTenantAssignmentCount> CountsByRoleAndTenant);

public sealed record SyncRoleState(
    Guid RoleId,
    string RoleName,
    bool IsSystemRole,
    IReadOnlyList<string> CurrentPermissions,
    IReadOnlyList<string> ProposedPermissions);

public sealed record SyncOperation(
    string Operation,
    Guid RoleId,
    string RoleName,
    string PermissionKey);

public sealed record PreservedCustomRole(
    Guid RoleId,
    string RoleName,
    IReadOnlyList<string> Permissions);

public sealed record SyncConflict(
    Guid RoleId,
    string RoleName,
    string PermissionKey,
    string Reason);

public sealed record RolePermissionSyncManifest(
    string SpecVersion,
    string Environment,
    SyncDatabaseIdentity DatabaseIdentity,
    SyncSummary Summary,
    SyncAssignmentSnapshot AssignmentSnapshot,
    IReadOnlyList<SyncRoleState> SystemRoles,
    IReadOnlyList<SyncOperation> Operations,
    IReadOnlyList<PreservedCustomRole> PreservedCustomRoles,
    IReadOnlyList<SyncConflict> Conflicts);

public sealed record RolePermissionSyncManifestResult(
    RolePermissionSyncManifest Manifest,
    string CanonicalJson,
    string ManifestHash);

public sealed record SyncPendingMarker(
    string SpecVersion,
    string Status,
    string ManifestHash,
    string AssignmentFingerprint,
    string PreSyncSnapshotSha256,
    string Actor,
    SyncDatabaseIdentity DatabaseIdentity,
    DateTime StartedAtUtc);

public sealed record RolePermissionSyncApplyResult(
    string SpecVersion,
    string ManifestHash,
    string AssignmentFingerprint,
    string Actor,
    DateTime AppliedAtUtc,
    int AppliedGrants,
    int AppliedRevokes,
    string PreSyncSnapshotSha256);

public sealed record RolePermissionSnapshotEntry(Guid RoleId, string PermissionKey);
