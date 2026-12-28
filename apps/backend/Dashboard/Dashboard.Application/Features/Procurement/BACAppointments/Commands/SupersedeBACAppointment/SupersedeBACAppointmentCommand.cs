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

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Commands.SupersedeBACAppointment;

public sealed record SupersedeBACAppointmentCommand(
    Guid PriorAppointmentId,
    SupersedeBACAppointmentRequest Request,
    string Actor) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class SupersedeBACAppointmentCommandValidator : AbstractValidator<SupersedeBACAppointmentCommand>
{
    public SupersedeBACAppointmentCommandValidator()
    {
        RuleFor(x => x.PriorAppointmentId).NotEmpty();
        RuleFor(x => x.Request).NotNull();
        RuleFor(x => x.Request.OfficialName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Request.AppointmentOrderNumber).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Request.AppointingAuthority).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(x => x.Request.EffectiveTo)
            .Must((cmd, effectiveTo) => !effectiveTo.HasValue || effectiveTo.Value >= cmd.Request.EffectiveFrom)
            .WithMessage("EffectiveTo cannot be earlier than EffectiveFrom.");
    }
}

public sealed class SupersedeBACAppointmentCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<SupersedeBACAppointmentCommandHandler> logger,
    IFileRegistryService? fileRegistryService = null)
    : IRequestHandler<SupersedeBACAppointmentCommand, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(SupersedeBACAppointmentCommand command, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.OfficialName) ||
            string.IsNullOrWhiteSpace(request.AppointmentOrderNumber) ||
            string.IsNullOrWhiteSpace(request.AppointingAuthority) ||
            string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ERPEZ.Shared.Exceptions.ValidationException(
                "OfficialName, AppointmentOrderNumber, AppointingAuthority, and Reason are required for supersession.");
        }

        if (request.EffectiveTo.HasValue && request.EffectiveTo.Value < request.EffectiveFrom)
            throw new ERPEZ.Shared.Exceptions.ValidationException("EffectiveTo cannot be earlier than EffectiveFrom.");

        var tenantId = tenantContextService.TenantId.Value;
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var prior = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(command.PriorAppointmentId, cancellationToken);
        if (prior == null || prior.IsDeleted || prior.TenantId != tenantId)
            throw new NotFoundException("Prior BAC Appointment not found.");

        if (prior.Committee == null || prior.Committee.IsDeleted)
            throw new NotFoundException("Target BAC Committee not found in the active tenant.");

        if (!prior.Committee.IsActive)
            throw new ERPEZ.Shared.Exceptions.ValidationException("Cannot supersede an appointment under an inactive BAC Committee.");

        if (prior.Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked)
            throw new ERPEZ.Shared.Exceptions.ValidationException($"Appointment is already closed (status: {prior.Status}).");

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

        var replacement = new BACAppointment
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            BACCommitteeId = prior.BACCommitteeId,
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
            SupersedesAppointmentId = prior.Id,
            CreatedBy = command.Actor,
            CreatedAt = DateTime.UtcNow
        };

        if (request.UserId.HasValue)
        {
            try
            {
                replacement.LinkUser(request.UserId.Value, command.Actor, todayUtc);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);
            }
        }

        if (request.ActivateImmediately)
            replacement.Activate(command.Actor);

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
                    replacement.Id,
                    cancellationToken);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new ForbiddenException(ex.Message);
            }
        }

        // Phase 2 — Atomically update prior appointment and insert replacement; compensate ONLY if DB commit definitely did not occur
        var dbCommitted = false;
        var dbCommitUncertain = false;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                prior.MarkReplaced(command.Actor, request.Reason.Trim());
                unitOfWork.BACAppointmentRepository.Update(prior);
                await unitOfWork.BACAppointmentRepository.AddAsync(replacement, cancellationToken);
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

            if (ex is InvalidOperationException)
                throw new ERPEZ.Shared.Exceptions.ValidationException(ex.Message);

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
                // Leave PendingPromotion intact for RecoverIncompletePromotionsAsync; never undo the committed supersession.
                logger.LogWarning(
                    ex,
                    "Finalization failed for superseded BACAppointment {AppointmentId} file {FileId}; deferred to RecoverIncompletePromotionsAsync.",
                    replacement.Id,
                    stagedFile.FileId);
            }
        }

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=SupersedeAppointment tenantId={TenantId} priorAppointmentId={PriorId} newAppointmentId={NewId} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, prior.Id, replacement.Id, command.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(replacement), "Appointment superseded successfully.");
    }
}
