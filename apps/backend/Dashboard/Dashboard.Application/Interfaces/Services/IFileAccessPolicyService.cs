using ERPEZ.Domain.Entities.Storage;

namespace ERPEZ.Application.Interfaces.Services;

public enum FileAccessOperation
{
    Download,
    Preview,
    GenerateDownloadUrl,
    DeleteTemp,
    Promote
}

public sealed record FileAccessContext(
    Guid? ActiveTenantId,
    string? ActorSub,
    bool IsAuthenticated,
    bool IsPublicPortalRequest = false,
    Guid? ExpectedProjectId = null,
    string? PublicUploadToken = null,
    string? ExpectedOwnerResourceType = null,
    Guid? ExpectedOwnerResourceId = null,
    Guid? ExpectedBiddingRoundId = null);

public sealed record FileAccessDecision(
    bool Allowed,
    int HttpStatusCode,
    string Reason,
    StoredFileMetadata? Metadata = null)
{
    public static FileAccessDecision Permit(StoredFileMetadata metadata, string reason = "Authorized") =>
        new(true, 200, reason, metadata);

    public static FileAccessDecision Deny(int httpStatusCode, string reason, StoredFileMetadata? metadata = null) =>
        new(false, httpStatusCode, reason, metadata);
}

/// <summary>
/// Single centralized file authorization boundary (WP-0.3).
/// Enforces tenant ownership, lifecycle status, uploader ownership, access scope,
/// confidentiality classification, raw SAS retirement, and SealedFinancialBid fail-closed protection
/// (which WP-0.4 will extend with Envelope 1 Passed + Envelope2Opened enforcement).
/// </summary>
public interface IFileAccessPolicyService
{
    Task<FileAccessDecision> AuthorizeAsync(
        Guid fileId,
        FileAccessOperation operation,
        FileAccessContext context,
        CancellationToken cancellationToken = default);
}
