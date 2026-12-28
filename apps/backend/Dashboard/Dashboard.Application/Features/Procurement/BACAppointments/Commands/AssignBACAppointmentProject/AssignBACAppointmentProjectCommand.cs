using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.AssignBACAppointmentProject;

public sealed record AssignBACAppointmentProjectCommand(
    Guid AppointmentId,
    Guid ProcurementProjectId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Remarks,
    string Actor) : IRequest<ApiResponse<BACProjectAssignmentDto>>;

public sealed class AssignBACAppointmentProjectCommandValidator : AbstractValidator<AssignBACAppointmentProjectCommand>
{
    public AssignBACAppointmentProjectCommandValidator()
    {
        RuleFor(x => x.AppointmentId).NotEmpty();
        RuleFor(x => x.ProcurementProjectId).NotEmpty();
        RuleFor(x => x.Remarks).MaximumLength(1000);
        RuleFor(x => x.EffectiveTo)
            .Must((cmd, effectiveTo) => !effectiveTo.HasValue || effectiveTo.Value >= cmd.EffectiveFrom)
            .WithMessage("EffectiveTo cannot be earlier than EffectiveFrom.");
    }
}

public sealed class AssignBACAppointmentProjectCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<AssignBACAppointmentProjectCommandHandler> logger)
    : IRequestHandler<AssignBACAppointmentProjectCommand, ApiResponse<BACProjectAssignmentDto>>
{
    public async Task<ApiResponse<BACProjectAssignmentDto>> Handle(AssignBACAppointmentProjectCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        if (request.EffectiveTo.HasValue && request.EffectiveTo.Value < request.EffectiveFrom)
            throw new ERPEZ.Shared.Exceptions.ValidationException("EffectiveTo cannot be earlier than EffectiveFrom.");

        var tenantId = tenantContextService.TenantId.Value;
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var appt = await unitOfWork.BACAppointmentRepository.GetByIdAsync(request.AppointmentId, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        if (appt.Status is ERPEZ.Domain.Enums.BACAppointmentStatus.Replaced
                or ERPEZ.Domain.Enums.BACAppointmentStatus.Revoked
                or ERPEZ.Domain.Enums.BACAppointmentStatus.Expired
            || appt.IsDateExpiredOn(todayUtc))
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(
                "Cannot assign a procurement project to a closed or expired BAC Appointment.");
        }

        var project = await unitOfWork.ProcurementProjectRepository.GetByIdAsync(request.ProcurementProjectId, cancellationToken);
        if (project == null || project.IsDeleted || project.TenantId != tenantId)
            throw new NotFoundException("Target Procurement Project not found in the active tenant.");

        var duplicateActive = await unitOfWork.BACProjectAssignmentRepository.FindAsync(
            pa => pa.TenantId == tenantId &&
                  pa.BACAppointmentId == appt.Id &&
                  pa.ProcurementProjectId == project.Id &&
                  pa.IsActive &&
                  !pa.IsDeleted,
            cancellationToken);

        if (duplicateActive != null)
        {
            throw new ConflictException(
                "An active project assignment already exists for this appointment and procurement project.");
        }

        var assignment = new BACProjectAssignment
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            BACAppointmentId = appt.Id,
            ProcurementProjectId = project.Id,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Remarks = request.Remarks?.Trim(),
            IsActive = true,
            CreatedBy = request.Actor,
            CreatedAt = DateTime.UtcNow
        };

        await unitOfWork.BACProjectAssignmentRepository.AddAsync(assignment, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=AssignProject tenantId={TenantId} appointmentId={AppointmentId} projectId={ProjectId} assignmentId={AssignmentId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, project.Id, assignment.Id, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACProjectAssignmentDto>.Success(BACAppointmentMapper.ToDto(assignment), "Project assignment created.");
    }
}
