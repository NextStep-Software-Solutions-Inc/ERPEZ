using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ERPEZ.Application.Features.Procurement.Projects.Commands.ApproveProcurementProject;

public class ApproveProcurementProjectCommandHandler(
    IUnitOfWork unitOfWork,
    IFileStorageService fileStorageService,
    ICurrentUserService currentUserService,
    IFileRegistryService? fileRegistryService = null,
    IBacResolutionSignatoryResolver? signatoryResolver = null)
    : IRequestHandler<ApproveProcurementProjectCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(ApproveProcurementProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository.Query()
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId, cancellationToken);

        if (project == null)
            return ApiResponse<Unit>.Fail("Procurement project not found.");

        if (project.Status == nameof(StatusEnum.Approved))
            return ApiResponse<Unit>.Fail("Procurement project is already approved.");

        var resolutions = await unitOfWork.BACResolutionRepository.ToListAsync(
            unitOfWork.BACResolutionRepository.Query(r => r.ProcurementProjectId == project.Id && !r.IsDeleted),
            cancellationToken);

        // B0.6.1-H1: Strict resolution approval isolation.
        // Only Submitted and unlocked resolutions may be considered; Draft/Returned are never auto-approved;
        // multiple Submitted resolutions fail closed unless ResolutionId is explicitly specified.
        BACResolution? targetResolution = null;
        if (request.Request.ResolutionId.HasValue)
        {
            targetResolution = resolutions.FirstOrDefault(r => r.Id == request.Request.ResolutionId.Value);
            if (targetResolution == null)
                return ApiResponse<Unit>.Fail("Target BAC Resolution was not found on this procurement project.");
            if (targetResolution.IsSignatoriesLocked || string.Equals(targetResolution.Status, nameof(StatusEnum.Approved), StringComparison.OrdinalIgnoreCase))
                return ApiResponse<Unit>.Fail("Target BAC Resolution is already approved and locked.");
            if (!string.Equals(targetResolution.Status, nameof(StatusEnum.Submitted), StringComparison.OrdinalIgnoreCase))
                return ApiResponse<Unit>.Fail($"Target BAC Resolution must be in 'Submitted' status before approval (current status: '{targetResolution.Status}').");
        }
        else
        {
            var submittedResolutions = resolutions
                .Where(r => !r.IsSignatoriesLocked && string.Equals(r.Status, nameof(StatusEnum.Submitted), StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (submittedResolutions.Count > 1)
            {
                return ApiResponse<Unit>.Fail(
                    "Multiple Submitted BAC Resolutions exist on this project. Specify ResolutionId or use POST /api/bac/resolutions/{resolutionId}/approve.");
            }

            targetResolution = submittedResolutions.SingleOrDefault();
        }

        // B0.6.1-M1: Fail closed if a resolution is being approved without IBacResolutionSignatoryResolver.
        if (targetResolution != null && signatoryResolver == null)
        {
            throw new InvalidOperationException(
                "IBacResolutionSignatoryResolver is required to finalize and lock BAC Resolution signatories on approval.");
        }

        // Promote the temp file to permanent storage
        try
        {
            if (fileRegistryService != null)
            {
                await fileRegistryService.PromoteWorkflowFileAsync(request.Request.AttachmentFileId, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "ProcurementProject", project.Id, cancellationToken);
            }
            else
            {
                await fileStorageService.PromoteFileAsync(request.Request.AttachmentFileId, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            return ApiResponse<Unit>.Fail($"Failed to attach file: {ex.Message}");
        }

        // Update project
        project.Status = nameof(StatusEnum.Approved);
        project.ApprovalAttachmentFileId = request.Request.AttachmentFileId;

        // Record Audit Trail Approval Event
        Guid? actorId = Guid.TryParse(currentUserService.UserId, out var parsedActorId) ? parsedActorId : null;
        var actorName = currentUserService.Name ?? currentUserService.Username ?? "BAC Approver";
        var role = currentUserService.Roles?.FirstOrDefault() ?? "Approver";

        var approvalEvent = new ProcurementProjectApprovalEvent
        {
            ProcurementProjectId = project.Id,
            Action = nameof(StatusEnum.Approved),
            ActorId = actorId,
            ActorName = actorName,
            Role = role,
            AttachmentFileId = request.Request.AttachmentFileId,
            Timestamp = DateTime.UtcNow
        };

        // Safeguard C: Atomic approval + signatory snapshot locking for the single targeted Submitted resolution (if any).
        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (targetResolution != null)
            {
                await signatoryResolver!.FinalizeAndLockSignatoriesAsync(
                    project, targetResolution, officeId: null, actor: actorName, explicitApproverName: actorName, cancellationToken: cancellationToken);

                targetResolution.Status = nameof(StatusEnum.Approved);
                unitOfWork.BACResolutionRepository.Update(targetResolution);
            }

            unitOfWork.ProcurementProjectRepository.Update(project);
            await unitOfWork.ProcurementProjectApprovalEventRepository.AddAsync(approvalEvent, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, "Procurement project approved successfully.");
    }
}
