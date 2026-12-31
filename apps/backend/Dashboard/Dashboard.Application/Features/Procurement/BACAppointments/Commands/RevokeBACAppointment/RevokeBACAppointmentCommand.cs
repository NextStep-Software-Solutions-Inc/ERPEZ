using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.RevokeBACAppointment;

public sealed record RevokeBACAppointmentCommand(
    Guid AppointmentId,
    string? RevocationOrderNumber,
    string Reason,
    string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class RevokeBACAppointmentCommandValidator : AbstractValidator<RevokeBACAppointmentCommand>
{
    public RevokeBACAppointmentCommandValidator()
    {
        RuleFor(x => x.AppointmentId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(x => x.RevocationOrderNumber).MaximumLength(120);
    }
}

public sealed class RevokeBACAppointmentCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<RevokeBACAppointmentCommandHandler> logger)
    : IRequestHandler<RevokeBACAppointmentCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(RevokeBACAppointmentCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ERPEZ.Shared.Exceptions.ValidationException("A revocation reason is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var appt = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(request.AppointmentId, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        try
        {
            appt.Revoke(request.RevocationOrderNumber?.Trim(), request.Actor, request.Reason.Trim());
        }
        catch (InvalidOperationException ex)
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);
        }

        unitOfWork.BACAppointmentRepository.Update(appt);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=RevokeAppointment tenantId={TenantId} appointmentId={AppointmentId} orderNo={OrderNo} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, request.RevocationOrderNumber ?? "(none)", request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt), "Appointment revoked successfully.");
    }
}
