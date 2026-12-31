using ERPEZ.Domain.Entities.Storage;

namespace ERPEZ.Application.Interfaces.Services;

public sealed record PublicFileUploadResult(
    Guid FileId,
    string UploadToken,
    DateTime ExpiresAtUtc);

public sealed record StagedFilePromotion(
    Guid FileId,
    string Url,
    string OriginalFileName,
    string SourceTempBlobPath,
    string TargetPermanentBlobPath);

public sealed record TempCleanupResult(
    int DeletedCount,
    int FailedCount);

public sealed record IncompletePromotionRecoveryResult(
    int FinalizedCount,
    int CompensatedCount,
    int FailedCount);

/// <summary>
/// Manages StoredFileMetadata registration, tenant-isolated blob uploads, opaque one-time public upload tokens,
/// atomic two-phase promotion with compensation/recovery, authorized deletion, and concurrency-safe cleanup (WP-0.3).
/// </summary>
public interface IFileRegistryService
{
    Task<StoredFileMetadata> UploadAuthenticatedTempAsync(
        Stream stream,
        string fileName,
        string contentType,
        long fileSizeBytes,
        Guid tenantId,
        string uploadedBySub,
        CancellationToken cancellationToken = default);

    Task<PublicFileUploadResult> UploadPublicTempAsync(
        Stream stream,
        string fileName,
        string contentType,
        long fileSizeBytes,
        Guid projectId,
        Guid projectTenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 1 of recoverable public promotion: atomically consumes the one-time token,
    /// transitions Temp -> PendingPromotion, and copies blob to permanent (retaining temp until Finalize).
    /// </summary>
    Task<StagedFilePromotion> ClaimAndStagePublicFileAsync(
        Guid fileId,
        string? uploadToken,
        Guid expectedProjectId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 2 (after owning entity DB persistence succeeds): transitions PendingPromotion -> Permanent
    /// and best-effort deletes temp copies.
    /// </summary>
    Task FinalizeStagedPromotionsAsync(
        IEnumerable<StagedFilePromotion> stagedPromotions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Compensation on failed submission: marks PendingPromotion records as Deleted (keeping tokens consumed
    /// so they are NEVER reusable) and best-effort deletes orphaned permanent and temp blobs.
    /// </summary>
    Task CompensateStagedPromotionsAsync(
        IEnumerable<StagedFilePromotion> stagedPromotions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Single-step convenience wrapper for public promotion (ClaimAndStage + Finalize).
    /// </summary>
    Task<(string Url, string OriginalFileName)> PromotePublicFileAsync(
        Guid fileId,
        string? uploadToken,
        Guid expectedProjectId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    Task<(string Url, string OriginalFileName)> PromoteAuthenticatedFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    Task<(string Url, string OriginalFileName)> PromoteGlobalTemplateFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    Task<FileAccessDecision> DeleteTempFileAsync(
        Guid fileId,
        FileAccessContext context,
        CancellationToken cancellationToken = default);

    Task DeletePermanentFileAsync(
        Guid fileId,
        Guid activeTenantId,
        string? actorSub,
        CancellationToken cancellationToken = default);

    Task<TempCleanupResult> CleanupExpiredTempFilesAsync(CancellationToken cancellationToken = default);

    Task<IncompletePromotionRecoveryResult> RecoverIncompletePromotionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 1 of recovery-safe authenticated workflow promotion (WP-0.3A.3 / Phase B0.2c):
    /// derives TenantId and ActorSub from the active server context, verifies container privacy and tenant ownership,
    /// records PendingPromotion with OwnerResourceType/OwnerResourceId, and copies temp -> permanent
    /// WITHOUT deleting the temporary blob (temp deletion occurs only in FinalizeStagedPromotionsAsync
    /// after the owning domain transaction commits).
    /// </summary>
    Task<StagedFilePromotion> StageWorkflowFileAsync(
        Guid fileId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Server-context workflow promotion helper: derives TenantId and ActorSub from the active server context,
    /// verifies container privacy, and promotes Temp -> Permanent (or GlobalTemplate with TenantId = null).
    /// Idempotent for shared same-tenant permanent files (never creates duplicate metadata rows).
    /// </summary>
    Task<(string Url, string OriginalFileName)> PromoteWorkflowFileAsync(
        Guid fileId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Server-context permanent file deletion helper: derives TenantId and ActorSub from the active server context
    /// and soft-deletes the blob and metadata only after verifying tenant ownership.
    /// </summary>
    Task DeleteWorkflowPermanentFileAsync(
        Guid fileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves TenantId ONLY if the project or standalone RFQ is published, open, and currently accepting public applications.
    /// </summary>
    Task<Guid?> ResolvePublicProjectTenantIdAsync(Guid projectId, CancellationToken cancellationToken = default);
}
