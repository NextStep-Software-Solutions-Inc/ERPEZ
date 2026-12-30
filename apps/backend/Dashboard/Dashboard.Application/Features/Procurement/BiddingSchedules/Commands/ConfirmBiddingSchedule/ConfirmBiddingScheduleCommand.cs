using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Dtos;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetBiddingScheduleByResolutionId;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.ConfirmBiddingSchedule;

public record ConfirmBiddingScheduleCommand(
    Guid ScheduleId,
    string ConfirmedBy
) : IRequest<ApiResponse<BiddingScheduleResponse>>;

public class ConfirmBiddingScheduleCommandHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<ConfirmBiddingScheduleCommand, ApiResponse<BiddingScheduleResponse>>
{
    public async Task<ApiResponse<BiddingScheduleResponse>> Handle(
        ConfirmBiddingScheduleCommand request,
        CancellationToken cancellationToken)
    {
        var milestones = await unitOfWork.BiddingActivityScheduleRepository
            .FindAllAsync(s => !s.IsDeleted && (s.BACResolutionId == request.ScheduleId || s.Id == request.ScheduleId), cancellationToken);

        if (milestones.Count == 0)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Schedule '{request.ScheduleId}' not found.");
        }

        if (milestones[0].BACResolutionId is not Guid bacResolutionId)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Schedule '{request.ScheduleId}' is not linked to a BAC Resolution.");
        }

        // Phase A.2.1d: Never infer target round via FirstOrDefault; fail closed with ConflictException
        // whenever multiple bidding rounds exist under the same resolution without an explicit round-scoped ScheduleId.
        var distinctMatchedRoundIds = milestones
            .Where(m => m.BiddingRoundId.HasValue)
            .Select(m => m.BiddingRoundId!.Value)
            .Distinct()
            .ToList();

        if (distinctMatchedRoundIds.Count > 1)
        {
            throw new ConflictException(
                "Multiple bidding rounds exist for this resolution schedule. Specify a round-scoped milestone or schedule.");
        }

        Guid? targetRoundId = distinctMatchedRoundIds.Count == 1 ? distinctMatchedRoundIds[0] : null;
        if (targetRoundId == null)
        {
            var resolutionSchedules = await unitOfWork.BiddingActivityScheduleRepository
                .FindAllAsync(s => s.BACResolutionId == bacResolutionId && !s.IsDeleted, cancellationToken);
            var distinctResolutionRoundIds = resolutionSchedules
                .Where(s => s.BiddingRoundId.HasValue)
                .Select(s => s.BiddingRoundId!.Value)
                .Distinct()
                .ToList();

            if (distinctResolutionRoundIds.Count > 1)
            {
                throw new ConflictException(
                    "Multiple bidding rounds exist for this resolution schedule. Specify a round-scoped milestone or schedule.");
            }

            if (distinctResolutionRoundIds.Count == 1)
            {
                targetRoundId = distinctResolutionRoundIds[0];
            }
        }

        var allMilestones = (await unitOfWork.BiddingActivityScheduleRepository
            .FindAllAsync(s => s.BACResolutionId == bacResolutionId &&
                               !s.IsDeleted &&
                               (targetRoundId == null
                                   ? s.BiddingRoundId == null
                                   : (s.BiddingRoundId == targetRoundId || s.BiddingRoundId == null)), cancellationToken))
            .OrderBy(s => s.MilestoneOrder).ToList();

        if (allMilestones.Count == 0)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Schedule '{request.ScheduleId}' not found.");
        }

        // Phase A.2.1e (H-1): Separate target-round prerequisite validation from shared null-round post-award transitions
        // so Round 2+ can be confirmed independently after Round 1 has already confirmed/locked shared post-award rows.
        var targetRoundMilestones = targetRoundId.HasValue
            ? allMilestones.Where(m => m.BiddingRoundId == targetRoundId.Value).ToList()
            : allMilestones;
        var sharedPostAwardMilestones = targetRoundId.HasValue
            ? allMilestones.Where(m => m.BiddingRoundId == null).ToList()
            : [];

        if (targetRoundMilestones.Count == 0)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail($"Schedule '{request.ScheduleId}' not found.");
        }

        if (targetRoundMilestones.Any(m =>
                m.IsLocked ||
                !(m.ScheduleStatus ?? "draft").Equals("draft", StringComparison.OrdinalIgnoreCase)))
        {
            return ApiResponse<BiddingScheduleResponse>.Fail("Only draft schedules can be confirmed.");
        }

        // Shared post-award milestones may be Draft (to be confirmed), or already Confirmed/Locked by an earlier round
        // (preserved untouched). Any other status is unexpected and rejected rather than silently overwritten.
        var invalidSharedPostAward = sharedPostAwardMilestones.FirstOrDefault(m =>
        {
            var status = m.ScheduleStatus ?? "draft";
            var isDraft = !m.IsLocked && status.Equals("draft", StringComparison.OrdinalIgnoreCase);
            var isAlreadyConfirmedOrLocked =
                status.Equals("confirmed", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("locked", StringComparison.OrdinalIgnoreCase);
            return !isDraft && !isAlreadyConfirmedOrLocked;
        });

        if (invalidSharedPostAward != null)
        {
            return ApiResponse<BiddingScheduleResponse>.Fail(
                $"Cannot confirm schedule: shared post-award milestone '{invalidSharedPostAward.MilestoneKey ?? invalidSharedPostAward.Id.ToString()}' has unexpected status '{invalidSharedPostAward.ScheduleStatus}'.");
        }

        var now = DateTime.UtcNow;
        var milestonesToConfirm = targetRoundMilestones
            .Concat(sharedPostAwardMilestones.Where(m =>
                !m.IsLocked &&
                (m.ScheduleStatus ?? "draft").Equals("draft", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        foreach (var m in milestonesToConfirm)
        {
            m.ScheduleStatus = "confirmed";
            m.ConfirmedAt = now;
            m.ConfirmedBy = request.ConfirmedBy;
            unitOfWork.BiddingActivityScheduleRepository.Update(m);
        }

        // Phase A.2.1 (Correction C): Schedule confirmation controls ONLY the schedule's own lifecycle.
        // BiddingRound activation (Draft -> Active) is a separate, explicit lifecycle transition.
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var bacResolution = await unitOfWork.BACResolutionRepository.GetByIdAsync(bacResolutionId, cancellationToken);
        var response = GetBiddingScheduleByResolutionIdQueryHandler.MapToResponse(bacResolution!, allMilestones, allMilestones[0]);
        return ApiResponse<BiddingScheduleResponse>.Success(response, "Bidding schedule confirmed successfully.");
    }
}
