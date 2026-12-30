using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Shared.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Implements centralized StoredFileMetadata registration, tenant-prefixed blob uploads,
/// atomic single-use public upload token consumption, two-phase recoverable promotion,
/// authorized permanent/temp deletion, and concurrency-safe cleanup (WP-0.3A.1 & WP-0.3A.2).
/// </summary>
public sealed class FileRegistryService(
    ApplicationDbContext dbContext,
    IFileStorageService fileStorageService,
    IFileAccessPolicyService accessPolicyService,
    IOptions<FileRegistryOptions> options,
    ILogger<FileRegistryService> logger,
    ITenantContextService? tenantContextService = null,
    IHttpContextAccessor? httpContextAccessor = null,
    IStoragePrivacyGuard? storagePrivacyGuard = null) : IFileRegistryService
{
    private static readonly string[] allowedPublicProjectStatuses =
        ["Open", "ClosingSoon", "Published", "ROUTED_TO_PORTAL", "Active", "Posted"];

    private static readonly HashSet<string> closedOrUnpublishedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Closed", "Cancelled", "Draft", "Withdrawn", "Suspended"
    };

    // Per-file serialization lock guaranteeing deterministic atomic transitions in non-relational tests
    // and reducing contention in-process alongside PostgreSQL ExecuteUpdateAsync + xmin.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> fileTransitionLocks = new();

    public async Task<StoredFileMetadata> UploadAuthenticatedTempAsync(
        Stream stream,
        string fileName,
        string contentType,
        long fileSizeBytes,
        Guid tenantId,
        string uploadedBySub,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            throw new InvalidOperationException("Authenticated file upload requires a valid server-derived TenantId.");

        if (string.IsNullOrWhiteSpace(uploadedBySub))
            throw new InvalidOperationException("Authenticated file upload requires a verified uploader subject (sub).");

        var fileId = Guid.NewGuid();
        var sanitizedName = AzureBlobStorageService.SanitizeFileName(fileName);
        var blobPath = AzureBlobStorageService.BuildTenantBlobPath(tenantId, fileId, sanitizedName, isPublicTemp: false);

        var (actualSize, checksum) = await ComputeHashAndUploadTempAsync(stream, blobPath, contentType, cancellationToken);

        var now = DateTime.UtcNow;
        var expiryMinutes = Math.Clamp(options.Value.TempUploadExpiryMinutes, 5, 120);
        var metadata = new StoredFileMetadata
        {
            Id = fileId,
            TenantId = tenantId,
            StorageProvider = "AzureBlob",
            ContainerName = AzureBlobStorageService.tempContainerName,
            BlobPath = blobPath,
            OriginalFileName = sanitizedName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            FileSizeBytes = actualSize > 0 ? actualSize : fileSizeBytes,
            Sha256Checksum = checksum,
            LifecycleStatus = FileLifecycleStatus.Temp,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal,
            UploadedBySub = uploadedBySub,
            ExpiresAtUtc = now.AddMinutes(expiryMinutes),
            CreatedAt = now,
            CreatedBy = uploadedBySub
        };
        metadata.EnsureTenantInvariant();

        try
        {
            await dbContext.StoredFileMetadata!.AddAsync(metadata, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, blobPath, cancellationToken);
            throw;
        }

        return metadata;
    }

    public async Task<PublicFileUploadResult> UploadPublicTempAsync(
        Stream stream,
        string fileName,
        string contentType,
        long fileSizeBytes,
        Guid projectId,
        Guid projectTenantId,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty || projectTenantId == Guid.Empty)
            throw new InvalidOperationException("Public upload must be bound to an active procurement project and its tenant.");

        var fileId = Guid.NewGuid();
        var sanitizedName = AzureBlobStorageService.SanitizeFileName(fileName);
        var blobPath = AzureBlobStorageService.BuildTenantBlobPath(projectTenantId, fileId, sanitizedName, isPublicTemp: true);

        var (actualSize, checksum) = await ComputeHashAndUploadTempAsync(stream, blobPath, contentType, cancellationToken);

        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        var tokenHash = FileAccessPolicyService.ComputeTokenSha256Hex(rawToken);

        var now = DateTime.UtcNow;
        var expiryMinutes = Math.Clamp(options.Value.TempUploadExpiryMinutes, 5, 120);
        var expiresAt = now.AddMinutes(expiryMinutes);

        var metadata = new StoredFileMetadata
        {
            Id = fileId,
            TenantId = projectTenantId,
            StorageProvider = "AzureBlob",
            ContainerName = AzureBlobStorageService.tempContainerName,
            BlobPath = blobPath,
            OriginalFileName = sanitizedName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            FileSizeBytes = actualSize > 0 ? actualSize : fileSizeBytes,
            Sha256Checksum = checksum,
            LifecycleStatus = FileLifecycleStatus.Temp,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Confidential,
            PublicUploadProjectId = projectId,
            PublicUploadTokenHash = tokenHash,
            ExpiresAtUtc = expiresAt,
            CreatedAt = now,
            CreatedBy = "PublicPortal"
        };
        metadata.EnsureTenantInvariant();

        try
        {
            await dbContext.StoredFileMetadata!.AddAsync(metadata, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, blobPath, cancellationToken);
            throw;
        }

        return new PublicFileUploadResult(fileId, rawToken, expiresAt);
    }

    public async Task<StagedFilePromotion> ClaimAndStagePublicFileAsync(
        Guid fileId,
        string? uploadToken,
        Guid expectedProjectId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(uploadToken))
            throw new UnauthorizedAccessException("Invalid or missing public upload claim token.");

        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var decision = await accessPolicyService.AuthorizeAsync(
                fileId,
                FileAccessOperation.Promote,
                new FileAccessContext(
                    ActiveTenantId: null,
                    ActorSub: null,
                    IsAuthenticated: false,
                    IsPublicPortalRequest: true,
                    ExpectedProjectId: expectedProjectId,
                    PublicUploadToken: uploadToken),
                cancellationToken);

            if (!decision.Allowed || decision.Metadata == null)
                throw new UnauthorizedAccessException(decision.Reason);

            var now = DateTime.UtcNow;
            var tokenHash = FileAccessPolicyService.ComputeTokenSha256Hex(uploadToken);
            var sourceTempPath = decision.Metadata.BlobPath;
            var targetPermanentPath = AzureBlobStorageService.BuildTenantBlobPath(
                decision.Metadata.TenantId,
                decision.Metadata.Id,
                decision.Metadata.OriginalFileName,
                isPublicTemp: false);

            // Atomic conditional token consumption: only succeeds if Temp, unconsumed, unexpired, matching token & project.
            if (dbContext.Database.IsRelational())
            {
                var rowsAffected = await dbContext.StoredFileMetadata!
                    .Where(f =>
                        f.Id == fileId &&
                        !f.IsDeleted &&
                        f.LifecycleStatus == FileLifecycleStatus.Temp &&
                        f.PublicUploadProjectId == expectedProjectId &&
                        f.PublicUploadTokenHash == tokenHash &&
                        f.PublicUploadTokenConsumedAtUtc == null &&
                        (f.ExpiresAtUtc == null || f.ExpiresAtUtc > now))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(f => f.LifecycleStatus, FileLifecycleStatus.PendingPromotion)
                        .SetProperty(f => f.PublicUploadTokenConsumedAtUtc, now)
                        .SetProperty(f => f.PromotionStartedAtUtc, now)
                        .SetProperty(f => f.AccessScope, scope)
                        .SetProperty(f => f.ConfidentialityLevel, confidentiality)
                        .SetProperty(f => f.OwnerResourceType, ownerResourceType)
                        .SetProperty(f => f.OwnerResourceId, ownerResourceId)
                        .SetProperty(f => f.UpdatedAt, now)
                        .SetProperty(f => f.UpdatedBy, "PublicPortal"),
                        cancellationToken);

                if (rowsAffected != 1)
                {
                    throw new UnauthorizedAccessException("Public upload token was already consumed, expired, or concurrently modified.");
                }
            }
            else
            {
                var tracked = await dbContext.StoredFileMetadata!
                    .FirstOrDefaultAsync(f =>
                        f.Id == fileId &&
                        !f.IsDeleted &&
                        f.LifecycleStatus == FileLifecycleStatus.Temp &&
                        f.PublicUploadProjectId == expectedProjectId &&
                        f.PublicUploadTokenHash == tokenHash &&
                        f.PublicUploadTokenConsumedAtUtc == null &&
                        (f.ExpiresAtUtc == null || f.ExpiresAtUtc > now),
                        cancellationToken);

                if (tracked == null)
                    throw new UnauthorizedAccessException("Public upload token was already consumed, expired, or concurrently modified.");

                tracked.LifecycleStatus = FileLifecycleStatus.PendingPromotion;
                tracked.PublicUploadTokenConsumedAtUtc = now;
                tracked.PromotionStartedAtUtc = now;
                tracked.AccessScope = scope;
                tracked.ConfidentialityLevel = confidentiality;
                tracked.OwnerResourceType = ownerResourceType;
                tracked.OwnerResourceId = ownerResourceId;
                tracked.UpdatedAt = now;
                tracked.UpdatedBy = "PublicPortal";
                tracked.EnsureTenantInvariant();

                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new UnauthorizedAccessException("Concurrent token consumption conflict detected; request aborted safely.");
                }
            }

            // Copy temp -> permanent (temp blob retained until FinalizeStagedPromotionsAsync after DB save succeeds).
            await fileStorageService.CopyTempToPermanentAsync(sourceTempPath, targetPermanentPath, cancellationToken);

            return new StagedFilePromotion(
                FileId: fileId,
                Url: $"/files/download/{fileId}",
                OriginalFileName: decision.Metadata.OriginalFileName,
                SourceTempBlobPath: sourceTempPath,
                TargetPermanentBlobPath: targetPermanentPath);
        }
        finally
        {
            fileLock.Release();
        }
    }

    public async Task FinalizeStagedPromotionsAsync(
        IEnumerable<StagedFilePromotion> stagedPromotions,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        foreach (var staged in stagedPromotions)
        {
            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == staged.FileId && !f.IsDeleted, cancellationToken);
            if (tracked == null)
            {
                continue;
            }

            if (tracked.LifecycleStatus == FileLifecycleStatus.Permanent)
            {
                continue;
            }

            tracked.ContainerName = AzureBlobStorageService.permanentContainerName;
            tracked.BlobPath = staged.TargetPermanentBlobPath;
            tracked.LifecycleStatus = FileLifecycleStatus.Permanent;
            tracked.PromotedAtUtc = now;
            tracked.ExpiresAtUtc = null;
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = string.Equals(tracked.UpdatedBy, "PublicPortal", StringComparison.Ordinal)
                ? "PublicPortal"
                : (httpContextAccessor?.HttpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? httpContextAccessor?.HttpContext?.User?.FindFirstValue("sub")
                    ?? tracked.UpdatedBy
                    ?? "System");
            tracked.EnsureTenantInvariant();

            await dbContext.SaveChangesAsync(cancellationToken);

            // Best-effort temp blob deletion strictly AFTER permanent metadata is committed.
            if (!string.IsNullOrWhiteSpace(staged.SourceTempBlobPath))
            {
                await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, staged.SourceTempBlobPath, cancellationToken);
            }
        }
    }

    public async Task CompensateStagedPromotionsAsync(
        IEnumerable<StagedFilePromotion> stagedPromotions,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        foreach (var staged in stagedPromotions)
        {
            try
            {
                // Keep PublicUploadTokenConsumedAtUtc intact so a failed submission's token can NEVER be reused.
                var tracked = await dbContext.StoredFileMetadata!
                    .FirstOrDefaultAsync(f => f.Id == staged.FileId && !f.IsDeleted, cancellationToken);

                // Never delete blobs belonging to an already-Permanent shared file.
                if (tracked != null && tracked.LifecycleStatus == FileLifecycleStatus.Permanent)
                {
                    continue;
                }

                if (tracked != null && tracked.LifecycleStatus == FileLifecycleStatus.PendingPromotion)
                {
                    var compensationActor = string.Equals(tracked.UpdatedBy, "PublicPortal", StringComparison.Ordinal)
                        ? "PublicPortal:Compensation"
                        : "Workflow:Compensation";

                    tracked.LifecycleStatus = FileLifecycleStatus.Deleted;
                    tracked.IsDeleted = true;
                    tracked.DeletedAt = now;
                    tracked.DeletedBy = compensationActor;
                    tracked.UpdatedAt = now;
                    tracked.UpdatedBy = compensationActor;
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(staged.TargetPermanentBlobPath))
                {
                    await SafeDeleteBlobAsync(AzureBlobStorageService.permanentContainerName, staged.TargetPermanentBlobPath, cancellationToken);
                }
                if (!string.IsNullOrWhiteSpace(staged.SourceTempBlobPath))
                {
                    await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, staged.SourceTempBlobPath, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                // Leave PendingPromotion / log warning so RecoverIncompletePromotionsAsync can finish cleanup safely.
                logger.LogWarning(ex, "Compensation failed for staged file {FileId}; deferred to RecoverIncompletePromotionsAsync.", staged.FileId);
            }
        }
    }

    public async Task<(string Url, string OriginalFileName)> PromotePublicFileAsync(
        Guid fileId,
        string? uploadToken,
        Guid expectedProjectId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        var staged = await ClaimAndStagePublicFileAsync(
            fileId,
            uploadToken,
            expectedProjectId,
            scope,
            confidentiality,
            ownerResourceType,
            ownerResourceId,
            cancellationToken);

        await FinalizeStagedPromotionsAsync([staged], cancellationToken);
        return (staged.Url, staged.OriginalFileName);
    }

    public async Task<(string Url, string OriginalFileName)> PromoteAuthenticatedFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var decision = await accessPolicyService.AuthorizeAsync(
                fileId,
                FileAccessOperation.Promote,
                new FileAccessContext(
                    ActiveTenantId: activeTenantId,
                    ActorSub: actorSub,
                    IsAuthenticated: true),
                cancellationToken);

            if (!decision.Allowed || decision.Metadata == null)
                throw new UnauthorizedAccessException(decision.Reason);

            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken)
                ?? throw new FileNotFoundException($"StoredFileMetadata '{fileId}' not found.");

            // Idempotent & shared-reference safe: if already Permanent in this tenant, reuse without duplicating metadata.
            if (tracked.LifecycleStatus == FileLifecycleStatus.Permanent)
            {
                return ($"/files/download/{tracked.Id}", tracked.OriginalFileName);
            }

            var now = DateTime.UtcNow;
            var sourceTempPath = tracked.BlobPath;
            var targetBlobPath = AzureBlobStorageService.BuildTenantBlobPath(
                tracked.TenantId,
                tracked.Id,
                tracked.OriginalFileName,
                isPublicTemp: false);

            tracked.LifecycleStatus = FileLifecycleStatus.PendingPromotion;
            tracked.PromotionStartedAtUtc = now;
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = actorSub ?? "System";
            await dbContext.SaveChangesAsync(cancellationToken);

            await fileStorageService.CopyTempToPermanentAsync(sourceTempPath, targetBlobPath, cancellationToken);

            tracked.ContainerName = AzureBlobStorageService.permanentContainerName;
            tracked.BlobPath = targetBlobPath;
            tracked.LifecycleStatus = FileLifecycleStatus.Permanent;
            tracked.AccessScope = scope;
            tracked.ConfidentialityLevel = confidentiality;
            tracked.OwnerResourceType = ownerResourceType;
            tracked.OwnerResourceId = ownerResourceId;
            tracked.PromotedAtUtc = now;
            tracked.ExpiresAtUtc = null;
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = actorSub ?? "System";
            tracked.EnsureTenantInvariant();

            await dbContext.SaveChangesAsync(cancellationToken);
            await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, sourceTempPath, cancellationToken);

            return ($"/files/download/{tracked.Id}", tracked.OriginalFileName);
        }
        finally
        {
            fileLock.Release();
        }
    }

    public async Task<(string Url, string OriginalFileName)> PromoteGlobalTemplateFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var decision = await accessPolicyService.AuthorizeAsync(
                fileId,
                FileAccessOperation.Promote,
                new FileAccessContext(
                    ActiveTenantId: activeTenantId,
                    ActorSub: actorSub,
                    IsAuthenticated: true),
                cancellationToken);

            if (!decision.Allowed || decision.Metadata == null)
                throw new UnauthorizedAccessException(decision.Reason);

            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken)
                ?? throw new FileNotFoundException($"StoredFileMetadata '{fileId}' not found.");

            if (tracked.LifecycleStatus == FileLifecycleStatus.Permanent && tracked.AccessScope == FileAccessScope.GlobalTemplate)
            {
                return ($"/files/download/{tracked.Id}", tracked.OriginalFileName);
            }

            var now = DateTime.UtcNow;
            var sourceTempPath = tracked.BlobPath;
            var targetBlobPath = AzureBlobStorageService.BuildTenantBlobPath(
                tenantId: null,
                tracked.Id,
                tracked.OriginalFileName,
                isPublicTemp: false);

            await fileStorageService.CopyTempToPermanentAsync(sourceTempPath, targetBlobPath, cancellationToken);

            tracked.TenantId = null; // Explicitly global template (satisfies CK_StoredFileMetadata_TenantInvariant)
            tracked.ContainerName = AzureBlobStorageService.permanentContainerName;
            tracked.BlobPath = targetBlobPath;
            tracked.LifecycleStatus = FileLifecycleStatus.Permanent;
            tracked.AccessScope = FileAccessScope.GlobalTemplate;
            tracked.ConfidentialityLevel = FileConfidentialityLevel.Public;
            tracked.OwnerResourceType = ownerResourceType;
            tracked.OwnerResourceId = ownerResourceId;
            tracked.PromotedAtUtc = now;
            tracked.ExpiresAtUtc = null;
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = actorSub ?? "System";
            tracked.EnsureTenantInvariant();

            await dbContext.SaveChangesAsync(cancellationToken);
            await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, sourceTempPath, cancellationToken);

            return ($"/files/download/{tracked.Id}", tracked.OriginalFileName);
        }
        finally
        {
            fileLock.Release();
        }
    }

    public async Task<FileAccessDecision> DeleteTempFileAsync(
        Guid fileId,
        FileAccessContext context,
        CancellationToken cancellationToken = default)
    {
        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var decision = await accessPolicyService.AuthorizeAsync(fileId, FileAccessOperation.DeleteTemp, context, cancellationToken);
            if (!decision.Allowed || decision.Metadata == null)
                return decision;

            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken);
            if (tracked == null || tracked.LifecycleStatus != FileLifecycleStatus.Temp)
                return FileAccessDecision.Deny(404, "Temporary file not found.");

            await fileStorageService.DeleteBlobByPathAsync(tracked.ContainerName, tracked.BlobPath, cancellationToken);

            var now = DateTime.UtcNow;
            tracked.LifecycleStatus = FileLifecycleStatus.Deleted;
            tracked.IsDeleted = true;
            tracked.DeletedAt = now;
            tracked.DeletedBy = context.ActorSub ?? "System";
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = context.ActorSub ?? "System";

            await dbContext.SaveChangesAsync(cancellationToken);
            return FileAccessDecision.Permit(tracked, "Temporary file deleted.");
        }
        finally
        {
            fileLock.Release();
        }
    }

    public async Task DeletePermanentFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        CancellationToken cancellationToken = default)
    {
        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken);
            if (tracked == null)
                return;

            if (!tracked.TenantId.HasValue || tracked.TenantId.Value != activeTenantId)
                throw new UnauthorizedAccessException("Cannot delete a permanent file belonging to another tenant or global scope.");

            // WP-0.3A.3 R2-1: Conservative reference-aware deletion check.
            // Never delete a permanent blob if any active domain resource still references it
            // or if reference verification cannot be established conclusively.
            bool hasActiveRefs;
            try
            {
                hasActiveRefs = await HasActiveDomainReferencesAsync(fileId, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Reference check for permanent file {FileId} was inconclusive; preserving blob and metadata.",
                    fileId);
                return;
            }

            if (hasActiveRefs)
            {
                logger.LogInformation(
                    "Preserving permanent file {FileId} because one or more active domain records still reference it.",
                    fileId);
                return;
            }

            await fileStorageService.DeleteBlobByPathAsync(tracked.ContainerName, tracked.BlobPath, cancellationToken);

            var now = DateTime.UtcNow;
            tracked.LifecycleStatus = FileLifecycleStatus.Deleted;
            tracked.IsDeleted = true;
            tracked.DeletedAt = now;
            tracked.DeletedBy = actorSub ?? "System";
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = actorSub ?? "System";

            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            fileLock.Release();
        }
    }

    /// <summary>
    /// Multi-instance concurrency-safe, idempotent temporary file cleanup (WP-0.3A.3 R1-2).
    /// Atomically claims expired Temp rows (or abandoned PendingCleanup leases) via DB-level conditional update
    /// into PendingCleanup with a bounded 5-minute worker lease BEFORE deleting any blob.
    /// Guarantees mutual exclusion with concurrent promotions across multiple API instances and never touches
    /// PendingPromotion, Permanent, or QuarantinedLegacy files.
    /// </summary>
    public async Task<TempCleanupResult> CleanupExpiredTempFilesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var workerClaimToken = Guid.NewGuid().ToString("N");
        var claimLeaseExpiresAt = now.AddMinutes(5);

        List<Guid> claimedIds;

        if (dbContext.Database.IsRelational())
        {
            // Step 1 (PostgreSQL): Select a bounded batch of up to 200 candidate IDs, then atomically claim only
            // those candidates that are still eligible (Temp unconsumed+expired OR expired PendingCleanup lease).
            // Concurrent API instances that pick overlapping IDs safely serialize on the conditional ExecuteUpdateAsync.
            var candidateIds = await dbContext.StoredFileMetadata!
                .AsNoTracking()
                .Where(f => !f.IsDeleted &&
                            ((f.LifecycleStatus == FileLifecycleStatus.Temp &&
                              f.PublicUploadTokenConsumedAtUtc == null &&
                              f.ExpiresAtUtc != null &&
                              f.ExpiresAtUtc <= now) ||
                             (f.LifecycleStatus == FileLifecycleStatus.PendingCleanup &&
                              f.CleanupClaimExpiresAtUtc != null &&
                              f.CleanupClaimExpiresAtUtc <= now)))
                .OrderBy(f => f.ExpiresAtUtc)
                .Select(f => f.Id)
                .Take(200)
                .ToListAsync(cancellationToken);

            if (candidateIds.Count > 0)
            {
                await dbContext.StoredFileMetadata!
                    .Where(f => candidateIds.Contains(f.Id) &&
                                !f.IsDeleted &&
                                ((f.LifecycleStatus == FileLifecycleStatus.Temp &&
                                  f.PublicUploadTokenConsumedAtUtc == null &&
                                  f.ExpiresAtUtc != null &&
                                  f.ExpiresAtUtc <= now) ||
                                 (f.LifecycleStatus == FileLifecycleStatus.PendingCleanup &&
                                  f.CleanupClaimExpiresAtUtc != null &&
                                  f.CleanupClaimExpiresAtUtc <= now)))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(f => f.LifecycleStatus, FileLifecycleStatus.PendingCleanup)
                        .SetProperty(f => f.CleanupClaimToken, workerClaimToken)
                        .SetProperty(f => f.CleanupClaimExpiresAtUtc, claimLeaseExpiresAt)
                        .SetProperty(f => f.UpdatedAt, now)
                        .SetProperty(f => f.UpdatedBy, "TempFileCleanupService"),
                        cancellationToken);
            }

            claimedIds = await dbContext.StoredFileMetadata!
                .AsNoTracking()
                .Where(f => !f.IsDeleted &&
                            f.LifecycleStatus == FileLifecycleStatus.PendingCleanup &&
                            f.CleanupClaimToken == workerClaimToken)
                .OrderBy(f => f.ExpiresAtUtc)
                .Select(f => f.Id)
                .Take(200)
                .ToListAsync(cancellationToken);
        }
        else
        {
            var candidateIds = await dbContext.StoredFileMetadata!
                .AsNoTracking()
                .Where(f => !f.IsDeleted &&
                            ((f.LifecycleStatus == FileLifecycleStatus.Temp &&
                              f.PublicUploadTokenConsumedAtUtc == null &&
                              f.ExpiresAtUtc != null &&
                              f.ExpiresAtUtc <= now) ||
                             (f.LifecycleStatus == FileLifecycleStatus.PendingCleanup &&
                              f.CleanupClaimExpiresAtUtc != null &&
                              f.CleanupClaimExpiresAtUtc <= now)))
                .OrderBy(f => f.ExpiresAtUtc)
                .Select(f => f.Id)
                .Take(200)
                .ToListAsync(cancellationToken);

            claimedIds = [];
            foreach (var cid in candidateIds)
            {
                var fileLock = fileTransitionLocks.GetOrAdd(cid, _ => new SemaphoreSlim(1, 1));
                await fileLock.WaitAsync(cancellationToken);
                try
                {
                    var row = await dbContext.StoredFileMetadata!
                        .FirstOrDefaultAsync(f => f.Id == cid && !f.IsDeleted, cancellationToken);
                    if (row == null)
                        continue;

                    var isExpiredTemp = row.LifecycleStatus == FileLifecycleStatus.Temp &&
                                        !row.PublicUploadTokenConsumedAtUtc.HasValue &&
                                        row.ExpiresAtUtc.HasValue &&
                                        row.ExpiresAtUtc.Value <= now;
                    var isExpiredLease = row.LifecycleStatus == FileLifecycleStatus.PendingCleanup &&
                                         row.CleanupClaimExpiresAtUtc.HasValue &&
                                         row.CleanupClaimExpiresAtUtc.Value <= now;

                    if (!isExpiredTemp && !isExpiredLease)
                        continue;

                    row.LifecycleStatus = FileLifecycleStatus.PendingCleanup;
                    row.CleanupClaimToken = workerClaimToken;
                    row.CleanupClaimExpiresAtUtc = claimLeaseExpiresAt;
                    row.UpdatedAt = now;
                    row.UpdatedBy = "TempFileCleanupService";
                    await dbContext.SaveChangesAsync(cancellationToken);
                    claimedIds.Add(cid);
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Another worker or promotion won the transition; skip safely.
                }
                finally
                {
                    fileLock.Release();
                }
            }
        }

        var deleted = 0;
        var failed = 0;

        // Step 2: Recheck claim ownership before deleting each blob and finalizing Deleted state.
        foreach (var fileId in claimedIds)
        {
            try
            {
                var item = await dbContext.StoredFileMetadata!
                    .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken);

                var leaseCheckUtc = DateTime.UtcNow;
                if (item == null ||
                    item.LifecycleStatus != FileLifecycleStatus.PendingCleanup ||
                    !string.Equals(item.CleanupClaimToken, workerClaimToken, StringComparison.Ordinal) ||
                    !item.CleanupClaimExpiresAtUtc.HasValue ||
                    item.CleanupClaimExpiresAtUtc.Value <= leaseCheckUtc)
                {
                    continue;
                }

                await fileStorageService.DeleteBlobByPathAsync(item.ContainerName, item.BlobPath, cancellationToken);

                item.LifecycleStatus = FileLifecycleStatus.Deleted;
                item.IsDeleted = true;
                item.DeletedAt = DateTime.UtcNow;
                item.DeletedBy = "TempFileCleanupService";
                item.CleanupClaimToken = null;
                item.CleanupClaimExpiresAtUtc = null;
                item.UpdatedAt = DateTime.UtcNow;
                item.UpdatedBy = "TempFileCleanupService";

                await dbContext.SaveChangesAsync(cancellationToken);
                deleted++;
            }
            catch (DbUpdateConcurrencyException ex)
            {
                logger.LogInformation(ex, "Cleanup finalization skipped for {FileId} due to concurrent update.", fileId);
            }
            catch (Exception ex)
            {
                failed++;
                // Leave PendingCleanup with its bounded CleanupClaimExpiresAtUtc so another cycle retries after lease expiry.
                logger.LogWarning(ex, "Failed to delete claimed temp file {FileId}; claim will be recoverable after lease expiry.", fileId);
            }
        }

        return new TempCleanupResult(deleted, failed);
    }

    /// <summary>
    /// Recovers stale PendingPromotion records (where process crashed or DB save failed mid-submission).
    /// If the owning application/entity exists in DB, completes promotion to Permanent.
    /// If the owning entity does NOT exist, cleans up orphaned blobs and marks Deleted (token stays consumed).
    /// </summary>
    public async Task<IncompletePromotionRecoveryResult> RecoverIncompletePromotionsAsync(CancellationToken cancellationToken = default)
    {
        var thresholdMinutes = Math.Clamp(options.Value.StalePromotionRecoveryMinutes, 1, 60);
        var cutoff = DateTime.UtcNow.AddMinutes(-thresholdMinutes);

        var staleItems = await dbContext.StoredFileMetadata!
            .Where(f => !f.IsDeleted &&
                        f.LifecycleStatus == FileLifecycleStatus.PendingPromotion &&
                        f.PromotionStartedAtUtc != null &&
                        f.PromotionStartedAtUtc <= cutoff)
            .OrderBy(f => f.PromotionStartedAtUtc)
            .Take(100)
            .ToListAsync(cancellationToken);

        int finalized = 0, compensated = 0, failed = 0;
        var now = DateTime.UtcNow;

        foreach (var item in staleItems)
        {
            var fileLock = fileTransitionLocks.GetOrAdd(item.Id, _ => new SemaphoreSlim(1, 1));
            await fileLock.WaitAsync(cancellationToken);
            try
            {
                var ownerExists = await OwningRecordExistsAsync(
                    item.OwnerResourceType,
                    item.OwnerResourceId,
                    item.TenantId,
                    cancellationToken);
                var targetPermanentPath = AzureBlobStorageService.BuildTenantBlobPath(
                    item.TenantId,
                    item.Id,
                    item.OriginalFileName,
                    isPublicTemp: false);

                if (ownerExists)
                {
                    await fileStorageService.CopyTempToPermanentAsync(item.BlobPath, targetPermanentPath, cancellationToken);
                    var oldTempPath = item.BlobPath;
                    item.ContainerName = AzureBlobStorageService.permanentContainerName;
                    item.BlobPath = targetPermanentPath;
                    item.LifecycleStatus = FileLifecycleStatus.Permanent;
                    item.PromotedAtUtc = now;
                    item.ExpiresAtUtc = null;
                    item.UpdatedAt = now;
                    item.UpdatedBy = "TempFileCleanupService:Recovery";
                    await dbContext.SaveChangesAsync(cancellationToken);

                    await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, oldTempPath, cancellationToken);
                    finalized++;
                }
                else
                {
                    await SafeDeleteBlobAsync(AzureBlobStorageService.permanentContainerName, targetPermanentPath, cancellationToken);
                    await SafeDeleteBlobAsync(AzureBlobStorageService.tempContainerName, item.BlobPath, cancellationToken);

                    item.LifecycleStatus = FileLifecycleStatus.Deleted;
                    item.IsDeleted = true;
                    item.DeletedAt = now;
                    item.DeletedBy = "TempFileCleanupService:Recovery";
                    item.UpdatedAt = now;
                    item.UpdatedBy = "TempFileCleanupService:Recovery";
                    await dbContext.SaveChangesAsync(cancellationToken);
                    compensated++;
                }
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "Failed to recover incomplete promotion for file {FileId}.", item.Id);
            }
            finally
            {
                fileLock.Release();
            }
        }

        return new IncompletePromotionRecoveryResult(finalized, compensated, failed);
    }

    public async Task<StagedFilePromotion> StageWorkflowFileAsync(
        Guid fileId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.EnforceRegistry)
        {
            throw new InvalidOperationException(
                "File promotion is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement.");
        }

        if (storagePrivacyGuard != null && !await storagePrivacyGuard.EnsureContainersPrivateAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "Storage container privacy verification failed. Protected file promotion is blocked.");
        }

        var activeTenantId = tenantContextService?.TenantId ?? Guid.Empty;
        if (activeTenantId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("A valid server-resolved TenantId is required to promote files.");
        }

        var user = httpContextAccessor?.HttpContext?.User;
        var actorSub = user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? user?.FindFirstValue("sub");

        var fileLock = fileTransitionLocks.GetOrAdd(fileId, _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            var decision = await accessPolicyService.AuthorizeAsync(
                fileId,
                FileAccessOperation.Promote,
                new FileAccessContext(
                    ActiveTenantId: activeTenantId,
                    ActorSub: actorSub,
                    IsAuthenticated: true),
                cancellationToken);

            if (!decision.Allowed || decision.Metadata == null)
                throw new UnauthorizedAccessException(decision.Reason);

            var tracked = await dbContext.StoredFileMetadata!
                .FirstOrDefaultAsync(f => f.Id == fileId && !f.IsDeleted, cancellationToken)
                ?? throw new FileNotFoundException($"StoredFileMetadata '{fileId}' not found.");

            // Idempotent & shared-reference safe: if already Permanent in this tenant, reuse without mutating or deleting blobs.
            if (tracked.LifecycleStatus == FileLifecycleStatus.Permanent)
            {
                return new StagedFilePromotion(
                    FileId: tracked.Id,
                    Url: $"/files/download/{tracked.Id}",
                    OriginalFileName: tracked.OriginalFileName,
                    SourceTempBlobPath: string.Empty,
                    TargetPermanentBlobPath: tracked.BlobPath);
            }

            var now = DateTime.UtcNow;
            var sourceTempPath = tracked.BlobPath;
            var targetPermanentPath = AzureBlobStorageService.BuildTenantBlobPath(
                tracked.TenantId,
                tracked.Id,
                tracked.OriginalFileName,
                isPublicTemp: false);

            tracked.LifecycleStatus = FileLifecycleStatus.PendingPromotion;
            tracked.PromotionStartedAtUtc = now;
            tracked.AccessScope = scope;
            tracked.ConfidentialityLevel = confidentiality;
            tracked.OwnerResourceType = ownerResourceType;
            tracked.OwnerResourceId = ownerResourceId;
            tracked.UpdatedAt = now;
            tracked.UpdatedBy = actorSub ?? "System";
            tracked.EnsureTenantInvariant();

            await dbContext.SaveChangesAsync(cancellationToken);

            // Copy temp -> permanent WITHOUT deleting temp blob.
            // Temp blob is deleted only in FinalizeStagedPromotionsAsync after the owning DB transaction commits.
            await fileStorageService.CopyTempToPermanentAsync(sourceTempPath, targetPermanentPath, cancellationToken);

            return new StagedFilePromotion(
                FileId: tracked.Id,
                Url: $"/files/download/{tracked.Id}",
                OriginalFileName: tracked.OriginalFileName,
                SourceTempBlobPath: sourceTempPath,
                TargetPermanentBlobPath: targetPermanentPath);
        }
        finally
        {
            fileLock.Release();
        }
    }

    public async Task<(string Url, string OriginalFileName)> PromoteWorkflowFileAsync(
        Guid fileId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.EnforceRegistry)
        {
            throw new InvalidOperationException(
                "File promotion is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement.");
        }

        if (storagePrivacyGuard != null && !await storagePrivacyGuard.EnsureContainersPrivateAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "Storage container privacy verification failed. Protected file promotion is blocked.");
        }

        var activeTenantId = tenantContextService?.TenantId ?? Guid.Empty;
        if (activeTenantId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("A valid server-resolved TenantId is required to promote files.");
        }

        var user = httpContextAccessor?.HttpContext?.User;
        var actorSub = user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? user?.FindFirstValue("sub");

        if (scope == FileAccessScope.GlobalTemplate)
        {
            return await PromoteGlobalTemplateFileAsync(
                fileId,
                activeTenantId,
                actorSub,
                ownerResourceType,
                ownerResourceId,
                cancellationToken);
        }

        return await PromoteAuthenticatedFileAsync(
            fileId,
            activeTenantId,
            actorSub,
            scope,
            confidentiality,
            ownerResourceType,
            ownerResourceId,
            cancellationToken);
    }

    public async Task DeleteWorkflowPermanentFileAsync(
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.EnforceRegistry)
        {
            throw new InvalidOperationException(
                "File deletion is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement.");
        }

        if (storagePrivacyGuard != null && !await storagePrivacyGuard.EnsureContainersPrivateAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "Storage container privacy verification failed. Protected file deletion is blocked.");
        }

        var activeTenantId = tenantContextService?.TenantId ?? Guid.Empty;
        if (activeTenantId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("A valid server-resolved TenantId is required to delete files.");
        }

        var user = httpContextAccessor?.HttpContext?.User;
        var actorSub = user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? user?.FindFirstValue("sub");

        await DeletePermanentFileAsync(fileId, activeTenantId, actorSub, cancellationToken);
    }

    /// <summary>
    /// Enforces authoritative project/RFQ publication and deadline eligibility before accepting public uploads (WP-0.3A.1 H5).
    /// </summary>
    public async Task<Guid?> ResolvePublicProjectTenantIdAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
            return null;

        var project = await dbContext.ProcurementProjects!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(p => p.ProcurementMode)
            .Include(p => p.BiddingDocuments.Where(d => !d.IsDeleted))
            .Include(p => p.BiddingRounds.Where(r => !r.IsDeleted))
            .Include(p => p.BiddingActivitySchedules)
                .ThenInclude(s => s.ProcurementActivityType)
            .FirstOrDefaultAsync(p => p.Id == projectId && !p.IsDeleted, cancellationToken);

        if (project != null)
        {
            if (closedOrUnpublishedStatuses.Contains(project.Status ?? string.Empty))
                return null;

            var modeName = project.ProcurementMode?.Name?.Trim().ToLowerInvariant() ?? string.Empty;
            var isCompetitiveMode =
                !modeName.Contains("small value") &&
                !modeName.Contains("shopping") &&
                !modeName.Contains("direct contracting") &&
                !modeName.Contains("direct acquisition") &&
                !modeName.Contains("negotiated") &&
                !modeName.Contains("emergency") &&
                !modeName.Contains("repeat order") &&
                (modeName.Contains("public bidding") || modeName.Contains("competitive") || modeName.Contains("bidding"));

            var activeRound = project.BiddingRounds
                .FirstOrDefault(r => !r.IsDeleted && r.Status == BiddingRoundStatus.Active);

            // Phase A.2.1c (NEW-2): Share centralized portal visibility check across upload, listing, detail, validation, and submission.
            var isPubliclyVisible = ERPEZ.Application.Services.BiddingRoundContextValidator.IsPubliclyVisibleForPortal(
                project, activeRound, isCompetitiveMode, allowedPublicProjectStatuses);

            if (!isPubliclyVisible)
                return null;

            var submissionSchedule = project.BiddingActivitySchedules
                .FirstOrDefault(s => !s.IsDeleted &&
                                     s.ProcurementActivityType?.SystemRole == ProcurementActivitySystemRole.SubmissionOpeningOfBids &&
                                     (activeRound == null || s.BiddingRoundId == activeRound.Id));

            var submissionDeadline = submissionSchedule != null
                ? (submissionSchedule.EndDate != default ? submissionSchedule.EndDate : submissionSchedule.StartDate)
                : (DateTime?)null;

            if (submissionDeadline.HasValue && DateTime.UtcNow > submissionDeadline.Value)
                return null;

            return project.TenantId != Guid.Empty ? project.TenantId : null;
        }

        // Standalone public RFQ opportunity
        var rfq = await dbContext.RFQs!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == projectId && !r.IsDeleted, cancellationToken);

        if (rfq == null || rfq.Status != StatusEnum.Approved)
            return null;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (rfq.Deadline.HasValue && rfq.Deadline.Value < today)
            return null;

        return rfq.TenantId != Guid.Empty ? rfq.TenantId : null;
    }

    private async Task<bool> OwningRecordExistsAsync(
        string? ownerResourceType,
        Guid? ownerResourceId,
        Guid? expectedTenantId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerResourceType) || !ownerResourceId.HasValue || ownerResourceId.Value == Guid.Empty)
            return false;

        if (string.Equals(ownerResourceType, "BACAppointment", StringComparison.OrdinalIgnoreCase))
        {
            if (dbContext.BACAppointments == null)
                return false;

            return await dbContext.BACAppointments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a =>
                    a.Id == ownerResourceId.Value &&
                    !a.IsDeleted &&
                    (!expectedTenantId.HasValue || a.TenantId == expectedTenantId.Value),
                    cancellationToken);
        }

        if (string.Equals(ownerResourceType, "ApplicationUploadedDocument", StringComparison.OrdinalIgnoreCase))
        {
            return await dbContext.PublicSupplierApplications!
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a =>
                    a.Id == ownerResourceId.Value &&
                    !a.IsDeleted &&
                    (!expectedTenantId.HasValue || a.TenantId == expectedTenantId.Value),
                    cancellationToken);
        }

        if (string.Equals(ownerResourceType, "SupplierBidItem", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ownerResourceType, "SupplierRequirement", StringComparison.OrdinalIgnoreCase))
        {
            return await dbContext.PublicSupplierApplications!
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a =>
                    a.Id == ownerResourceId.Value &&
                    !a.IsDeleted &&
                    (!expectedTenantId.HasValue || a.TenantId == expectedTenantId.Value),
                    cancellationToken)
                || await dbContext.SupplierBids!
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(b => b.Id == ownerResourceId.Value && !b.IsDeleted, cancellationToken);
        }

        return false;
    }

    /// <summary>
    /// Scans all active (!IsDeleted) domain tables across Planning and Procurement for any remaining
    /// reference to fileId (by GUID column or /files/download/{fileId} URL).
    /// </summary>
    private async Task<bool> HasActiveDomainReferencesAsync(Guid fileId, CancellationToken cancellationToken)
    {
        var idStr = fileId.ToString("D");

        if (dbContext.OPCRItemMOVs != null &&
            await dbContext.OPCRItemMOVs.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && (x.FileId == fileId || (x.AttachedUrl != null && x.AttachedUrl.Contains(idStr))), cancellationToken))
            return true;

        if (dbContext.OPCRActivityMOVs != null &&
            await dbContext.OPCRActivityMOVs.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.Url != null && x.Url.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.KPIModeOfVerifications != null &&
            await dbContext.KPIModeOfVerifications.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.Url != null && x.Url.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.MarketScopings != null &&
            await dbContext.MarketScopings.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SignedDocumentFileId == fileId, cancellationToken))
            return true;

        if (dbContext.MarketScopingActivityAttachments != null &&
            await dbContext.MarketScopingActivityAttachments.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.FileUrl != null && x.FileUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.MarketScopingParameterAttachments != null &&
            await dbContext.MarketScopingParameterAttachments.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.FileUrl != null && x.FileUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.ProcurementItems != null &&
            await dbContext.ProcurementItems.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ImageURL != null && x.ImageURL.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.SupplierRequirements != null &&
            await dbContext.SupplierRequirements.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.Url != null && x.Url.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.ApplicationUploadedDocuments != null &&
            await dbContext.ApplicationUploadedDocuments.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.BlobStorageUrl != null && x.BlobStorageUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.ProcurementProjects != null &&
            await dbContext.ProcurementProjects.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ApprovalAttachmentFileId == fileId, cancellationToken))
            return true;

        if (dbContext.ProcurementProjectApprovalEvents != null &&
            await dbContext.ProcurementProjectApprovalEvents.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.AttachmentFileId == fileId, cancellationToken))
            return true;

        if (dbContext.NoticeOfAwards != null &&
            await dbContext.NoticeOfAwards.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SignedDocumentFileId == fileId, cancellationToken))
            return true;

        if (dbContext.NoticeOfAwardMilestones != null &&
            await dbContext.NoticeOfAwardMilestones.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.FileId == fileId, cancellationToken))
            return true;

        if (dbContext.Contracts != null &&
            await dbContext.Contracts.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SignedContractFileId == fileId, cancellationToken))
            return true;

        if (dbContext.NoticeToProceeds != null &&
            await dbContext.NoticeToProceeds.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SignedDocumentFileId == fileId, cancellationToken))
            return true;

        if (dbContext.DirectAcquisitions != null &&
            await dbContext.DirectAcquisitions.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ApprovedFileId == fileId, cancellationToken))
            return true;

        if (dbContext.DirectAcquisitionDocuments != null &&
            await dbContext.DirectAcquisitionDocuments.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && (x.FileId == fileId || (x.BlobUrl != null && x.BlobUrl.Contains(idStr))), cancellationToken))
            return true;

        if (dbContext.DirectContractings != null &&
            await dbContext.DirectContractings.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ApprovedFileId == fileId, cancellationToken))
            return true;

        if (dbContext.PurchaseOrders != null &&
            await dbContext.PurchaseOrders.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SupportingDocumentUrl != null && x.SupportingDocumentUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.SupplierBids != null &&
            await dbContext.SupplierBids.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && ((x.QuotationDocumentUrl != null && x.QuotationDocumentUrl.Contains(idStr)) || (x.SignatureUrl != null && x.SignatureUrl.Contains(idStr))), cancellationToken))
            return true;

        if (dbContext.SupplierBidItems != null &&
            await dbContext.SupplierBidItems.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && (x.BrochureFileId == fileId || (x.BrochureFileUrl != null && x.BrochureFileUrl.Contains(idStr))), cancellationToken))
            return true;

        if (dbContext.MasterDocumentTypes != null &&
            await dbContext.MasterDocumentTypes.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.TemplateFileUrl != null && x.TemplateFileUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.ProjectDocumentChecklists != null &&
            await dbContext.ProjectDocumentChecklists.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.CustomTemplateFileUrl != null && x.CustomTemplateFileUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.AOBs != null &&
            await dbContext.AOBs.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SignedDocumentUrl != null && x.SignedDocumentUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.DirectContractingProposals != null &&
            await dbContext.DirectContractingProposals.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ExclusivityDocumentUrl != null && x.ExclusivityDocumentUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.DirectContractingProposalItems != null &&
            await dbContext.DirectContractingProposalItems.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.BrochureFileUrl != null && x.BrochureFileUrl.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.CSEItems != null &&
            await dbContext.CSEItems.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ImageURL != null && x.ImageURL.Contains(idStr), cancellationToken))
            return true;

        if (dbContext.BACAppointments != null &&
            await dbContext.BACAppointments.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.SupportingDocumentFileId == fileId, cancellationToken))
            return true;

        return false;
    }

    private async Task<(long Size, string Checksum)> ComputeHashAndUploadTempAsync(
        Stream stream,
        string blobPath,
        string contentType,
        CancellationToken cancellationToken)
    {
        // Stream to temp file or compute SHA-256 without double-buffering unbounded memory.
        // Callers enforce 25 MB cap prior to invoking Upload.
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        var actualSize = buffer.Length;
        buffer.Position = 0;
        var checksum = Convert.ToHexString(await SHA256.HashDataAsync(buffer, cancellationToken));
        buffer.Position = 0;

        await fileStorageService.UploadTempToPathAsync(buffer, blobPath, contentType, cancellationToken);
        return (actualSize, checksum);
    }

    private async Task SafeDeleteBlobAsync(string containerName, string blobPath, CancellationToken cancellationToken)
    {
        try
        {
            await fileStorageService.DeleteBlobByPathAsync(containerName, blobPath, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Best-effort blob delete failed for {Container}/{BlobPath}", containerName, blobPath);
        }
    }
}
