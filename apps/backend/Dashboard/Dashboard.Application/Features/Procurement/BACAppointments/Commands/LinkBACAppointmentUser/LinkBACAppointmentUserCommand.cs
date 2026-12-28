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

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.LinkBACAppointmentUser;

public sealed record LinkBACAppointmentUserCommand(Guid AppointmentId, Guid UserId, string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class LinkBACAppointmentUserCommandValidator : AbstractValidator<LinkBACAppointmentUserCommand>
{
    public LinkBACAppointmentUserCommandValidator()
    {
        RuleFor(x => x.AppointmentId).NotEmpty();
        RuleFor(x => x.UserId).NotEmpty();
    }
}

public sealed class LinkBACAppointmentUserCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<LinkBACAppointmentUserCommandHandler> logger)
    : IRequestHandler<LinkBACAppointmentUserCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(LinkBACAppointmentUserCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var appt = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(request.AppointmentId, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        var user = await BACAppointmentTenantUserGuard.EnsureActiveTenantUserAsync(
            unitOfWork, request.UserId, tenantId, cancellationToken);

        try
        {
            appt.LinkUser(user.Id, request.Actor, todayUtc);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);
        }

        unitOfWork.BACAppointmentRepository.Update(appt);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=LinkUser tenantId={TenantId} appointmentId={AppointmentId} linkedUserId={UserId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, user.Id, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt), "ERP user account linked to appointment.");
    }
}
