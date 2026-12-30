using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using FluentValidation;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.EvaluateProjectBids;

public class EvaluateProjectBidsCommandHandler(
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUserService,
    IBiddingRoundContextValidator? roundContextValidator = null,
    IEnvelopeConfidentialityGuard? envelopeConfidentialityGuard = null)
    : IRequestHandler<EvaluateProjectBidsCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(EvaluateProjectBidsCommand command, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(command.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            command.ProjectId,
            command.BiddingRoundId,
            BiddingRoundStageRequirement.ActiveOnly,
            cancellationToken);

        // 1. Re-Evaluation Safeguards (scoped strictly to this BiddingRound)
        var evaluation = await unitOfWork.BiddingEvaluationRepository
            .GetByRoundIdWithDetailsAsync(command.ProjectId, round.Id, cancellationToken);

        if (evaluation != null)
        {
            var awardRecs = await unitOfWork.BiddingAwardRecommendationRepository
                .FindAllAsync(a => a.ProcurementProjectId == command.ProjectId && a.BiddingRoundId == round.Id && !a.IsDeleted, cancellationToken);
            if (awardRecs.Any())
            {
                throw new FluentValidation.ValidationException("Cannot re-evaluate bids: An award recommendation has already been established for this bidding round.");
            }

            if (evaluation.EvaluatedBids.Any(b => b.Status == "Passed_PostQual" || b.PostQualification?.Status == "Passed" || b.PostQualification?.Passed == true))
            {
                throw new FluentValidation.ValidationException("Cannot re-evaluate bids: A candidate has already successfully passed post-qualification verification.");
            }

            if (evaluation.EvaluatedBids.Any(b => b.PostQualification?.Status == "Disqualified" || b.PostQualification?.Passed == false))
            {
                throw new FluentValidation.ValidationException("Cannot re-evaluate bids: Post-qualification has already been concluded for one or more candidates.");
            }
        }

        // 2. Validate criterion presence - no silent fallback
        if (string.IsNullOrWhiteSpace(command.Request.AwardCriterion))
        {
            throw new FluentValidation.ValidationException("Bid evaluation criterion has not been established for this procurement project.");
        }

        var criterion = command.Request.AwardCriterion.Trim().ToUpperInvariant();
        if (criterion == "MARB_HRRB_SRRB")
        {
            criterion = "MARB";
        }

        // 3. Validate against round snapshot procurement mode (falling back to project mode if snapshot is null)
        var effectiveModeId = round.SnapshotProcurementModeId ?? project.ProcurementModeId;
        var mode = effectiveModeId.HasValue
            ? await unitOfWork.ProcurementModeRepository.GetByIdAsync(effectiveModeId.Value, cancellationToken)
            : null;
        var effectiveModeName = round.SnapshotProcurementModeName ?? mode?.Name;

        var isConsulting = !string.IsNullOrWhiteSpace(effectiveModeName) && (
            string.Equals(effectiveModeName, "Consulting Services", StringComparison.OrdinalIgnoreCase) ||
            effectiveModeName.Contains("Consulting", StringComparison.OrdinalIgnoreCase)
        );

        if (isConsulting && criterion == "LCRB")
        {
            throw new FluentValidation.ValidationException("Lowest Calculated Responsive Bid (LCRB) is not applicable to Consulting Services.");
        }

        var isLcrb = criterion == "LCRB";
        var isMearb = criterion == "MEARB";
        var isMarb = criterion == "MARB";
        var isHrrb = criterion == "HRRB";
        var isSrrb = criterion == "SRRB";
        var isLccrb = criterion == "LCCRB";

        if (!isLcrb && !isMearb && !isMarb && !isHrrb && !isSrrb && !isLccrb)
        {
            throw new FluentValidation.ValidationException($"Unsupported bid evaluation criterion '{command.Request.AwardCriterion.Trim()}'.");
        }

        decimal? techWeight = null;
        decimal? finWeight = null;
        var hasWeightedScoring = isMearb || ((isHrrb || isSrrb) && (command.Request.TechnicalWeight.HasValue || command.Request.FinancialWeight.HasValue));

        if (isMearb)
        {
            if (!command.Request.TechnicalWeight.HasValue || !command.Request.FinancialWeight.HasValue ||
                command.Request.TechnicalWeight.Value + command.Request.FinancialWeight.Value != 100m)
            {
                throw new FluentValidation.ValidationException("Most Economically Advantageous Responsive Bid (MEARB) requires valid Technical and Financial weights that sum to 100%.");
            }

            techWeight = command.Request.TechnicalWeight.Value;
            finWeight = command.Request.FinancialWeight.Value;
        }
        else if (hasWeightedScoring)
        {
            if (!command.Request.TechnicalWeight.HasValue || !command.Request.FinancialWeight.HasValue ||
                command.Request.TechnicalWeight.Value + command.Request.FinancialWeight.Value != 100m)
            {
                throw new FluentValidation.ValidationException($"{criterion} (QCBE) requires valid Technical and Financial weights that sum to 100%.");
            }

            techWeight = command.Request.TechnicalWeight.Value;
            finWeight = command.Request.FinancialWeight.Value;
        }

        // Safeguard: Prevent changing AwardCriterion, TechnicalWeight, or FinancialWeight after a completed evaluation
        if (evaluation != null && string.Equals(evaluation.Status, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(evaluation.AwardCriterion, criterion, StringComparison.OrdinalIgnoreCase))
            {
                throw new FluentValidation.ValidationException(
                    $"Cannot change evaluation criterion from '{evaluation.AwardCriterion}' to '{criterion}' for a completed bid evaluation.");
            }

            if (hasWeightedScoring)
            {
                if (evaluation.TechnicalWeight != techWeight || evaluation.FinancialWeight != finWeight)
                {
                    throw new FluentValidation.ValidationException(
                        $"Cannot change {criterion} weights after evaluation has been completed. Existing methodology is locked at {evaluation.TechnicalWeight}% Technical / {evaluation.FinancialWeight}% Financial.");
                }
            }
        }

        // RA 12009 IRR Sec. 61.3(b) (MEARB) & Sec. 62.2.1.2 (QCBE): Financial weight 15%–40%, Technical weight 60%–85%
        if (hasWeightedScoring && (finWeight!.Value < 15m || finWeight.Value > 40m || techWeight!.Value < 60m || techWeight.Value > 85m))
        {
            throw new FluentValidation.ValidationException(
                $"Under RA 12009 IRR, {criterion} requires Financial Weight between 15% and 40% and Technical Weight between 60% and 85% (sum = 100%).");
        }

        // 4. Validate bidders presence
        if (command.Request.Bidders == null || command.Request.Bidders.Count == 0)
        {
            throw new FluentValidation.ValidationException("At least one bidder evaluation input is required.");
        }

        // Retrieve valid submissions and opening records strictly for this BiddingRound
        var submissions = await unitOfWork.BiddingSubmissionRepository
            .GetByRoundIdWithDetailsAsync(command.ProjectId, round.Id, cancellationToken);

        // Phase A.2.1c (NEW-3): Reuse centralized Envelope 2 opening-record confidentiality policy
        // (same evaluation as IEnvelopeConfidentialityGuard.IsEnvelope2Accessible) so soft-deleted,
        // missing, cross-tenant, cross-project, or cross-round opening schedules fail closed.
        var validOpeningRecords = submissions
            .Where(s =>
            {
                if (s.IsDeleted || s.BidOpeningRecord == null)
                    return false;

                s.BidOpeningRecord.BiddingSubmission ??= s;
                return envelopeConfidentialityGuard != null
                    ? envelopeConfidentialityGuard.IsEnvelope2Accessible(s.BidOpeningRecord)
                    : BiddingRoundContextValidator.EvaluateEnvelope2OpeningRecord(s.BidOpeningRecord, s);
            })
            .Select(s => s.BidOpeningRecord!)
            .ToDictionary(o => o.Id);

        if (validOpeningRecords.Count == 0)
        {
            throw new FluentValidation.ValidationException("No passing bid opening records found for evaluation in this project.");
        }

        // Validate all input opening record IDs
        foreach (var input in command.Request.Bidders)
        {
            if (!validOpeningRecords.TryGetValue(input.BidOpeningRecordId, out _))
            {
                throw new FluentValidation.ValidationException($"Invalid opening record ID '{input.BidOpeningRecordId}' for this project.");
            }
        }

        // Perform calculation and ranking
        // RA 12009 IRR: Any financial bid exceeding the Approved Budget for the Contract (ABC) is automatically disqualified.
        var evaluatedRows = new List<(BidderEvaluationInput Input, BidOpeningRecord Record, decimal? TechScore, decimal? NormFinScore, decimal? TotalScore, int Rank, bool EffectiveResponsive, string? EffectiveNonResponsiveReason)>();

        var responsiveInputs = new List<BidderEvaluationInput>();
        var nonResponsiveInputs = new List<(BidderEvaluationInput Input, string? Reason)>();

        var effectiveAbc = round.SnapshotABC > 0m ? round.SnapshotABC : project.ABC;

        foreach (var b in command.Request.Bidders)
        {
            if (!b.IsResponsive)
            {
                nonResponsiveInputs.Add((b, b.NonResponsiveReason));
            }
            else if (effectiveAbc > 0m && b.EvaluatedBidPrice > effectiveAbc)
            {
                nonResponsiveInputs.Add((b, $"Bid price (₱{b.EvaluatedBidPrice:N2}) exceeds Approved Budget for the Contract (ABC: ₱{effectiveAbc:N2})."));
            }
            else
            {
                responsiveInputs.Add(b);
            }
        }

        var requiresTechScore = isMearb || isMarb || isHrrb || isSrrb;

        if (responsiveInputs.Count > 0)
        {
            if (requiresTechScore)
            {
                foreach (var input in responsiveInputs)
                {
                    if (!input.TechnicalScore.HasValue)
                    {
                        var record = validOpeningRecords[input.BidOpeningRecordId];
                        var supplierName = record.BiddingSubmission?.Supplier?.Name ?? "Responsive bidder";
                        throw new FluentValidation.ValidationException($"Technical score is required for all responsive bidders under {criterion} evaluation. Missing score for bidder '{supplierName}'.");
                    }

                    if (input.TechnicalScore.Value < 0m || input.TechnicalScore.Value > 100m)
                    {
                        var record = validOpeningRecords[input.BidOpeningRecordId];
                        var supplierName = record.BiddingSubmission?.Supplier?.Name ?? "Responsive bidder";
                        throw new FluentValidation.ValidationException($"Technical score for bidder '{supplierName}' must be between 0 and 100.");
                    }
                }
            }

            if (hasWeightedScoring)
            {
                // MEARB (RA 12009 Sec. 61.3(b)) & HRRB/SRRB QCBE (RA 12009 Sec. 62.2.1.2):
                // Sf = (Fl / F) * 100, S = (St * Wt) + (Sf * Wf), ranked descending by S (tie-break: lowest price)
                var lowestPrice = responsiveInputs.Min(b => b.EvaluatedBidPrice);
                if (lowestPrice <= 0) lowestPrice = 1;

                var scoredList = responsiveInputs.Select(input =>
                {
                    var record = validOpeningRecords[input.BidOpeningRecordId];
                    var tech = input.TechnicalScore!.Value;
                    var normFin = Math.Round((lowestPrice / (input.EvaluatedBidPrice > 0 ? input.EvaluatedBidPrice : 1)) * 100m, 2);
                    var total = Math.Round((tech * (techWeight!.Value / 100m)) + (normFin * (finWeight!.Value / 100m)), 2);

                    return (Input: input, Record: record, TechScore: (decimal?)tech, NormFinScore: (decimal?)normFin, TotalScore: (decimal?)total);
                })
                .OrderByDescending(x => x.TotalScore)
                .ThenBy(x => x.Input.EvaluatedBidPrice)
                .ToList();

                for (int i = 0; i < scoredList.Count; i++)
                {
                    var item = scoredList[i];
                    evaluatedRows.Add((item.Input, item.Record, item.TechScore, item.NormFinScore, item.TotalScore, i + 1, true, null));
                }
            }
            else if (isMarb || isHrrb || isSrrb)
            {
                // MARB (Goods/Infra Quality-First) & HRRB/SRRB QBE (Consulting Quality-Based):
                // Ranked descending by TechnicalScore (tie-break: lowest EvaluatedBidPrice), all <= ABC
                var scoredList = responsiveInputs.Select(input =>
                {
                    var record = validOpeningRecords[input.BidOpeningRecordId];
                    var tech = Math.Round(input.TechnicalScore!.Value, 2);
                    return (Input: input, Record: record, TechScore: (decimal?)tech);
                })
                .OrderByDescending(x => x.TechScore)
                .ThenBy(x => x.Input.EvaluatedBidPrice)
                .ToList();

                for (int i = 0; i < scoredList.Count; i++)
                {
                    var item = scoredList[i];
                    evaluatedRows.Add((item.Input, item.Record, item.TechScore, null, item.TechScore, i + 1, true, null));
                }
            }
            else
            {
                // LCRB & LCCRB: Ascending by EvaluatedBidPrice (or Total Life-Cycle Cost), all <= ABC
                var sortedList = responsiveInputs
                    .Select(input => (Input: input, Record: validOpeningRecords[input.BidOpeningRecordId]))
                    .OrderBy(x => x.Input.EvaluatedBidPrice)
                    .ToList();

                for (int i = 0; i < sortedList.Count; i++)
                {
                    var item = sortedList[i];
                    evaluatedRows.Add((item.Input, item.Record, null, null, null, i + 1, true, null));
                }
            }
        }

        // Append non-responsive / over-ABC bidders at the end
        int nextRank = evaluatedRows.Count + 1;
        foreach (var (nonResp, reason) in nonResponsiveInputs)
        {
            var record = validOpeningRecords[nonResp.BidOpeningRecordId];
            evaluatedRows.Add((nonResp, record, nonResp.TechnicalScore, null, null, nextRank++, false, reason));
        }

        var actorName = currentUserService.Name ?? currentUserService.Username ?? "BAC Evaluation Committee";
        var actorId = Guid.TryParse(currentUserService.UserId, out var parsedId) ? parsedId : (Guid?)null;

        // Find or create BiddingEvaluation aggregate root
        if (evaluation == null)
        {
            evaluation = new BiddingEvaluation
            {
                ProcurementProjectId = command.ProjectId,
                BiddingRoundId = round.Id,
                AwardCriterion = criterion,
                TechnicalWeight = techWeight,
                FinancialWeight = finWeight,
                Status = "Completed",
                EvaluatedById = actorId,
                EvaluatedByName = actorName,
                EvaluatedAt = DateTime.UtcNow,
                Remarks = command.Request.Remarks,
                CreatedBy = actorName
            };

            await unitOfWork.BiddingEvaluationRepository.AddAsync(evaluation, cancellationToken);
        }
        else
        {
            evaluation.AwardCriterion = criterion;
            evaluation.TechnicalWeight = techWeight;
            evaluation.FinancialWeight = finWeight;
            evaluation.Status = "Completed";
            evaluation.EvaluatedById = actorId ?? evaluation.EvaluatedById;
            evaluation.EvaluatedByName = actorName;
            evaluation.EvaluatedAt = DateTime.UtcNow;
            evaluation.Remarks = command.Request.Remarks;
            evaluation.UpdatedAt = DateTime.UtcNow;
            evaluation.UpdatedBy = actorName;
        }

        // Update/create child EvaluatedBids
        foreach (var row in evaluatedRows)
        {
            var supplierId = row.Record.BiddingSubmission?.SupplierId
                ?? submissions.First(s => s.BidOpeningRecord?.Id == row.Record.Id).SupplierId;
            var evaluatedBid = evaluation.EvaluatedBids
                .FirstOrDefault(b => b.SupplierId == supplierId);

            var status = !row.EffectiveResponsive
                ? "Disqualified"
                : (evaluatedBid?.Status ?? "Ranked");

            if (evaluatedBid == null)
            {
                evaluatedBid = new BiddingEvaluatedBid
                {
                    BiddingEvaluationId = evaluation.Id,
                    BidOpeningRecordId = row.Record.Id,
                    SupplierId = supplierId,
                    EvaluatedBidPrice = row.Input.EvaluatedBidPrice,
                    TechnicalScore = row.TechScore,
                    NormalizedFinancialScore = row.NormFinScore,
                    TotalScore = row.TotalScore,
                    Rank = row.Rank,
                    Status = status,
                    IsResponsive = row.EffectiveResponsive,
                    NonResponsiveReason = row.EffectiveNonResponsiveReason,
                    CreatedBy = actorName
                };

                evaluation.EvaluatedBids.Add(evaluatedBid);
            }
            else
            {
                evaluatedBid.BidOpeningRecordId = row.Record.Id;
                evaluatedBid.EvaluatedBidPrice = row.Input.EvaluatedBidPrice;
                evaluatedBid.TechnicalScore = row.TechScore;
                evaluatedBid.NormalizedFinancialScore = row.NormFinScore;
                evaluatedBid.TotalScore = row.TotalScore;
                evaluatedBid.Rank = row.Rank;
                evaluatedBid.Status = status;
                evaluatedBid.IsResponsive = row.EffectiveResponsive;
                evaluatedBid.NonResponsiveReason = row.EffectiveNonResponsiveReason;
                evaluatedBid.UpdatedAt = DateTime.UtcNow;
                evaluatedBid.UpdatedBy = actorName;
            }

            // Auto-initialize Post-Qualification record for Rank #1 if not present
            if (row.Rank == 1 && row.EffectiveResponsive && evaluatedBid.PostQualification == null)
            {
                evaluatedBid.PostQualification = new BiddingPostQualification
                {
                    BiddingEvaluatedBidId = evaluatedBid.Id,
                    Status = "PendingDocs",
                    CreatedBy = actorName
                };
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Guid>.Success(evaluation.Id, "Bid evaluation completed and rankings calculated successfully.");
    }
}
