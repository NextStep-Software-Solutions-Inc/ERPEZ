using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACResolutions.Commands.ApproveBACResolution;

public sealed record ApproveBACResolutionRequest(string? Remarks = null);

public sealed record ApproveBACResolutionCommand(
    Guid ResolutionId,
    string? Remarks = null) : IRequest<ApiResponse<BacResolutionSignatorySnapshot>>;

public sealed class ApproveBACResolutionCommandValidator : AbstractValidator<ApproveBACResolutionCommand>
{
    public ApproveBACResolutionCommandValidator()
    {
        RuleFor(x => x.ResolutionId).NotEmpty();
        RuleFor(x => x.Remarks).MaximumLength(1000);
    }
}

public sealed class ApproveBACResolutionCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ERPEZ.Application.Interfaces.ICurrentUserService currentUserService,
    IBacResolutionSignatoryResolver signatoryResolver,
    ILogger<ApproveBACResolutionCommandHandler> logger)
    : IRequestHandler<ApproveBACResolutionCommand, ApiResponse<BacResolutionSignatorySnapshot>>
{
    public async Task<ApiResponse<BacResolutionSignatorySnapshot>> Handle(
        ApproveBACResolutionCommand request,
        CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;

        var resolution = await unitOfWork.BACResolutionRepository.Query()
            .Include(r => r.ProcurementProject)
                .ThenInclude(p => p.ApprovalEvents)
            .FirstOrDefaultAsync(
                r => r.Id == request.ResolutionId && !r.IsDeleted && r.TenantId == tenantId,
                cancellationToken);

        if (resolution == null || resolution.ProcurementProject == null || resolution.ProcurementProject.IsDeleted || resolution.ProcurementProject.TenantId != tenantId)
            throw new NotFoundException("BAC Resolution not found.");

        if (string.Equals(resolution.Status, nameof(StatusEnum.Approved), StringComparison.OrdinalIgnoreCase) || resolution.IsSignatoriesLocked)
            throw new ConflictException("BAC Resolution is already approved and locked.");

        if (!string.Equals(resolution.Status, nameof(StatusEnum.Submitted), StringComparison.OrdinalIgnoreCase))
            throw new ERPEZ.Shared.Exceptions.ValidationException($"BAC Resolution must be in 'Submitted' status before approval (current status: '{resolution.Status}').");

        var project = resolution.ProcurementProject;
        Guid? actorId = Guid.TryParse(currentUserService.UserId, out var parsedActorId) ? parsedActorId : null;
        var actorName = currentUserService.Name ?? currentUserService.Username ?? "BAC Approver";
        var actorRole = currentUserService.Roles?.FirstOrDefault() ?? "Approver";

        BacResolutionSignatorySnapshot snapshot = null!;

        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            snapshot = await signatoryResolver.FinalizeAndLockSignatoriesAsync(
                project,
                resolution,
                officeId: null,
                actor: actorName,
                explicitApproverName: actorName,
                cancellationToken: cancellationToken);

            resolution.Status = nameof(StatusEnum.Approved);
            resolution.UpdatedAt = DateTime.UtcNow;
            resolution.UpdatedBy = actorName;

            var approvalEvent = new ProcurementProjectApprovalEvent
            {
                ProcurementProjectId = project.Id,
                Action = nameof(StatusEnum.Approved),
                ActorId = actorId,
                ActorName = actorName,
                Role = actorRole,
                Remarks = string.IsNullOrWhiteSpace(request.Remarks)
                    ? $"BAC Resolution {resolution.ResolutionNumber} approved."
                    : $"BAC Resolution {resolution.ResolutionNumber} approved: {request.Remarks.Trim()}",
                Timestamp = DateTime.UtcNow
            };

            unitOfWork.BACResolutionRepository.Update(resolution);
            await unitOfWork.ProcurementProjectApprovalEventRepository.AddAsync(approvalEvent, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        logger.LogInformation(
            "BAC_RESOLUTION_APPROVED tenantId={TenantId} resolutionId={ResolutionId} resolutionNo={ResolutionNumber} committeeId={CommitteeId} sourceMode={SourceMode} actor={Actor}",
            tenantId, resolution.Id, resolution.ResolutionNumber, resolution.BACCommitteeId, snapshot.SourceMode, actorName);

        return ApiResponse<BacResolutionSignatorySnapshot>.Success(
            snapshot,
            "BAC Resolution approved and signatory snapshot locked successfully.");
    }
}
