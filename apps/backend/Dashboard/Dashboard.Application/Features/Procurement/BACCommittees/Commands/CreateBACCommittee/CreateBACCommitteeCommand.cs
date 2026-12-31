using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACCommittees.Commands.CreateBACCommittee;

public sealed record CreateBACCommitteeCommand(
    string Name,
    string Code,
    BACCommitteeType CommitteeType,
    string? CustomClassification,
    string? Description,
    string Actor) : IRequest<ApiResponse<BACCommitteeDto>>;

public sealed class CreateBACCommitteeCommandValidator : AbstractValidator<CreateBACCommitteeCommand>
{
    public CreateBACCommitteeCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(64);
        RuleFor(x => x.CustomClassification).MaximumLength(150);
        RuleFor(x => x.Description).MaximumLength(1000);
    }
}

public sealed class CreateBACCommitteeCommandHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    ILogger<CreateBACCommitteeCommandHandler> logger)
    : IRequestHandler<CreateBACCommitteeCommand, ApiResponse<BACCommitteeDto>>
{
    public async Task<ApiResponse<BACCommitteeDto>> Handle(CreateBACCommitteeCommand request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Code))
            throw new ERPEZ.Shared.Exceptions.ValidationException("Committee Name and Code are required.");

        var tenantId = tenantContextService.TenantId.Value;
        var normalizedCode = request.Code.Trim().ToUpperInvariant();

        var duplicate = await unitOfWork.BACCommitteeRepository.FindAsync(
            c => c.TenantId == tenantId && c.Code == normalizedCode && !c.IsDeleted,
            cancellationToken);

        if (duplicate != null)
            throw new ConflictException($"A committee with code '{normalizedCode}' already exists in this tenant.");

        var committee = new BACCommittee
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            Code = normalizedCode,
            CommitteeType = request.CommitteeType,
            CustomClassification = request.CustomClassification?.Trim(),
            Description = request.Description?.Trim(),
            IsActive = true,
            CreatedBy = request.Actor,
            CreatedAt = DateTime.UtcNow
        };

        await unitOfWork.BACCommitteeRepository.AddAsync(committee, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=CreateCommittee tenantId={TenantId} committeeId={CommitteeId} code={Code} type={Type} actor={Actor} timestampUtc={TimestampUtc}",
            tenantId, committee.Id, committee.Code, committee.CommitteeType, request.Actor, DateTime.UtcNow.ToString("O"));

        return ApiResponse<BACCommitteeDto>.Success(BACCommitteeMapper.ToDto(committee), "Committee created successfully.");
    }
}
