using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Dtos;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetBiddingScheduleByResolutionId;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.SetMilestoneCompletion;

public record SetMilestoneCompletionCommand(
    Guid ScheduleId,
    Guid MilestoneId,
    bool Completed,
    string UpdatedBy
) : IRequest<ApiResponse<BiddingScheduleResponse>>;

public class SetMilestoneCompletionCommandHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<SetMilestoneCompletionCommand, ApiResponse<BiddingScheduleResponse>>
{
    public async Task<ApiResponse<BiddingScheduleResponse>> Handle(
        SetMilestoneCompletionCommand request,
        CancellationToken cancellationToken)
    {
        var targetMilestone = await unitOfWork.BiddingActivityScheduleRepository.GetByIdAsync(request.MilestoneId, cancellationToken);
        if (targetMilestone == null)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Milestone '{request.MilestoneId}' not found.");
        }

        // Resource scoping: the milestone must belong to the schedule (BAC Resolution) named in the route.
        if (targetMilestone.BACResolutionId != request.ScheduleId)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Milestone '{request.MilestoneId}' does not belong to schedule '{request.ScheduleId}'.");
        }

        if (!(targetMilestone.ScheduleStatus ?? "draft").Equals("confirmed", StringComparison.OrdinalIgnoreCase) &&
            !(targetMilestone.ScheduleStatus ?? "draft").Equals("locked", StringComparison.OrdinalIgnoreCase))
        {
            return ApiResponse<BiddingScheduleResponse>.Fail("Milestones can only be marked complete on a confirmed or locked schedule.");
        }

        // Phase A.2.1 (Correction A): Bidding-round execution milestones require an Active BiddingRound;
        // post-award project milestones (NoticeOfAward, ContractSigning, NoticeToProceed) and non-competitive
        // schedules (BiddingRoundId == null) are governed by project execution rules, NOT Active round status.
        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        if (targetMilestone.BiddingRoundId.HasValue && unitOfWork.BiddingRoundRepository != null)
        {
            var activityType = await unitOfWork.ProcurementActivityTypeRepository
                .GetByIdAsync(targetMilestone.ProcurementActivityTypeId, cancellationToken);

            if (!validator.IsPostAwardSystemRole(activityType?.SystemRole))
            {
                await validator.ResolveAndValidateAsync(
                    targetMilestone.ProcurementProjectId,
                    targetMilestone.BiddingRoundId.Value,
                    BiddingRoundStageRequirement.ActiveOnly,
                    cancellationToken);
            }
        }

        targetMilestone.CompletedAt = request.Completed ? DateTime.UtcNow : null;
        targetMilestone.CompletedBy = request.Completed ? request.UpdatedBy : null;
        targetMilestone.Status = request.Completed ? "Completed" : "Pending";

        unitOfWork.BiddingActivityScheduleRepository.Update(targetMilestone);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var bacResolutionId = targetMilestone.BACResolutionId!.Value;
        var bacResolution = await unitOfWork.BACResolutionRepository.GetByIdAsync(bacResolutionId, cancellationToken);

        // Phase A.2.1b (C-3): Return the full schedule group (round milestones + project-level post-award milestones).
        var resolutionMilestones = await unitOfWork.BiddingActivityScheduleRepository
            .FindAllAsync(s => s.BACResolutionId == bacResolutionId && !s.IsDeleted, cancellationToken);
        var groupRoundId = targetMilestone.BiddingRoundId
            ?? resolutionMilestones.FirstOrDefault(m => m.BiddingRoundId.HasValue)?.BiddingRoundId;

        var allMilestones = resolutionMilestones
            .Where(s => groupRoundId == null
                ? s.BiddingRoundId == null
                : (s.BiddingRoundId == groupRoundId || s.BiddingRoundId == null))
            .OrderBy(s => s.MilestoneOrder)
            .ToList();

        var response = GetBiddingScheduleByResolutionIdQueryHandler.MapToResponse(bacResolution!, allMilestones, allMilestones[0]);
        return ApiResponse<BiddingScheduleResponse>.Success(response, "Milestone completion status updated.");
    }
}
