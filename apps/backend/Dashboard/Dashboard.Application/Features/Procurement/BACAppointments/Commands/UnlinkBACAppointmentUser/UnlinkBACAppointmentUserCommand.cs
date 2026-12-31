using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.UnlinkBACAppointmentUser;

public sealed record UnlinkBACAppointmentUserCommand(Guid AppointmentId, string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class UnlinkBACAppointmentUserCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<UnlinkBACAppointmentUserCommandHandler> logger)
    : IRequestHandler<UnlinkBACAppointmentUserCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(UnlinkBACAppointmentUserCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var appt = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(request.AppointmentId, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        var previousUserId = appt.UserId;
        try
        {
            appt.UnlinkUser(request.Actor);
        }
        catch (InvalidOperationException ex)
        {
            throw new ValidationException(ex.Message);
        }

        unitOfWork.BACAppointmentRepository.Update(appt);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=UnlinkUser tenantId={TenantId} appointmentId={AppointmentId} previousUserId={PrevUserId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, previousUserId?.ToString() ?? "(none)", request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt), "ERP user account unlinked while preserving official appointment identity.");
    }
}
