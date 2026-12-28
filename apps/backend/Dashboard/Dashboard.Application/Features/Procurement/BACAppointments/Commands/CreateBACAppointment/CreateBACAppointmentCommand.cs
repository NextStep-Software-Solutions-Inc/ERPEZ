using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.CreateBACAppointment;

public sealed record CreateBACAppointmentCommand(
    CreateBACAppointmentRequest Request,
    string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class CreateBACAppointmentCommandValidator : AbstractValidator<CreateBACAppointmentCommand>
{
    public CreateBACAppointmentCommandValidator()
    {
        RuleFor(x => x.Request).NotNull();
        RuleFor(x => x.Request.BACCommitteeId).NotEmpty();
        RuleFor(x => x.Request.OfficialName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Request.AppointmentOrderNumber).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Request.AppointingAuthority).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Request.EffectiveTo)
            .Must((cmd, effectiveTo) => !effectiveTo.HasValue || effectiveTo.Value >= cmd.Request.EffectiveFrom)
            .WithMessage("EffectiveTo cannot be earlier than EffectiveFrom.");
    }
}

public sealed class CreateBACAppointmentCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<CreateBACAppointmentCommandHandler> logger,
    IFileRegistryService? fileRegistryService = null)
    : IRequestHandler<CreateBACAppointmentCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(CreateBACAppointmentCommand command, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.OfficialName) ||
            string.IsNullOrWhiteSpace(request.AppointmentOrderNumber) ||
            string.IsNullOrWhiteSpace(request.AppointingAuthority))
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(
                "OfficialName, AppointmentOrderNumber, and AppointingAuthority are required.");
        }

        if (request.EffectiveTo.HasValue && request.EffectiveTo.Value < request.EffectiveFrom)
            throw new ERPEZ.Shared.Exceptions.ValidationException("EffectiveTo cannot be earlier than EffectiveFrom.");

        var tenantId = tenantContextService.TenantId.Value;
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var committee = await unitOfWork.BACCommitteeRepository.GetByIdAsync(request.BACCommitteeId, cancellationToken);
        if (committee == null || committee.IsDeleted || committee.TenantId != tenantId)
            throw new NotFoundException("Target BAC Committee not found in the active tenant.");

        if (!committee.IsActive)
            throw new ERPEZ.Shared.Exceptions.ValidationException("Cannot create an appointment under an inactive BAC Committee.");

        if (request.UserId.HasValue)
        {
            await BACAppointmentTenantUserGuard.EnsureActiveTenantUserAsync(
                unitOfWork, request.UserId.Value, tenantId, cancellationToken);
        }

        if (request.SupportingDocumentFileId.HasValue && fileRegistryService == null)
        {
            throw new InvalidOperationException(
                "File registry service is required to attach a supporting document.");
        }

        var appt = new BACAppointment
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = request.OfficialName.Trim(),
            OfficialPosition = request.OfficialPosition?.Trim(),
            OfficeOrUnitName = request.OfficeOrUnitName?.Trim(),
            AppointmentRole = request.AppointmentRole,
            CustomRoleLabel = request.CustomRoleLabel?.Trim(),
            Scope = request.Scope,
            AppointmentOrderNumber = request.AppointmentOrderNumber.Trim(),
            AppointmentDate = request.AppointmentDate,
            AppointingAuthority = request.AppointingAuthority.Trim(),
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Status = BACAppointmentStatus.Draft,
            SupportingDocumentFileId = request.SupportingDocumentFileId,
            CreatedBy = command.Actor,
            CreatedAt = DateTime.UtcNow
        };

        if (request.UserId.HasValue)
        {
            try
            {
                appt.LinkUser(request.UserId.Value, command.Actor, todayUtc);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);
            }
        }

        // Phase 1 — Stage supporting document (PendingPromotion + permanent copy; temp blob retained until DB commit)
        StagedFilePromotion? stagedFile = null;
        if (request.SupportingDocumentFileId.HasValue && fileRegistryService != null)
        {
            try
            {
                stagedFile = await fileRegistryService.StageWorkflowFileAsync(
                    request.SupportingDocumentFileId.Value,
                    FileAccessScope.TenantInternal,
                    FileConfidentialityLevel.Internal,
                    "BACAppointment",
                    appt.Id,
                    cancellationToken);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new ForbiddenException(ex.Message);
            }
        }

        // Phase 2 — Commit BACAppointment to DB; compensate ONLY if DB commit definitely did not occur
        var dbCommitted = false;
        var dbCommitUncertain = false;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                await unitOfWork.BACAppointmentRepository.AddAsync(appt, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }, cancellationToken);

            dbCommitted = true;
        }
        catch (Exception ex)
        {
            dbCommitUncertain = SubmitPublicApplicationCommandHandler.IsUncertainCommitException(ex);

            if (!dbCommitted && !dbCommitUncertain && stagedFile != null && fileRegistryService != null)
            {
                await fileRegistryService.CompensateStagedPromotionsAsync([stagedFile], cancellationToken);
            }

            throw;
        }

        // Phase 3 — Finalize staged promotion strictly AFTER confirmed DB commit (PendingPromotion -> Permanent + temp deletion)
        if (stagedFile != null && fileRegistryService != null)
        {
            try
            {
                await fileRegistryService.FinalizeStagedPromotionsAsync([stagedFile], cancellationToken);
            }
            catch (Exception ex)
            {
                // Leave PendingPromotion intact for RecoverIncompletePromotionsAsync; never undo the committed appointment.
                logger.LogWarning(
                    ex,
                    "Finalization failed for BACAppointment {AppointmentId} file {FileId}; deferred to RecoverIncompletePromotionsAsync.",
                    appt.Id,
                    stagedFile.FileId);
            }
        }

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=CreateAppointment tenantId={TenantId} appointmentId={AppointmentId} committeeId={CommitteeId} role={Role} userId={UserId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, appt.Id, appt.BACCommitteeId, appt.AppointmentRole, appt.UserId?.ToString() ?? "(none)", command.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt), "Appointment created successfully.");
    }
}
