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

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.ActivateBACAppointment;

public sealed record ActivateBACAppointmentCommand(Guid Id, string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class ActivateBACAppointmentCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<ActivateBACAppointmentCommandHandler> logger)
    : IRequestHandler<ActivateBACAppointmentCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(ActivateBACAppointmentCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var appt = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(request.Id, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        if (appt.Committee == null || appt.Committee.IsDeleted)
            throw new NotFoundException("Target BAC Committee not found in the active tenant.");

        if (!appt.Committee.IsActive)
            throw new ValidationException("Cannot activate an appointment under an inactive BAC Committee.");

        try
        {
            appt.Activate(request.Actor);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);
        }

        unitOfWork.BACAppointmentRepository.Update(appt);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=ActivateAppointment tenantId={TenantId} appointmentId={AppointmentId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt), "Appointment activated successfully.");
    }
}
