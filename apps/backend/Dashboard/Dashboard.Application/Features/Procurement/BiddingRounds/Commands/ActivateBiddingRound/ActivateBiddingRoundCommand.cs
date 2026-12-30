using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Dtos;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingRounds.Commands.ActivateBiddingRound;

/// <summary>
/// Explicit, human-authorized Draft -> Active transition for a competitive BiddingRound (Phase A.2.1b C-1).
/// Never triggered implicitly by schedule confirmation/locking or unrelated operations.
/// </summary>
public record ActivateBiddingRoundCommand(Guid ProjectId, Guid RoundId)
    : IRequest<ApiResponse<BiddingRoundSummaryDto>>;

public class ActivateBiddingRoundCommandHandler(
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUserService,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<ActivateBiddingRoundCommand, ApiResponse<BiddingRoundSummaryDto>>
{
    public async Task<ApiResponse<BiddingRoundSummaryDto>> Handle(
        ActivateBiddingRoundCommand request,
        CancellationToken cancellationToken)
    {
        if (request.RoundId == Guid.Empty)
        {
            throw new FluentValidation.ValidationException("A valid non-empty BiddingRoundId is required to activate a bidding round.");
        }

        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        if (!string.Equals(project.Status, "Approved", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(project.Status, "Posted", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(
                $"Cannot activate bidding round: procurement project status must be 'Approved' or 'Posted' (current status: '{project.Status}').");
        }

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            request.ProjectId,
            request.RoundId,
            BiddingRoundStageRequirement.DraftOnly,
            cancellationToken);

        // Prerequisite: round must have a confirmed or locked bidding schedule before activation.
        var roundSchedules = await unitOfWork.BiddingActivityScheduleRepository
            .FindAllAsync(s => s.ProcurementProjectId == request.ProjectId && s.BiddingRoundId == round.Id && !s.IsDeleted, cancellationToken);

        if (roundSchedules.Count == 0)
        {
            throw new ConflictException(
                $"Cannot activate Bidding Round {round.RoundNumber}: a bidding schedule must be created and confirmed or locked first.");
        }

        var isScheduleConfirmedOrLocked = roundSchedules.All(s =>
            string.Equals(s.ScheduleStatus, "confirmed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.ScheduleStatus, "locked", StringComparison.OrdinalIgnoreCase) ||
            s.IsLocked);

        if (!isScheduleConfirmedOrLocked)
        {
            throw new ConflictException(
                $"Cannot activate Bidding Round {round.RoundNumber}: the round's bidding schedule must be confirmed or locked before activation.");
        }

        var actorName = currentUserService.Name ?? currentUserService.Username ?? currentUserService.UserId ?? "BAC Officer";
        round.TransitionTo(BiddingRoundStatus.Active, actorName);
        unitOfWork.BiddingRoundRepository.Update(round);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = new BiddingRoundSummaryDto
        {
            Id = round.Id,
            ProcurementProjectId = round.ProcurementProjectId,
            RoundNumber = round.RoundNumber,
            Status = round.Status,
            StatusName = round.Status.ToString(),
            SnapshotABC = round.SnapshotABC,
            SnapshotProcurementModeId = round.SnapshotProcurementModeId,
            SnapshotProcurementModeName = round.SnapshotProcurementModeName,
            SnapshotCapturedAtUtc = round.SnapshotCapturedAtUtc,
            ActivatedAtUtc = round.ActivatedAtUtc,
            ActivatedBy = round.ActivatedBy,
            ClosedAtUtc = round.ClosedAtUtc,
            ClosedBy = round.ClosedBy,
            ClosureReason = round.ClosureReason
        };

        return ApiResponse<BiddingRoundSummaryDto>.Success(dto, $"Bidding Round {round.RoundNumber} activated successfully.");
    }
}
