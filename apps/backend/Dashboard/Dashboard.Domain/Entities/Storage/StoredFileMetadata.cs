using ERPEZ.Domain.Common;

namespace ERPEZ.Domain.Entities.Storage;

public enum FileLifecycleStatus
{
    Temp,
    PendingPromotion,
    PendingCleanup,
    Permanent,
    Deleted,
    QuarantinedLegacy,
    MissingBlob
}

public enum FileAccessScope
{
    TenantInternal,
    PublicNotice,
    GlobalTemplate,
    BidSubmissionEnvelope1,
    BidSubmissionEnvelope2
}

public enum FileConfidentialityLevel
{
    Public,
    Internal,
    Confidential,
    SealedFinancialBid
}

/// <summary>
/// Centralized file metadata registry (WP-0.3).
/// Establishes authoritative tenant ownership, lifecycle status, confidentiality classification,
/// and exact blob path without requiring legacy blobs to be renamed or moved.
/// </summary>
public class StoredFileMetadata : BaseEntity
{
    /// <summary>
    /// Server-derived owning TenantId.
    /// Nullable ONLY when AccessScope == GlobalTemplate or LifecycleStatus == QuarantinedLegacy.
    /// </summary>
    public Guid? TenantId { get; set; }

    public string StorageProvider { get; set; } = "AzureBlob";

    public string ContainerName { get; set; } = "temp";

    /// <summary>
    /// Exact blob key within ContainerName.
    /// Supports both legacy flat keys ({fileId}_{name}) and tenant-prefixed keys ({tenantId:N}/{fileId:N}/{sanitized}).
    /// </summary>
    public string BlobPath { get; set; } = string.Empty;

    public string OriginalFileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = "application/octet-stream";

    public long FileSizeBytes { get; set; }

    public string? Sha256Checksum { get; set; }

    public FileLifecycleStatus LifecycleStatus { get; set; } = FileLifecycleStatus.Temp;

    public FileAccessScope AccessScope { get; set; } = FileAccessScope.TenantInternal;

    public FileConfidentialityLevel ConfidentialityLevel { get; set; } = FileConfidentialityLevel.Internal;

    public string? OwnerResourceType { get; set; }

    public Guid? OwnerResourceId { get; set; }

    /// <summary>
    /// Keycloak subject identifier (sub) of the authenticated uploader. Null for anonymous public uploads.
    /// </summary>
    public string? UploadedBySub { get; set; }

    /// <summary>
    /// Intended ProcurementProjectId bound to an anonymous public portal upload.
    /// </summary>
    public Guid? PublicUploadProjectId { get; set; }

    /// <summary>
    /// SHA-256 hex hash of the opaque one-time upload claim token issued on public upload.
    /// Raw tokens are never persisted.
    /// </summary>
    public string? PublicUploadTokenHash { get; set; }

    /// <summary>
    /// UTC timestamp when the one-time public upload token was atomically consumed.
    /// </summary>
    public DateTime? PublicUploadTokenConsumedAtUtc { get; set; }

    public DateTime? ExpiresAtUtc { get; set; }

    public DateTime? PromotionStartedAtUtc { get; set; }

    public DateTime? PromotedAtUtc { get; set; }

    /// <summary>
    /// Worker ownership token acquired atomically before deleting an expired temp blob (WP-0.3A.3 R1-2).
    /// </summary>
    public string? CleanupClaimToken { get; set; }

    /// <summary>
    /// Bounded lease expiry for a PendingCleanup claim so crashed workers never permanently strand files.
    /// </summary>
    public DateTime? CleanupClaimExpiresAtUtc { get; set; }

    /// <summary>
    /// Enforces the domain invariant that TenantId may be null ONLY for GlobalTemplate or QuarantinedLegacy records.
    /// </summary>
    public bool SatisfiesTenantInvariant() =>
        TenantId.HasValue ||
        AccessScope == FileAccessScope.GlobalTemplate ||
        LifecycleStatus == FileLifecycleStatus.QuarantinedLegacy;

    public void EnsureTenantInvariant()
    {
        if (!SatisfiesTenantInvariant())
        {
            throw new InvalidOperationException(
                $"StoredFileMetadata '{Id}' violates tenant ownership invariant: TenantId is required when AccessScope='{AccessScope}' and LifecycleStatus='{LifecycleStatus}'.");
        }
    }
}
