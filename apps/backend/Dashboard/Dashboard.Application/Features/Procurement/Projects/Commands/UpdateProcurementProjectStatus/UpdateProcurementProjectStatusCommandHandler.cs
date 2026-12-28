using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.Projects.Commands.UpdateProcurementProjectStatus;

public class UpdateProcurementProjectStatusCommandHandler(
    IUnitOfWork unitOfWork,
    IBacResolutionSignatoryResolver? signatoryResolver = null,
    ICurrentUserService? currentUserService = null)
    : IRequestHandler<UpdateProcurementProjectStatusCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(UpdateProcurementProjectStatusCommand request, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository.GetByIdAsync(request.Id, cancellationToken);
        if (project == null)
        {
            return ApiResponse<Unit>.Fail("Procurement project not found.");
        }

        if (!Enum.TryParse<StatusEnum>(request.StatusRequest.Status, true, out var newStatusEnum) ||
            !(newStatusEnum is StatusEnum.Draft or StatusEnum.Submitted or StatusEnum.Returned or StatusEnum.Approved))
        {
            return ApiResponse<Unit>.Fail("Invalid status. Supported statuses are Draft, Submitted, Returned, Approved.");
        }

        var currentStatusEnum = StatusEnum.Draft;
        if (!string.IsNullOrEmpty(project.Status) && Enum.TryParse<StatusEnum>(project.Status, true, out var parsedCurrent))
        {
            currentStatusEnum = parsedCurrent;
        }

        if (!IsValidTransition(currentStatusEnum, newStatusEnum))
        {
            return ApiResponse<Unit>.Fail($"Cannot transition from '{currentStatusEnum}' status to '{newStatusEnum}'.");
        }

        var resolutions = await unitOfWork.BACResolutionRepository.ToListAsync(
            unitOfWork.BACResolutionRepository.Query(r => r.ProcurementProjectId == project.Id),
            cancellationToken);

        // Under RA 12009 (NGPA), Mode Recommendation BAC Resolutions (procurement-mode-recommendation)
        // represent the pre-procurement phase where the BAC recommends the modality to the HoPE.
        // An RFQ cannot and must not be required before this mode recommendation is approved,
        // because the legal authority to issue an RFQ stems from the approved BAC Resolution.
        // Only post-canvassing Award Recommendations (award-recommendation) require completed RFQs.
        var isModeRecommendation = resolutions.Count == 0 || resolutions.Any(r =>
            string.Equals(r.ResolutionType, "procurement-mode-recommendation", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(r.ResolutionType));

        if (!isModeRecommendation && newStatusEnum is StatusEnum.Approved)
        {
            var mode = project.ProcurementModeId.HasValue 
                ? await unitOfWork.ProcurementModeRepository.GetByIdAsync(project.ProcurementModeId.Value, cancellationToken)
                : null;

            var isSvp = (mode != null && (mode.Name.Contains("Small Value", StringComparison.OrdinalIgnoreCase) ||
                                          mode.Name.Contains("SVP", StringComparison.OrdinalIgnoreCase) ||
                                          mode.Name.Contains("53.9", StringComparison.OrdinalIgnoreCase)))
                        || (project.ContractNo != null && project.ContractNo.Contains("SVP", StringComparison.OrdinalIgnoreCase));

            if (isSvp && project.ConsolidatedPRId.HasValue)
            {
                var hasRfq = await unitOfWork.RFQRepository.Query()
                    .AnyAsync(r => r.ConsolidatedPRId == project.ConsolidatedPRId.Value && !r.IsDeleted, cancellationToken);
                if (!hasRfq)
                {
                    return ApiResponse<Unit>.Fail("Cannot approve award for Small Value Procurement project: An associated Request for Quotation (RFQ) with completed quotations is required.");
                }
            }
        }

        var actorName = currentUserService?.Name ?? currentUserService?.Username ?? "BAC Approver";
        var activeResolutions = resolutions.Where(r => !r.IsDeleted).ToList();

        // B0.6.1-H1 & M1: Strict resolution targeting on Approved; never auto-approve Draft/Returned or multiple Submitted.
        if (newStatusEnum == StatusEnum.Approved)
        {
            ERPEZ.Domain.Entities.Procurement.BACResolution? targetResolution = null;
            if (request.StatusRequest.ResolutionId.HasValue)
            {
                targetResolution = activeResolutions.FirstOrDefault(r => r.Id == request.StatusRequest.ResolutionId.Value);
                if (targetResolution == null)
                    return ApiResponse<Unit>.Fail("Target BAC Resolution was not found on this procurement project.");
                if (targetResolution.IsSignatoriesLocked || string.Equals(targetResolution.Status, nameof(StatusEnum.Approved), StringComparison.OrdinalIgnoreCase))
                    return ApiResponse<Unit>.Fail("Target BAC Resolution is already approved and locked.");
                if (!string.Equals(targetResolution.Status, nameof(StatusEnum.Submitted), StringComparison.OrdinalIgnoreCase))
                    return ApiResponse<Unit>.Fail($"Target BAC Resolution must be in 'Submitted' status before approval (current status: '{targetResolution.Status}').");
            }
            else
            {
                var submittedResolutions = activeResolutions
                    .Where(r => !r.IsSignatoriesLocked && string.Equals(r.Status, nameof(StatusEnum.Submitted), StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (submittedResolutions.Count > 1)
                {
                    return ApiResponse<Unit>.Fail(
                        "Multiple Submitted BAC Resolutions exist on this project. Specify ResolutionId or use POST /api/bac/resolutions/{resolutionId}/approve.");
                }

                targetResolution = submittedResolutions.SingleOrDefault();
            }

            if (targetResolution != null && signatoryResolver == null)
            {
                throw new InvalidOperationException(
                    "IBacResolutionSignatoryResolver is required to finalize and lock BAC Resolution signatories on approval.");
            }

            await unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                project.Status = newStatusEnum.ToString();
                unitOfWork.ProcurementProjectRepository.Update(project);

                if (targetResolution != null)
                {
                    await signatoryResolver!.FinalizeAndLockSignatoriesAsync(
                        project, targetResolution, officeId: null, actor: actorName, explicitApproverName: actorName, cancellationToken: cancellationToken);

                    targetResolution.Status = nameof(StatusEnum.Approved);
                    unitOfWork.BACResolutionRepository.Update(targetResolution);
                }

                await unitOfWork.SaveChangesAsync(cancellationToken);
            }, cancellationToken);

            return ApiResponse<Unit>.Success(Unit.Value, $"Procurement project status updated to {newStatusEnum} successfully.");
        }

        // Non-Approved transitions (Draft, Submitted, Returned): never mutate already Approved/locked resolutions.
        var mutableResolutions = activeResolutions
            .Where(r => !r.IsSignatoriesLocked && !string.Equals(r.Status, nameof(StatusEnum.Approved), StringComparison.OrdinalIgnoreCase))
            .Where(r => !request.StatusRequest.ResolutionId.HasValue || r.Id == request.StatusRequest.ResolutionId.Value)
            .ToList();

        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            project.Status = newStatusEnum.ToString();
            unitOfWork.ProcurementProjectRepository.Update(project);

            foreach (var res in mutableResolutions)
            {
                if (newStatusEnum == StatusEnum.Submitted && signatoryResolver != null)
                {
                    await signatoryResolver.FreezeCommitteeOnSubmissionAsync(project, res, cancellationToken);
                }

                res.Status = newStatusEnum.ToString();
                unitOfWork.BACResolutionRepository.Update(res);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, $"Procurement project status updated to {newStatusEnum} successfully.");
    }

    private static bool IsValidTransition(StatusEnum currentStatus, StatusEnum newStatus)
    {
        if (currentStatus == newStatus)
            return true;

        return (currentStatus, newStatus) switch
        {
            (StatusEnum.Draft, StatusEnum.Submitted) => true,
            (StatusEnum.Submitted, StatusEnum.Approved) => true,
            (StatusEnum.Submitted, StatusEnum.Returned) => true,
            (StatusEnum.Returned, StatusEnum.Draft) => true,
            (StatusEnum.Returned, StatusEnum.Submitted) => true,
            _ => false
        };
    }
}

