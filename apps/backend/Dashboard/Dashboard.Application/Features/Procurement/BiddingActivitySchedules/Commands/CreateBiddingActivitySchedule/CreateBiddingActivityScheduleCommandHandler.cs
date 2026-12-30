using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.CreateBiddingActivitySchedule;

public class CreateBiddingActivityScheduleCommandHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<CreateBiddingActivityScheduleCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(CreateBiddingActivityScheduleCommand request, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository.GetByIdAsync(request.ProjectId, cancellationToken);
        if (project == null)
        {
            return ApiResponse<Guid>.Fail("Procurement project not found.");
        }

        var activityType = await unitOfWork.ProcurementActivityTypeRepository.GetByIdAsync(request.ScheduleRequest.ProcurementActivityTypeId, cancellationToken);
        if (activityType == null)
        {
            return ApiResponse<Guid>.Fail("Procurement activity type not found.");
        }

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var isPostAward = validator.IsPostAwardSystemRole(activityType.SystemRole);

        var explicitRoundId = request.BiddingRoundId ?? request.ScheduleRequest.BiddingRoundId;
        BiddingRound? resolvedRound = null;
        if (!isPostAward && unitOfWork.BiddingRoundRepository != null)
        {
            var existingRounds = await unitOfWork.BiddingRoundRepository.GetByProjectIdAsync(request.ProjectId, cancellationToken);
            if (explicitRoundId.HasValue || existingRounds.Count > 0)
            {
                resolvedRound = await validator.ResolveAndValidateAsync(
                    request.ProjectId,
                    explicitRoundId,
                    BiddingRoundStageRequirement.DraftOrActive,
                    cancellationToken);
            }
        }

        BiddingActivitySchedule schedule = null!;

        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            BiddingRound? targetRound = resolvedRound;
            if (!isPostAward && targetRound == null && unitOfWork.BiddingRoundRepository != null)
            {
                var mode = project.ProcurementModeId.HasValue
                    ? await unitOfWork.ProcurementModeRepository.GetByIdAsync(project.ProcurementModeId.Value, cancellationToken)
                    : null;

                if (mode == null || validator.IsCompetitiveBiddingMode(mode.Name))
                {
                    targetRound = await unitOfWork.BiddingRoundRepository.EnsureRound1Async(project, cancellationToken);
                }
            }

            schedule = new BiddingActivitySchedule
            {
                ProcurementProjectId = request.ProjectId,
                BiddingRoundId = isPostAward ? null : targetRound?.Id,
                ProcurementActivityTypeId = request.ScheduleRequest.ProcurementActivityTypeId,
                StartDate = request.ScheduleRequest.StartDate,
                EndDate = request.ScheduleRequest.EndDate,
                Venue = request.ScheduleRequest.Venue,
                Status = request.ScheduleRequest.Status,
                Remarks = request.ScheduleRequest.Remarks
            };

            await unitOfWork.BiddingActivityScheduleRepository.AddAsync(schedule, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return ApiResponse<Guid>.Success(schedule.Id, "Bidding activity schedule created successfully.");
    }
}
