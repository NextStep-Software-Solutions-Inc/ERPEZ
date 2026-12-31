using System.Security.Cryptography;
using System.Text;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Single centralized, fail-closed file authorization boundary (WP-0.3 + WP-0.4).
/// Implements both IFileAccessPolicyService and IFileAccessAuthorizer (no competing mechanisms).
/// Never falls back permissively for unregistered, deleted, missing, or quarantined files.
/// Enforces RA 12009 Envelope 2 confidentiality (Envelope1Result == Passed AND Envelope2Opened == true)
/// via IEnvelopeConfidentialityGuard before any storage lookup and records structured audit events.
/// </summary>
public sealed class FileAccessPolicyService(
    ApplicationDbContext dbContext,
    IEnvelopeConfidentialityGuard? envelopeConfidentialityGuard = null,
    IFileAccessAuditSink? auditSink = null,
    ILogger<FileAccessPolicyService>? logger = null)
    : IFileAccessAuthorizer
{
    private readonly IEnvelopeConfidentialityGuard envelopeGuard =
        envelopeConfidentialityGuard ?? new EnvelopeConfidentialityGuard(dbContext);

    public async Task<FileAccessDecision> AuthorizeAsync(
        Guid fileId,
        FileAccessOperation operation,
        FileAccessContext context,
        CancellationToken cancellationToken = default)
    {
        var decision = await EvaluateCoreAsync(fileId, operation, context, cancellationToken);

        if (auditSink != null)
        {
            try
            {
                auditSink.Record(new FileAccessAuditEvent(
                    TimestampUtc: DateTime.UtcNow,
                    FileId: fileId,
                    Operation: operation,
                    Allowed: decision.Allowed,
                    HttpStatusCode: decision.HttpStatusCode,
                    Reason: decision.Reason,
                    TenantId: context.ActiveTenantId ?? decision.Metadata?.TenantId,
                    ActorSub: context.ActorSub,
                    OwnerResourceType: decision.Metadata?.OwnerResourceType ?? context.ExpectedOwnerResourceType,
                    OwnerResourceId: decision.Metadata?.OwnerResourceId ?? context.ExpectedOwnerResourceId));
            }
            catch (Exception ex)
            {
                // WP-0.4b M-3: Audit sink failures are non-authoritative and must never alter
                // the authorization outcome or expose sensitive contents/tokens/secrets.
                logger?.LogError(
                    ex,
                    "FILE_ACCESS_AUDIT_SINK_FAILURE fileId={FileId} operation={Operation} allowed={Allowed} httpStatus={HttpStatus}",
                    fileId,
                    operation,
                    decision.Allowed,
                    decision.HttpStatusCode);
            }
        }

        return decision;
    }

    private async Task<FileAccessDecision> EvaluateCoreAsync(
        Guid fileId,
        FileAccessOperation operation,
        FileAccessContext context,
        CancellationToken cancellationToken)
    {
        if (fileId == Guid.Empty)
        {
            return FileAccessDecision.Deny(404, "Invalid file identifier.");
        }

        var metadata = await dbContext.StoredFileMetadata!
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == fileId, cancellationToken);

        // 1. Unknown, unregistered, deleted, missing, or in-flight pending-promotion/cleanup files ALWAYS fail closed.
        if (metadata == null ||
            metadata.IsDeleted ||
            metadata.LifecycleStatus is FileLifecycleStatus.Deleted
                or FileLifecycleStatus.MissingBlob
                or FileLifecycleStatus.PendingPromotion
                or FileLifecycleStatus.PendingCleanup)
        {
            return FileAccessDecision.Deny(404, "File not found.");
        }

        // 2. Quarantined legacy blobs are never accessible through tenant or public downloads.
        if (metadata.LifecycleStatus == FileLifecycleStatus.QuarantinedLegacy)
        {
            return FileAccessDecision.Deny(403, "File is quarantined pending administrative classification.", metadata);
        }

        // 3. Raw SAS URL exposure is retired for all private/confidential/sealed files.
        if (operation == FileAccessOperation.GenerateDownloadUrl)
        {
            return FileAccessDecision.Deny(
                410,
                "Direct SAS URL generation is retired. Use authenticated backend streaming at /files/download/{fileId}.",
                metadata);
        }

        // 4. Global templates (e.g., MasterDocumentTypes templates): read-only access for authenticated or public portal.
        if (metadata.AccessScope == FileAccessScope.GlobalTemplate)
        {
            if (operation is FileAccessOperation.Download or FileAccessOperation.Preview &&
                metadata.LifecycleStatus == FileLifecycleStatus.Permanent)
            {
                return FileAccessDecision.Permit(metadata, "Global template read authorized.");
            }

            return FileAccessDecision.Deny(403, "Global templates are read-only.", metadata);
        }

        // 5. Public notices (bid-notice attachments): read-only when permanent and matching project if supplied.
        if (metadata.AccessScope == FileAccessScope.PublicNotice &&
            operation is FileAccessOperation.Download or FileAccessOperation.Preview)
        {
            if (metadata.LifecycleStatus != FileLifecycleStatus.Permanent)
            {
                return FileAccessDecision.Deny(404, "Public notice file is not available.", metadata);
            }

            if (context.ExpectedProjectId.HasValue &&
                metadata.OwnerResourceId.HasValue &&
                metadata.OwnerResourceId.Value != context.ExpectedProjectId.Value)
            {
                return FileAccessDecision.Deny(403, "Public notice file does not belong to the requested project.", metadata);
            }

            return FileAccessDecision.Permit(metadata, "Public notice read authorized.");
        }

        // 6. Public portal promotion of anonymous temp uploads: requires valid, unexpired, unused, project-bound upload token.
        if (operation == FileAccessOperation.Promote && context.IsPublicPortalRequest)
        {
            if (metadata.LifecycleStatus != FileLifecycleStatus.Temp)
            {
                return FileAccessDecision.Deny(403, "Public upload is not in a promotable temporary state.", metadata);
            }

            if (!metadata.PublicUploadProjectId.HasValue ||
                !context.ExpectedProjectId.HasValue ||
                metadata.PublicUploadProjectId.Value != context.ExpectedProjectId.Value)
            {
                return FileAccessDecision.Deny(403, "Uploaded file is not bound to the target procurement project.", metadata);
            }

            if (metadata.PublicUploadTokenConsumedAtUtc.HasValue)
            {
                return FileAccessDecision.Deny(403, "Public upload token has already been consumed.", metadata);
            }

            if (metadata.ExpiresAtUtc.HasValue && metadata.ExpiresAtUtc.Value <= DateTime.UtcNow)
            {
                return FileAccessDecision.Deny(410, "Public upload token has expired. Please re-upload the file.", metadata);
            }

            if (string.IsNullOrWhiteSpace(metadata.PublicUploadTokenHash) ||
                string.IsNullOrWhiteSpace(context.PublicUploadToken) ||
                !VerifyTokenHashConstantTime(context.PublicUploadToken, metadata.PublicUploadTokenHash))
            {
                return FileAccessDecision.Deny(403, "Invalid or missing public upload claim token.", metadata);
            }

            return FileAccessDecision.Permit(metadata, "Public upload token verified.");
        }

        // 7. All remaining operations require an authenticated caller and strict tenant ownership match
        //    (evaluated BEFORE Envelope 2 status so cross-tenant callers cannot probe Envelope 2 state).
        if (!context.IsAuthenticated)
        {
            return FileAccessDecision.Deny(401, "Authentication is required to access this file.", metadata);
        }

        if (!metadata.TenantId.HasValue || !context.ActiveTenantId.HasValue || metadata.TenantId.Value != context.ActiveTenantId.Value)
        {
            return FileAccessDecision.Deny(403, "Access denied: file belongs to another tenant.", metadata);
        }

        // 8. Optional resource-owner binding verification when caller specifies expected parent resource.
        if (!string.IsNullOrWhiteSpace(context.ExpectedOwnerResourceType) &&
            !string.Equals(metadata.OwnerResourceType, context.ExpectedOwnerResourceType, StringComparison.OrdinalIgnoreCase))
        {
            return FileAccessDecision.Deny(403, "Access denied: file resource type mismatch.", metadata);
        }

        if (context.ExpectedOwnerResourceId.HasValue &&
            metadata.OwnerResourceId.HasValue &&
            metadata.OwnerResourceId.Value != context.ExpectedOwnerResourceId.Value)
        {
            return FileAccessDecision.Deny(403, "Access denied: file does not belong to the requested resource.", metadata);
        }

        // 9. WP-0.4: Centralized RA 12009 Envelope 2 Confidentiality Enforcement.
        //    Requires Envelope1Result == "Passed" AND Envelope2Opened == true before download or preview.
        if (operation is FileAccessOperation.Download or FileAccessOperation.Preview)
        {
            var envelopeDecision = await envelopeGuard.EvaluateFileAccessAsync(
                metadata,
                context.ActiveTenantId.Value,
                context.ExpectedBiddingRoundId,
                cancellationToken);

            if (!envelopeDecision.Allowed)
            {
                return FileAccessDecision.Deny(403, envelopeDecision.Reason, metadata);
            }
        }

        // 10. Temporary-file rules: uploader ownership required for delete, download, preview, or authenticated promotion.
        if (metadata.LifecycleStatus == FileLifecycleStatus.Temp)
        {
            if (metadata.ExpiresAtUtc.HasValue && metadata.ExpiresAtUtc.Value <= DateTime.UtcNow)
            {
                return FileAccessDecision.Deny(410, "Temporary file has expired.", metadata);
            }

            // Anonymous public temp uploads cannot be accessed or deleted by arbitrary authenticated users before promotion.
            if (string.IsNullOrWhiteSpace(metadata.UploadedBySub))
            {
                return FileAccessDecision.Deny(403, "Temporary public upload cannot be accessed directly before submission.", metadata);
            }

            if (string.IsNullOrWhiteSpace(context.ActorSub) ||
                !string.Equals(metadata.UploadedBySub, context.ActorSub, StringComparison.Ordinal))
            {
                return FileAccessDecision.Deny(403, "Only the original uploader may access or delete this temporary file.", metadata);
            }

            return FileAccessDecision.Permit(metadata, "Temporary file uploader ownership verified.");
        }

        // 11. Permanent tenant-scoped file: cannot be deleted via temp-delete endpoint.
        if (operation == FileAccessOperation.DeleteTemp)
        {
            return FileAccessDecision.Deny(403, "Permanent files cannot be deleted via the temporary-file delete endpoint.", metadata);
        }

        return FileAccessDecision.Permit(metadata, "Tenant file access authorized.");
    }

    public static string ComputeTokenSha256Hex(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim()));
        return Convert.ToHexString(bytes);
    }

    private static bool VerifyTokenHashConstantTime(string rawToken, string expectedHexHash)
    {
        var actualBytes = Encoding.ASCII.GetBytes(ComputeTokenSha256Hex(rawToken));
        var expectedBytes = Encoding.ASCII.GetBytes(expectedHexHash.Trim().ToUpperInvariant());
        return actualBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }
}
