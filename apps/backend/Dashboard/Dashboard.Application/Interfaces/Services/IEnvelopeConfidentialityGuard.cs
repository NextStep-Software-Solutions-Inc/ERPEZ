using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;

namespace ERPEZ.Application.Interfaces.Services;

public sealed record EnvelopeAccessDecision(
    bool Allowed,
    string Reason,
    Guid? ApplicationId = null,
    Guid? BiddingSubmissionId = null,
    string? Envelope1Result = null,
    bool Envelope2Opened = false);

/// <summary>
/// Centralized RA 12009 Envelope 2 (Sealed Financial Bid) confidentiality guard (WP-0.4).
/// Enforces the mandatory two-condition statutory rule:
///   Envelope1Result == "Passed" AND Envelope2Opened == true.
/// </summary>
public interface IEnvelopeConfidentialityGuard
{
    /// <summary>
    /// Evaluates whether a BidOpeningRecord unlocks Envelope 2 financial bid data and documents.
    /// </summary>
    bool IsEnvelope2Accessible(BidOpeningRecord? openingRecord);

    /// <summary>
    /// Evaluates whether a StoredFileMetadata record is an Envelope 2 sealed financial bid
    /// (by registry classification OR by ApplicationUploadedDocument/Checklist verification)
    /// and verifies Envelope1Result == "Passed" AND Envelope2Opened == true AND consistent
    /// server-derived tenant, project, application, submission, schedule, and bidding-round links.
    /// Fails closed whenever ownership, submission, schedule, round, or opening state cannot be established.
    /// </summary>
    Task<EnvelopeAccessDecision> EvaluateFileAccessAsync(
        StoredFileMetadata metadata,
        Guid activeTenantId,
        CancellationToken cancellationToken = default) =>
        EvaluateFileAccessAsync(metadata, activeTenantId, expectedBiddingRoundId: null, cancellationToken);

    Task<EnvelopeAccessDecision> EvaluateFileAccessAsync(
        StoredFileMetadata metadata,
        Guid activeTenantId,
        Guid? expectedBiddingRoundId,
        CancellationToken cancellationToken = default);
}
