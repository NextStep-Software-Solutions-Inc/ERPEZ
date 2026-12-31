using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Dtos;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetBiddingScheduleByResolutionId;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Services;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.RegenerateBiddingSchedule;

public record RegenerateBiddingScheduleCommand(
    Guid BacResolutionId,
    string IbPostingDate,
    string ProcurementCategory,
    string CreatedBy,
    Guid? BiddingRoundId = null
) : IRequest<ApiResponse<BiddingScheduleResponse>>;

public class RegenerateBiddingScheduleCommandHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<RegenerateBiddingScheduleCommand, ApiResponse<BiddingScheduleResponse>>
{
    public async Task<ApiResponse<BiddingScheduleResponse>> Handle(
        RegenerateBiddingScheduleCommand request,
        CancellationToken cancellationToken)
    {
        var bacResolution = await unitOfWork.BACResolutionRepository.GetByIdAsync(request.BacResolutionId, cancellationToken);
        if (bacResolution == null)
        {
            bacResolution = await unitOfWork.BACResolutionRepository
                .FindAsync(r => r.ProcurementProjectId == request.BacResolutionId, cancellationToken);
        }

        if (bacResolution == null)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"BAC Resolution '{request.BacResolutionId}' not found.");
        }

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        BiddingRound? targetRound = null;
        if (unitOfWork.BiddingRoundRepository != null)
        {
            var existingRounds = await unitOfWork.BiddingRoundRepository
                .GetByProjectIdAsync(bacResolution.ProcurementProjectId, cancellationToken);
            if (request.BiddingRoundId.HasValue || existingRounds.Count > 0)
            {
                targetRound = await validator.ResolveAndValidateAsync(
                    bacResolution.ProcurementProjectId,
                    request.BiddingRoundId,
                    BiddingRoundStageRequirement.DraftOnly,
                    cancellationToken);
            }
        }

        // Phase A.2.1b (C-3): Include the target round's milestones AND this resolution's draft post-award
        // milestones (BiddingRoundId == null) so regeneration never leaks duplicate post-award rows,
        // while strictly preserving any other round's schedules.
        var existingSchedules = targetRound != null
            ? await unitOfWork.BiddingActivityScheduleRepository
                .FindAllAsync(s => s.ProcurementProjectId == bacResolution.ProcurementProjectId &&
                                   !s.IsDeleted &&
                                   (s.BiddingRoundId == targetRound.Id ||
                                    (s.BACResolutionId == bacResolution.Id && s.BiddingRoundId == null)), cancellationToken)
            : await unitOfWork.BiddingActivityScheduleRepository
                .FindAllAsync(s => (s.BACResolutionId == bacResolution.Id || s.ProcurementProjectId == bacResolution.ProcurementProjectId) && !s.IsDeleted, cancellationToken);

        if (existingSchedules.Count == 0)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"No schedule found for resolution '{request.BacResolutionId}'.");
        }

        if (existingSchedules.Any(s =>
                s.IsLocked ||
                (s.ScheduleStatus ?? "draft").Equals("confirmed", StringComparison.OrdinalIgnoreCase) ||
                (s.ScheduleStatus ?? "draft").Equals("locked", StringComparison.OrdinalIgnoreCase)))
        {
            return ApiResponse<BiddingScheduleResponse>.Fail("Only draft schedules can be regenerated. Confirmed or locked schedules are immutable.");
        }

        // Phase A.1.1: Never delete/regenerate schedules already referenced by a BidOpeningRecord.
        if (await unitOfWork.BiddingActivityScheduleRepository.IsReferencedByBidOpeningAsync(
                existingSchedules.Select(s => s.Id), cancellationToken))
        {
            return ApiResponse<BiddingScheduleResponse>.Fail(
                "Cannot regenerate bidding schedule because one or more milestones are already referenced by a Bid Opening record.");
        }

        Guid? biddingRoundId = targetRound?.Id ?? existingSchedules.FirstOrDefault(s => s.BiddingRoundId.HasValue)?.BiddingRoundId;

        if (!DateOnly.TryParse(request.IbPostingDate, out var ibDate))
        {
            return ApiResponse<BiddingScheduleResponse>.Fail("Invalid IB Posting Date format.");
        }

        var category = request.ProcurementCategory.ToLowerInvariant();

        var holidays = await unitOfWork.PublicHolidayRepository.ToListAsync(
            unitOfWork.PublicHolidayRepository.Query(), cancellationToken);

        var activityTypes = await unitOfWork.ProcurementActivityTypeRepository.ToListAsync(
            unitOfWork.ProcurementActivityTypeRepository.Query().Where(a => a.IsActive && !a.IsArchived), cancellationToken);

        var orderedActivityTypes = activityTypes.OrderBy(a => a.DisplayOrder).ToList();
        if (orderedActivityTypes.Count == 0)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail("No procurement activity types found for schedule regeneration.");
        }

        var computed = BiddingMilestoneComputationService.ComputeMilestones(ibDate, orderedActivityTypes, holidays);

        var newMilestones = new List<BiddingActivitySchedule>();

        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (!biddingRoundId.HasValue && unitOfWork.BiddingRoundRepository != null && unitOfWork.ProcurementProjectRepository != null)
            {
                var project = await unitOfWork.ProcurementProjectRepository.GetByIdAsync(bacResolution.ProcurementProjectId, cancellationToken);
                if (project != null)
                {
                    targetRound = await unitOfWork.BiddingRoundRepository.EnsureRound1Async(project, cancellationToken);
                    biddingRoundId = targetRound.Id;
                }
            }

            // Remove ONLY the target round's existing milestones (never wipe other rounds)
            unitOfWork.BiddingActivityScheduleRepository.RemoveRange(existingSchedules);

            foreach (var (actType, computedDate) in computed)
            {
                var dateTime = DateTime.SpecifyKind(computedDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
                var isPostAward = validator.IsPostAwardSystemRole(actType.SystemRole);

                var entity = new BiddingActivitySchedule
                {
                    ProcurementProjectId = bacResolution.ProcurementProjectId,
                    BiddingRoundId = isPostAward ? null : biddingRoundId,
                    BiddingRound = isPostAward ? null : targetRound,
                    ProcurementActivityTypeId = actType.Id,
                    BACResolutionId = bacResolution.Id,
                    StartDate = dateTime,
                    EndDate = dateTime,
                    Venue = "BAC Office",
                    Status = "Pending",
                    Remarks = actType.Name,
                    IbPostingDate = ibDate,
                    ProcurementCategory = category,
                    ScheduleStatus = "draft",
                    MilestoneOrder = actType.DisplayOrder,
                    MilestoneKey = actType.MilestoneKey ?? actType.Name,
                    CreatedBy = request.CreatedBy,
                    CreatedAt = DateTime.UtcNow
                };

                await unitOfWork.BiddingActivityScheduleRepository.AddAsync(entity, cancellationToken);
                newMilestones.Add(entity);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        var response = GetBiddingScheduleByResolutionIdQueryHandler.MapToResponse(bacResolution, newMilestones, newMilestones[0]);
        return ApiResponse<BiddingScheduleResponse>.Success(response, "Bidding schedule regenerated successfully.");
    }
}
