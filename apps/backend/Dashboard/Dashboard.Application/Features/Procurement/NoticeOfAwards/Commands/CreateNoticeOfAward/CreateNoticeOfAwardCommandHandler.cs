using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.NoticeOfAwards.Commands.CreateNoticeOfAward;

public class CreateNoticeOfAwardCommandHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<CreateNoticeOfAwardCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(CreateNoticeOfAwardCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;

        var bacRes = await unitOfWork.BACResolutionRepository.FindAsync(r => r.Id == request.BacResolutionId && !r.IsDeleted, cancellationToken);
        if (bacRes == null)
        {
            return ApiResponse<Guid>.Fail("Selected BAC Resolution not found.");
        }

        var existingNoa = await unitOfWork.NoticeOfAwardRepository.FindAsync(
            n => n.BACResolutionId == request.BacResolutionId && !n.IsDeleted,
            cancellationToken
        );
        if (existingNoa != null)
        {
            return ApiResponse<Guid>.Fail($"A Notice of Award ({existingNoa.NOANumber}) is already active for this BAC Resolution.");
        }

        var project = await unitOfWork.ProcurementProjectRepository.FindAsync(p => p.Id == bacRes.ProcurementProjectId && !p.IsDeleted, cancellationToken);
        if (project == null)
        {
            return ApiResponse<Guid>.Fail("Procurement Project linked to the BAC Resolution was not found.");
        }

        bool isPublicBidding = true;
        if (project.ProcurementModeId.HasValue)
        {
            var mode = await unitOfWork.ProcurementModeRepository.FindAsync(m => m.Id == project.ProcurementModeId.Value, cancellationToken);
            if (mode != null)
            {
                var name = mode.Name.ToLowerInvariant();
                isPublicBidding = name.Contains("public bidding") || name.Contains("competitive") || (name.Contains("bidding") && !name.Contains("small value"));
                if (!isPublicBidding)
                {
                    return ApiResponse<Guid>.Fail($"Notice of Award can only be created for Public Bidding / Competitive Bidding projects. Mode '{mode.Name}' is not eligible.");
                }
            }
        }

        Guid supplierId = Guid.Empty;
        decimal awardedAmount = 0m;
        string awardCriterion = "LCRB";
        Guid? resolvedBiddingRoundId = bacRes.BiddingRoundId;

        if (isPublicBidding)
        {
            // Authoritative Public Bidding Handshake (Phase A.2.1b H-4):
            // 1. Prefer direct FK BiddingAwardRecommendationId on BACResolution (verifying project + round alignment).
            // 2. If resolution has explicit BiddingRoundId, match ONLY that round's award recommendation (no AOB fallback).
            // 3. If both are null, permit project-level fallback ONLY under temporary Option B (exactly one Round 1 exists).
            BiddingAwardRecommendation? awardRec = null;
            if (bacRes.BiddingAwardRecommendationId.HasValue)
            {
                awardRec = await unitOfWork.BiddingAwardRecommendationRepository
                    .FindAsync(a => a.Id == bacRes.BiddingAwardRecommendationId.Value && !a.IsDeleted, cancellationToken);

                if (awardRec == null ||
                    awardRec.ProcurementProjectId != project.Id ||
                    (bacRes.BiddingRoundId.HasValue && awardRec.BiddingRoundId != bacRes.BiddingRoundId.Value))
                {
                    return ApiResponse<Guid>.Fail(
                        "Cannot create Notice of Award: the referenced Bidding Award Recommendation does not match this BAC Resolution's project and bidding round.");
                }
            }
            else if (bacRes.BiddingRoundId.HasValue)
            {
                awardRec = await unitOfWork.BiddingAwardRecommendationRepository
                    .FindAsync(a => a.ProcurementProjectId == project.Id && a.BiddingRoundId == bacRes.BiddingRoundId.Value && !a.IsDeleted, cancellationToken);

                if (awardRec == null)
                {
                    return ApiResponse<Guid>.Fail(
                        "Cannot create Notice of Award: no authoritative Bidding Award Recommendation exists for the bidding round associated with this BAC Resolution.");
                }
            }
            else
            {
                var projectRounds = unitOfWork.BiddingRoundRepository != null
                    ? await unitOfWork.BiddingRoundRepository.GetByProjectIdAsync(project.Id, cancellationToken)
                    : [];

                if (projectRounds.Count > 1 || (projectRounds.Count == 1 && projectRounds[0].RoundNumber != 1))
                {
                    return ApiResponse<Guid>.Fail(
                        "Cannot create Notice of Award: multiple bidding rounds exist for this project and the selected BAC Resolution is not explicitly linked to a bidding round or award recommendation.");
                }

                awardRec = await unitOfWork.BiddingAwardRecommendationRepository
                    .FindAsync(a => a.ProcurementProjectId == project.Id && !a.IsDeleted, cancellationToken);
            }

            if (awardRec != null)
            {
                supplierId = awardRec.WinningSupplierId;
                awardedAmount = awardRec.AwardedAmount;
                awardCriterion = awardRec.AwardCriterion;
                resolvedBiddingRoundId = awardRec.BiddingRoundId != Guid.Empty ? awardRec.BiddingRoundId : resolvedBiddingRoundId;
            }
            else
            {
                // Fallback check for AOB mapping (for alternative/hybrid projects)
                var aobMapping = await unitOfWork.AOBProcurementProjectMappingRepository.FindAsync(m => m.ProcurementProjectId == project.Id, cancellationToken);
                var aob = aobMapping != null ? await unitOfWork.AOBRepository.FindAsync(a => a.Id == aobMapping.AOBId, cancellationToken) : null;
                var aobAwardedItem = aob != null ? await unitOfWork.AOBAwardedItemRepository.FindAsync(ai => ai.AOBId == aob.Id, cancellationToken) : null;

                if (aobAwardedItem != null && aobAwardedItem.WinningSupplierId != Guid.Empty && aobAwardedItem.TotalAwardedAmount > 0)
                {
                    supplierId = aobAwardedItem.WinningSupplierId;
                    awardedAmount = aobAwardedItem.TotalAwardedAmount;
                    awardCriterion = aob?.AwardCriterion.ToString() ?? "LCRB";
                }
                else
                {
                    return ApiResponse<Guid>.Fail("Cannot create Notice of Award for Public Bidding: No authoritative Bidding Award Recommendation or approved Abstract of Bids found for this project.");
                }
            }
        }
        else
        {
            // Alternative Procurement Modes (SVP / Shopping / Direct Contracting)
            var aobMapping = await unitOfWork.AOBProcurementProjectMappingRepository.FindAsync(m => m.ProcurementProjectId == project.Id, cancellationToken);
            var aob = aobMapping != null ? await unitOfWork.AOBRepository.FindAsync(a => a.Id == aobMapping.AOBId, cancellationToken) : null;
            var aobAwardedItem = aob != null ? await unitOfWork.AOBAwardedItemRepository.FindAsync(ai => ai.AOBId == aob.Id, cancellationToken) : null;

            if (aobAwardedItem == null || aobAwardedItem.WinningSupplierId == Guid.Empty)
            {
                return ApiResponse<Guid>.Fail("Cannot create Notice of Award: No winning supplier found in Abstract of Bids.");
            }

            supplierId = aobAwardedItem.WinningSupplierId;
            awardedAmount = aobAwardedItem.TotalAwardedAmount;
            awardCriterion = aob?.AwardCriterion.ToString() ?? "LCRB";
        }

        if (supplierId == Guid.Empty || awardedAmount <= 0)
        {
            return ApiResponse<Guid>.Fail("Cannot create Notice of Award: Winning supplier and awarded amount must be valid.");
        }

        var currentYear = DateTime.UtcNow.Year;
        var yearNoas = await unitOfWork.NoticeOfAwardRepository.ToListAsync(
            unitOfWork.NoticeOfAwardRepository.Query(n => n.CreatedAt.Year == currentYear),
            cancellationToken
        );
        var sequence = yearNoas.Count + 1;
        var noaNumber = $"NOA-{currentYear}-{sequence:D3}";

        var noa = new NoticeOfAward
        {
            Id = Guid.NewGuid(),
            NOANumber = noaNumber,
            BACResolutionId = bacRes.Id,
            ProcurementProjectId = project.Id,
            BiddingRoundId = resolvedBiddingRoundId,
            SupplierId = supplierId,
            NOADate = request.Date != default ? request.Date : DateOnly.FromDateTime(DateTime.UtcNow),
            BidDate = request.DateBid != default ? request.DateBid : DateOnly.FromDateTime(DateTime.UtcNow),
            Description = request.Description,
            ProcurementType = request.Type,
            AwardedAmount = awardedAmount,
            AwardCriterion = awardCriterion,
            Status = NoticeOfAwardStatus.Draft,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = command.ActorName,
            UpdatedAt = DateTime.UtcNow,
            UpdatedBy = command.ActorName
        };

        var activity = new NoticeOfAwardActivity
        {
            Id = Guid.NewGuid(),
            NoticeOfAwardId = noa.Id,
            Action = "Created Draft",
            ActorId = command.ActorId,
            ActorName = command.ActorName,
            Timestamp = DateTime.UtcNow,
            Notes = $"Draft Notice of Award {noaNumber} created.",
            CreatedAt = DateTime.UtcNow,
            CreatedBy = command.ActorName
        };

        await unitOfWork.NoticeOfAwardRepository.AddAsync(noa, cancellationToken);
        await unitOfWork.NoticeOfAwardActivityRepository.AddAsync(activity, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Guid>.Success(noa.Id, "Notice of Award draft created successfully.");
    }
}
