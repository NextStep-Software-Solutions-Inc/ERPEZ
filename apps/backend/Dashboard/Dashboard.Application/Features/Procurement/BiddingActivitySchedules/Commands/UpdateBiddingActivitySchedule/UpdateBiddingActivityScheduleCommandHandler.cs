using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.UpdateBiddingActivitySchedule;

public class UpdateBiddingActivityScheduleCommandHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<UpdateBiddingActivityScheduleCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(UpdateBiddingActivityScheduleCommand request, CancellationToken cancellationToken)
    {
        var activityType = await unitOfWork.ProcurementActivityTypeRepository.GetByIdAsync(request.ScheduleRequest.ProcurementActivityTypeId, cancellationToken);
        if (activityType == null)
        {
            return ApiResponse<Unit>.Fail("Procurement activity type not found.");
        }

        var currentSchedule = await unitOfWork.BiddingActivityScheduleRepository.Query()
            .FirstOrDefaultAsync(s => s.Id == request.ScheduleId && s.ProcurementProjectId == request.ProjectId && !s.IsDeleted, cancellationToken);
        if (currentSchedule == null)
        {
            return ApiResponse<Unit>.Fail("Bidding activity schedule not found for this project.");
        }

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        if (currentSchedule.BiddingRoundId.HasValue &&
            !validator.IsPostAwardSystemRole(activityType.SystemRole) &&
            unitOfWork.BiddingRoundRepository != null)
        {
            await validator.ResolveAndValidateAsync(
                request.ProjectId,
                currentSchedule.BiddingRoundId.Value,
                BiddingRoundStageRequirement.DraftOrActive,
                cancellationToken);
        }

        // Scope cascade updates strictly to schedules in the SAME BiddingRoundId so date shifts never cross rounds.
        var projectSchedules = await unitOfWork.BiddingActivityScheduleRepository.Query()
            .Where(s => s.ProcurementProjectId == request.ProjectId &&
                        s.BiddingRoundId == currentSchedule.BiddingRoundId &&
                        !s.IsDeleted)
            .ToListAsync(cancellationToken);

        currentSchedule = projectSchedules.First(s => s.Id == request.ScheduleId);

        // Phase A.1.1: Protect schedules referenced by a BidOpeningRecord from modification or cascade shifting.
        var preSortedSchedules = projectSchedules.OrderBy(s => s.StartDate).ToList();
        var preCurrentIndex = preSortedSchedules.IndexOf(currentSchedule);
        var affectedIds = preSortedSchedules.Skip(Math.Max(0, preCurrentIndex)).Select(s => s.Id);
        if (await unitOfWork.BiddingActivityScheduleRepository.IsReferencedByBidOpeningAsync(affectedIds, cancellationToken))
        {
            return ApiResponse<Unit>.Fail(
                "Cannot modify this bidding activity schedule because it or a downstream schedule is already referenced by a Bid Opening record.");
        }

        // Update current schedule
        currentSchedule.ProcurementActivityTypeId = request.ScheduleRequest.ProcurementActivityTypeId;
        if (request.ScheduleRequest.StartDate.HasValue)
        {
            currentSchedule.StartDate = request.ScheduleRequest.StartDate.Value;
        }
        if (request.ScheduleRequest.EndDate.HasValue)
        {
            currentSchedule.EndDate = request.ScheduleRequest.EndDate.Value;
        }
        currentSchedule.Venue = request.ScheduleRequest.Venue;
        currentSchedule.Status = request.ScheduleRequest.Status;
        currentSchedule.Remarks = request.ScheduleRequest.Remarks;

        // Cascade update subsequent schedules
        // Sort all schedules by their starting date to process chronologically
        var sortedSchedules = projectSchedules.OrderBy(s => s.StartDate).ToList();
        var currentIndex = sortedSchedules.IndexOf(currentSchedule);

        for (int i = currentIndex + 1; i < sortedSchedules.Count; i++)
        {
            var prevSchedule = sortedSchedules[i - 1];
            var nextSchedule = sortedSchedules[i];

            // Gap of days in the original schedule
            int gap = (nextSchedule.EndDate - nextSchedule.StartDate).Days;

            // The next activity starts immediately after the previous one finishes.
            DateTime newStart = prevSchedule.EndDate;

            // And then add gap while skipping weekends to determine the new EndDate
            DateTime newEnd = AddGapWithWeekends(newStart, gap);

            nextSchedule.StartDate = newStart;
            nextSchedule.EndDate = newEnd;

            unitOfWork.BiddingActivityScheduleRepository.Update(nextSchedule);
        }

        unitOfWork.BiddingActivityScheduleRepository.Update(currentSchedule);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, "Bidding activity schedule updated successfully and subsequent schedules adjusted.");
    }

    private static DateTime AddGapWithWeekends(DateTime start, int gap)
    {
        DateTime end = start.Date;
        int added = 0;
        while (added < gap)
        {
            end = end.AddDays(1);
            if (end.DayOfWeek != DayOfWeek.Saturday && end.DayOfWeek != DayOfWeek.Sunday)
            {
                added++;
            }
        }
        return end;
    }
}
