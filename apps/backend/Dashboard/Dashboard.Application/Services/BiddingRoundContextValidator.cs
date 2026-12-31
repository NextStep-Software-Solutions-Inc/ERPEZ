using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Exceptions;

namespace ERPEZ.Application.Services;

public class BiddingRoundContextValidator(IUnitOfWork unitOfWork) : IBiddingRoundContextValidator
{
    public async Task<BiddingRound> ResolveAndValidateAsync(
        Guid projectId,
        Guid? biddingRoundId,
        BiddingRoundStageRequirement stageRequirement,
        CancellationToken cancellationToken = default)
    {
        BiddingRound round;

        if (biddingRoundId.HasValue)
        {
            if (biddingRoundId.Value == Guid.Empty)
            {
                throw new FluentValidation.ValidationException("BiddingRoundId cannot be an empty GUID.");
            }

            var found = await unitOfWork.BiddingRoundRepository
                .GetByIdAsync(biddingRoundId.Value, cancellationToken);

            if (found == null || found.IsDeleted || found.ProcurementProjectId != projectId)
            {
                throw new NotFoundException($"Bidding round '{biddingRoundId.Value}' was not found for this procurement project.");
            }

            round = found;
        }
        else
        {
            // TODO(Phase A.3.2): Remove temporary Option B single-round compatibility once frontend sends explicit biddingRoundId.
            var rounds = await unitOfWork.BiddingRoundRepository
                .GetByProjectIdAsync(projectId, cancellationToken);

            if (rounds.Count == 0)
            {
                throw new ConflictException(
                    "No bidding round exists for this procurement project. Explicit bidding round provisioning is required.");
            }

            if (rounds.Count > 1)
            {
                throw new ConflictException(
                    "Multiple bidding rounds exist for this procurement project. An explicit biddingRoundId is required.");
            }

            if (rounds[0].RoundNumber != 1)
            {
                throw new ConflictException(
                    "Explicit biddingRoundId is required when the sole round is not Round 1.");
            }

            round = rounds[0];
        }

        ValidateStageRequirement(round, stageRequirement);
        return round;
    }

    public Task<BiddingRound> ResolveForPublicPortalAsync(
        Guid projectId,
        Guid? biddingRoundId,
        CancellationToken cancellationToken = default)
    {
        return ResolveAndValidateAsync(
            projectId,
            biddingRoundId,
            BiddingRoundStageRequirement.ActiveOnly,
            cancellationToken);
    }

    public bool IsCompetitiveBiddingMode(string? procurementModeName)
    {
        if (string.IsNullOrWhiteSpace(procurementModeName))
        {
            return false;
        }

        var normalized = procurementModeName.Trim().ToLowerInvariant();
        if (normalized.Contains("small value")
            || normalized.Contains("shopping")
            || normalized.Contains("direct contracting")
            || normalized.Contains("direct acquisition")
            || normalized.Contains("negotiated")
            || normalized.Contains("emergency")
            || normalized.Contains("repeat order"))
        {
            return false;
        }

        return normalized.Contains("public bidding")
            || normalized.Contains("competitive")
            || normalized.Contains("bidding");
    }

    public bool IsPostAwardSystemRole(ProcurementActivitySystemRole? systemRole)
    {
        return systemRole is ProcurementActivitySystemRole.NoticeOfAward
            or ProcurementActivitySystemRole.ContractSigning
            or ProcurementActivitySystemRole.NoticeToProceed;
    }

