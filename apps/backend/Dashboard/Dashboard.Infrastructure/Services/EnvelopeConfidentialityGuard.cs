using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Centralized Envelope 2 (Sealed Financial Bid) confidentiality guard (WP-0.4).
/// Enforces Envelope1Result == "Passed" AND Envelope2Opened == true before any Envelope 2
/// document download, preview, or financial DTO disclosure.
/// </summary>
public sealed class EnvelopeConfidentialityGuard(ApplicationDbContext dbContext) : IEnvelopeConfidentialityGuard
{
    public static bool EvaluateOpeningRecord(BidOpeningRecord? openingRecord) =>
        openingRecord != null &&
        !openingRecord.IsDeleted &&
        string.Equals(openingRecord.Envelope1Result, "Passed", StringComparison.OrdinalIgnoreCase) &&
        openingRecord.Envelope2Opened;

    public bool IsEnvelope2Accessible(BidOpeningRecord? openingRecord) =>
        EvaluateOpeningRecord(openingRecord);

    public async Task<EnvelopeAccessDecision> EvaluateFileAccessAsync(
        StoredFileMetadata metadata,
        Guid activeTenantId,
        CancellationToken cancellationToken = default)
    {
        var isMarkedEnvelope2 =
            metadata.ConfidentialityLevel == FileConfidentialityLevel.SealedFinancialBid ||
            metadata.AccessScope == FileAccessScope.BidSubmissionEnvelope2;

        Guid? applicationId = null;
        var isChecklistEnvelope2 = false;

        // Cross-check registry classification against ApplicationUploadedDocument + ProjectDocumentChecklist
        // when the file belongs to a bid application, catching any classification drift fail-closed.
        var isApplicationDoc =
            isMarkedEnvelope2 ||
            string.Equals(metadata.OwnerResourceType, "ApplicationUploadedDocument", StringComparison.OrdinalIgnoreCase) ||
            metadata.AccessScope == FileAccessScope.BidSubmissionEnvelope1;

        if (isApplicationDoc)
        {
            if (string.Equals(metadata.OwnerResourceType, "ApplicationUploadedDocument", StringComparison.OrdinalIgnoreCase) &&
                metadata.OwnerResourceId.HasValue &&
                metadata.OwnerResourceId.Value != Guid.Empty)
            {
                applicationId = metadata.OwnerResourceId.Value;
            }

            if (dbContext.ApplicationUploadedDocuments != null)
            {
                var idStr = metadata.Id.ToString("D");
                var uploadedDoc = await dbContext.ApplicationUploadedDocuments
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Include(d => d.ChecklistItem)
                        .ThenInclude(c => c.MasterDocumentType)
                    .FirstOrDefaultAsync(
                        d => !d.IsDeleted &&
                             d.TenantId == activeTenantId &&
                             d.BlobStorageUrl != null &&
                             d.BlobStorageUrl.Contains(idStr),
                        cancellationToken);

                if (uploadedDoc != null)
                {
                    applicationId ??= uploadedDoc.ApplicationId;
                    var envType = uploadedDoc.ChecklistItem != null && uploadedDoc.ChecklistItem.EnvelopeType != 0
                        ? uploadedDoc.ChecklistItem.EnvelopeType
                        : (uploadedDoc.ChecklistItem?.MasterDocumentType?.EnvelopeType ?? 1);
                    if (envType == 2)
                    {
                        isChecklistEnvelope2 = true;
                    }
                }
            }
        }

        // Not an Envelope 2 financial bid document -> no Envelope 2 sealing restriction applies.
        if (!isMarkedEnvelope2 && !isChecklistEnvelope2)
        {
            return new EnvelopeAccessDecision(true, "Not an Envelope 2 financial bid document.");
        }

        if (!applicationId.HasValue || applicationId.Value == Guid.Empty)
        {
            return new EnvelopeAccessDecision(
                false,
                "Sealed financial bid (Envelope 2) cannot be accessed: owning application could not be verified.");
        }

        if (dbContext.BiddingSubmissions == null)
        {
            return new EnvelopeAccessDecision(
                false,
                "Sealed financial bid (Envelope 2) cannot be accessed: bidding submission store unavailable.",
                ApplicationId: applicationId);
        }

        var submission = await dbContext.BiddingSubmissions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(bs => bs.BidOpeningRecord)
            .FirstOrDefaultAsync(
                bs => !bs.IsDeleted &&
                      bs.TenantId == activeTenantId &&
                      bs.PublicSupplierApplicationId == applicationId.Value,
                cancellationToken);

        if (submission == null)
        {
            return new EnvelopeAccessDecision(
                false,
                "Sealed financial bid (Envelope 2) cannot be accessed: no matching bidding submission exists for this tenant.",
                ApplicationId: applicationId);
        }

        var opening = submission.BidOpeningRecord;
        if (opening == null || opening.IsDeleted)
        {
            return new EnvelopeAccessDecision(
                false,
                "Sealed financial bid (Envelope 2) cannot be accessed: bid opening has not been recorded.",
                ApplicationId: applicationId,
                BiddingSubmissionId: submission.Id);
        }

        if (!string.Equals(opening.Envelope1Result, "Passed", StringComparison.OrdinalIgnoreCase))
        {
            return new EnvelopeAccessDecision(
                false,
                $"Sealed financial bid (Envelope 2) cannot be accessed: Envelope 1 result is '{opening.Envelope1Result}' (must be 'Passed').",
                ApplicationId: applicationId,
                BiddingSubmissionId: submission.Id,
                Envelope1Result: opening.Envelope1Result,
                Envelope2Opened: opening.Envelope2Opened);
        }

        if (!opening.Envelope2Opened)
        {
            return new EnvelopeAccessDecision(
                false,
                "Sealed financial bid (Envelope 2) cannot be accessed: Envelope 2 has not been opened.",
                ApplicationId: applicationId,
                BiddingSubmissionId: submission.Id,
                Envelope1Result: opening.Envelope1Result,
                Envelope2Opened: false);
        }

        return new EnvelopeAccessDecision(
            true,
            "Envelope 2 access authorized (Envelope1Result == Passed and Envelope2Opened == true).",
            ApplicationId: applicationId,
            BiddingSubmissionId: submission.Id,
            Envelope1Result: opening.Envelope1Result,
            Envelope2Opened: true);
    }
}
