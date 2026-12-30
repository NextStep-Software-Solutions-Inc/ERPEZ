using System;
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

namespace ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.CreateBiddingAwardRecommendation;

public class CreateBiddingAwardRecommendationCommandHandler(
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUserService,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<CreateBiddingAwardRecommendationCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(CreateBiddingAwardRecommendationCommand command, CancellationToken cancellationToken)
    {
        // 1. Validate project and active bidding round
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(command.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            command.ProjectId,
            command.BiddingRoundId,
            BiddingRoundStageRequirement.ActiveOnly,
            cancellationToken);

        // 2. Validate evaluation exists for this round and is completed
        var evaluation = await unitOfWork.BiddingEvaluationRepository
            .GetByRoundIdWithDetailsAsync(command.ProjectId, round.Id, cancellationToken)
            ?? throw new NotFoundException("No bid evaluation found for this bidding round.");

        if (!string.Equals(evaluation.Status, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            throw new FluentValidation.ValidationException("Bid evaluation must be completed before creating an award recommendation.");
        }

        // 3. Find target evaluated bid owning the post-qualification record
        var evaluatedBid = evaluation.EvaluatedBids
            .FirstOrDefault(b => b.PostQualification != null && b.PostQualification.Id == command.Request.BiddingPostQualificationId && !b.IsDeleted)
            ?? throw new NotFoundException("Referenced post-qualification record was not found in this project's evaluation.");

        var postQual = evaluatedBid.PostQualification!;

        // 4. Invariant: Post-qualification must be Passed
        if (postQual.Passed != true || !string.Equals(postQual.Status, "Passed", StringComparison.OrdinalIgnoreCase))
        {
            throw new FluentValidation.ValidationException("Cannot recommend for award: The bidder has not successfully passed post-qualification verification.");
        }

        // 5. Invariant: Evaluated bid must be responsive
        if (!evaluatedBid.IsResponsive || !string.Equals(evaluatedBid.Status, "Passed_PostQual", StringComparison.OrdinalIgnoreCase))
        {
            throw new FluentValidation.ValidationException("Cannot recommend for award: The evaluated bidder is marked as non-responsive or disqualified.");
        }

        var actorName = currentUserService.Name ?? currentUserService.Username ?? "BAC Chairperson";
        var actorId = Guid.TryParse(currentUserService.UserId, out var parsedId) ? parsedId : (Guid?)null;

        // 6. Check existing award recommendations scoped strictly to this BiddingRound
        var existingAwardRecs = await unitOfWork.BiddingAwardRecommendationRepository
            .FindAllAsync(a => a.ProcurementProjectId == command.ProjectId && a.BiddingRoundId == round.Id && !a.IsDeleted, cancellationToken);

        var awardRec = existingAwardRecs.FirstOrDefault();
        if (awardRec == null)
        {
            awardRec = new BiddingAwardRecommendation
            {
                ProcurementProjectId = command.ProjectId,
                BiddingRoundId = round.Id,
                WinningSupplierId = evaluatedBid.SupplierId,
                BiddingPostQualificationId = postQual.Id,
                AwardedAmount = evaluatedBid.EvaluatedBidPrice,
                AwardCriterion = evaluation.AwardCriterion,
                RecommendedAt = DateTime.UtcNow,
                RecommendedById = actorId,
                RecommendedByName = actorName,
                Remarks = command.Request.Remarks,
                CreatedBy = actorName
            };

            await unitOfWork.BiddingAwardRecommendationRepository.AddAsync(awardRec, cancellationToken);
        }
        else
        {
            awardRec.WinningSupplierId = evaluatedBid.SupplierId;
            awardRec.BiddingPostQualificationId = postQual.Id;
            awardRec.AwardedAmount = evaluatedBid.EvaluatedBidPrice;
            awardRec.AwardCriterion = evaluation.AwardCriterion;
            awardRec.RecommendedAt = DateTime.UtcNow;
            awardRec.RecommendedById = actorId ?? awardRec.RecommendedById;
            awardRec.RecommendedByName = actorName;
            awardRec.Remarks = command.Request.Remarks;
            awardRec.UpdatedAt = DateTime.UtcNow;
            awardRec.UpdatedBy = actorName;
        }

        // Phase A.2.1 (Correction D): Explicit BAC Resolution award association ONLY.
        // Never assume every "award-recommendation" resolution on the project belongs to this round,
        // and never silently claim a NULL-round resolution by ProcurementProjectId.
        BACResolution? awardBacRes = null;
        if (command.Request.BACResolutionId.HasValue && command.Request.BACResolutionId.Value != Guid.Empty)
        {
            var explicitRes = await unitOfWork.BACResolutionRepository
                .GetByIdAsync(command.Request.BACResolutionId.Value, cancellationToken)
                ?? throw new NotFoundException("Specified BAC Resolution was not found.");

            if (explicitRes.IsDeleted ||
                explicitRes.ProcurementProjectId != command.ProjectId ||
                !string.Equals(explicitRes.ResolutionType, "award-recommendation", StringComparison.OrdinalIgnoreCase) ||
                explicitRes.BiddingRoundId != round.Id)
            {
                throw new FluentValidation.ValidationException(
                    "The specified BAC Resolution must be an 'award-recommendation' resolution explicitly associated with this project and bidding round.");
            }

            awardBacRes = explicitRes;
        }
        else
        {
            var roundResolutions = await unitOfWork.BACResolutionRepository.FindAllAsync(
                r => r.ProcurementProjectId == command.ProjectId &&
                     r.BiddingRoundId == round.Id &&
                     !r.IsDeleted,
                cancellationToken);

            var matchingAwardResolutions = roundResolutions
                .Where(r => string.Equals(r.ResolutionType, "award-recommendation", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matchingAwardResolutions.Count == 1)
            {
                awardBacRes = matchingAwardResolutions[0];
            }
        }

        if (awardBacRes != null)
        {
            awardBacRes.BiddingAwardRecommendationId = awardRec.Id;
            awardBacRes.UpdatedAt = DateTime.UtcNow;
            awardBacRes.UpdatedBy = actorName;
            unitOfWork.BACResolutionRepository.Update(awardBacRes);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Guid>.Success(awardRec.Id, "Bidding award recommendation created successfully.");
    }
}
