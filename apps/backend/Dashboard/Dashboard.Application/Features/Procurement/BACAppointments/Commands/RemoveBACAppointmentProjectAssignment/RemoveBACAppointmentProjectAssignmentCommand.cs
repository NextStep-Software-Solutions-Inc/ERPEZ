using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.RemoveBACAppointmentProjectAssignment;

public sealed record RemoveBACAppointmentProjectAssignmentCommand(
    Guid AppointmentId,
    Guid AssignmentId,
    string Actor) : IRequest<ApiResponse<bool>>;

public sealed class RemoveBACAppointmentProjectAssignmentCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<RemoveBACAppointmentProjectAssignmentCommandHandler> logger)
    : IRequestHandler<RemoveBACAppointmentProjectAssignmentCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(RemoveBACAppointmentProjectAssignmentCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var assignment = await unitOfWork.BACProjectAssignmentRepository.GetByIdAsync(request.AssignmentId, cancellationToken);
        if (assignment == null || assignment.IsDeleted || assignment.TenantId != tenantId || assignment.BACAppointmentId != request.AppointmentId)
            throw new NotFoundException("Project assignment not found.");

        assignment.IsActive = false;
        assignment.IsDeleted = true;
        assignment.DeletedAt = DateTime.UtcNow;
        assignment.DeletedBy = request.Actor;

        unitOfWork.BACProjectAssignmentRepository.Update(assignment);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=RemoveProjectAssignment tenantId={TenantId} appointmentId={AppointmentId} assignmentId={AssignmentId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, request.AppointmentId, request.AssignmentId, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<bool>.Success(true, "Project assignment removed.");
    }
}