    /// <summary>
    /// Centralized public portal publication check shared across listing, detail, bid notice download,
    /// validation, application submission, and public file upload (Phase A.2.1c NEW-2).
    /// - Competitive projects (or projects with rounds) require an Active BiddingRound.
    /// - Active Round 2+ requires its own round-scoped BiddingDocument with Status == "Posted"
    ///   (never relying on stale parent ProcurementProject.Status from Round 1).
    /// - Round 1 and non-competitive projects preserve compatibility with roundBiddingDoc ?? fallback statuses.
    /// </summary>
    public static bool IsPubliclyVisibleForPortal(
        ProcurementProject project,
        BiddingRound? activeRound,
        bool isCompetitiveMode,
        IEnumerable<string> allowedFallbackStatuses)
    {
        var hasRounds = project.BiddingRounds.Any(r => !r.IsDeleted);
        if ((isCompetitiveMode || hasRounds) && activeRound == null)
            return false;

        var roundBiddingDoc = activeRound != null
            ? project.BiddingDocuments.FirstOrDefault(d => !d.IsDeleted && d.BiddingRoundId == activeRound.Id)
            : project.BiddingDocuments.FirstOrDefault(d => !d.IsDeleted && d.BiddingRoundId == null);

        if (activeRound != null && activeRound.RoundNumber > 1)
        {
            return roundBiddingDoc is not null &&
                   string.Equals(roundBiddingDoc.Status, "Posted", StringComparison.OrdinalIgnoreCase);
        }

        return roundBiddingDoc is not null
            ? string.Equals(roundBiddingDoc.Status, "Posted", StringComparison.OrdinalIgnoreCase)
            : allowedFallbackStatuses.Contains(project.Status, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Centralized Envelope 2 opening-record confidentiality evaluation shared by
    /// EnvelopeConfidentialityGuard and EvaluateProjectBidsCommandHandler (Phase A.2.1c NEW-3).
    /// Fails closed whenever the opening record, linked schedule, or submission is missing,
    /// soft-deleted, cross-tenant, cross-project, or cross-round.
    /// </summary>
    public static bool EvaluateEnvelope2OpeningRecord(BidOpeningRecord? openingRecord, BiddingSubmission? expectedSubmission = null)
    {
        if (openingRecord == null || openingRecord.IsDeleted)
            return false;

        if (!string.Equals(openingRecord.Envelope1Result, "Passed", StringComparison.OrdinalIgnoreCase) ||
            !openingRecord.Envelope2Opened)
            return false;

        if (openingRecord.BiddingActivitySchedule == null || openingRecord.BiddingActivitySchedule.IsDeleted)
            return false;

        if (!openingRecord.BiddingActivitySchedule.BiddingRoundId.HasValue)
            return false;

        var submission = expectedSubmission ?? openingRecord.BiddingSubmission;
        if (submission == null ||
            submission.IsDeleted ||
            openingRecord.TenantId != submission.TenantId ||
            openingRecord.BiddingActivitySchedule.TenantId != submission.TenantId ||
            openingRecord.BiddingActivitySchedule.ProcurementProjectId != submission.ProcurementProjectId ||
            openingRecord.BiddingActivitySchedule.BiddingRoundId.Value != submission.BiddingRoundId)
        {
            return false;
        }

        return true;
    }

    private static void ValidateStageRequirement(BiddingRound round, BiddingRoundStageRequirement requirement)
    {
        switch (requirement)
        {
            case BiddingRoundStageRequirement.ReadOnly:
                return;

            case BiddingRoundStageRequirement.DraftOnly:
                if (round.Status != BiddingRoundStatus.Draft)
                {
                    throw new ConflictException(
                        $"Operation is permitted only while Bidding Round {round.RoundNumber} is in Draft status (current status: {round.Status}).");
                }
                return;

            case BiddingRoundStageRequirement.DraftOrActive:
                if (round.Status is not (BiddingRoundStatus.Draft or BiddingRoundStatus.Active))
                {
                    throw new ConflictException(
                        $"Cannot modify Bidding Round {round.RoundNumber} because it is closed (status: {round.Status}).");
                }
                return;

            case BiddingRoundStageRequirement.ActiveOnly:
                if (round.Status != BiddingRoundStatus.Active)
                {
                    throw new ConflictException(
                        $"Operation requires Bidding Round {round.RoundNumber} to be Active (current status: {round.Status}).");
                }
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(requirement), requirement, "Unsupported BiddingRoundStageRequirement.");
        }
    }
}
