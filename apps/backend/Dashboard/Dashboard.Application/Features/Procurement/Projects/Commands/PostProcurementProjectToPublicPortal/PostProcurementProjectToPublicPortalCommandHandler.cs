using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.Projects.Commands.PostProcurementProjectToPublicPortal;

public class PostProcurementProjectToPublicPortalCommandHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<PostProcurementProjectToPublicPortalCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(
        PostProcurementProjectToPublicPortalCommand request, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        if (project.Status == "Posted")
        {
            throw new ConflictException("Project is already posted to the BAC Public Portal.");
        }

        if (project.Status != "Approved")
        {
            throw new ConflictException(
                $"Cannot post project to public portal. Project status must be 'Approved', but current status is '{project.Status}'.");
        }

        if (!project.ChecklistConfirmed)
        {
            throw new ConflictException(
                "Cannot post project to public portal. The project bidding document checklist must be confirmed and finalized first.");
        }

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var mode = project.ProcurementModeId.HasValue
            ? await unitOfWork.ProcurementModeRepository.GetByIdAsync(project.ProcurementModeId.Value, cancellationToken)
            : null;
        var isCompetitive = validator.IsCompetitiveBiddingMode(mode?.Name);

        BiddingRound? activeRound = null;
        if (isCompetitive || request.BiddingRoundId.HasValue)
        {
            // Phase A.2.1 (Correction C): Competitive portal publication explicitly verifies that the
            // target BiddingRound is Active (never silently activating a Draft round).
            activeRound = await validator.ResolveAndValidateAsync(
                project.Id,
                request.BiddingRoundId,
                BiddingRoundStageRequirement.ActiveOnly,
                cancellationToken);
        }

        project.Status = "Posted";
        project.UpdatedAt = DateTime.UtcNow;

        unitOfWork.ProcurementProjectRepository.Update(project);

        var actPosting = await unitOfWork.ProcurementActivityTypeRepository.Query()
            .FirstOrDefaultAsync(a => a.SystemRole == ERPEZ.Domain.Enums.ProcurementActivitySystemRole.AdvertisementPosting, cancellationToken);

        if (actPosting != null)
        {
            var targetRoundId = activeRound?.Id;
            var schedule = await unitOfWork.BiddingActivityScheduleRepository.Query()
                .FirstOrDefaultAsync(
                    s => s.ProcurementProjectId == project.Id &&
                         s.ProcurementActivityTypeId == actPosting.Id &&
                         s.BiddingRoundId == targetRoundId &&
                         !s.IsDeleted,
                    cancellationToken);

            if (schedule != null)
            {
                schedule.StartDate = DateTime.UtcNow;
                schedule.Status = "Completed";
                unitOfWork.BiddingActivityScheduleRepository.Update(schedule);
            }
            else
            {
                var newSchedule = new BiddingActivitySchedule
                {
                    Id = Guid.NewGuid(),
                    ProcurementProjectId = project.Id,
                    BiddingRoundId = targetRoundId,
                    ProcurementActivityTypeId = actPosting.Id,
                    StartDate = DateTime.UtcNow,
                    EndDate = DateTime.UtcNow.AddDays(7),
                    Venue = "PhilGEPS Portal & University Bulletin",
                    Status = "Completed",
                    IsLocked = true
                };
                await unitOfWork.BiddingActivityScheduleRepository.AddAsync(newSchedule, cancellationToken);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, "Procurement project successfully posted to the BAC Public Portal.");
    }
}
