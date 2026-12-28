using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACCommittees.Commands.UpdateBACCommittee;

public sealed record UpdateBACCommitteeCommand(
    Guid Id,
    string Name,
    BACCommitteeType CommitteeType,
    string? CustomClassification,
    string? Description,
    bool IsActive,
    string Actor) : IRequest<ApiResponse<BACCommitteeDto>>;

public sealed class UpdateBACCommitteeCommandValidator : AbstractValidator<UpdateBACCommitteeCommand>
{
    public UpdateBACCommitteeCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CustomClassification).MaximumLength(150);
        RuleFor(x => x.Description).MaximumLength(1000);
    }
}

public sealed class UpdateBACCommitteeCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<UpdateBACCommitteeCommandHandler> logger)
    : IRequestHandler<UpdateBACCommitteeCommand, ApiResponse<BACCommitteeDto>>
{
    public async Task<ApiResponse<BACCommitteeDto>> Handle(UpdateBACCommitteeCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        if (string.IsNullOrWhiteSpace(request.Name))
            throw new ERPEZ.Shared.Exceptions.ValidationException("Committee Name is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var committee = await unitOfWork.BACCommitteeRepository.GetByIdAsync(request.Id, cancellationToken);
        if (committee == null || committee.IsDeleted || committee.TenantId != tenantId)
            throw new NotFoundException("BAC Committee not found.");

        committee.Name = request.Name.Trim();
        committee.CommitteeType = request.CommitteeType;
        committee.CustomClassification = request.CustomClassification?.Trim();
        committee.Description = request.Description?.Trim();
        committee.IsActive = request.IsActive;
        committee.UpdatedBy = request.Actor;
        committee.UpdatedAt = DateTime.UtcNow;

        unitOfWork.BACCommitteeRepository.Update(committee);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=UpdateCommittee tenantId={TenantId} committeeId={CommitteeId} isActive={IsActive} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, committee.Id, committee.IsActive, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACCommitteeDto>.Success(BACCommitteeMapper.ToDto(committee), "Committee updated successfully.");
    }
}
