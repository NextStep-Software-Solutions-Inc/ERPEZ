using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointments;

public sealed record GetBACAppointmentsQuery(
    Guid? CommitteeId = null,
    BACAppointmentStatus? Status = null,
    Guid? UserId = null,
    DateOnly? AsOfDate = null) : IRequest<ApiResponse<List<BACAppointmentDto>>>;

public sealed class GetBACAppointmentsQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService)
    : IRequestHandler<GetBACAppointmentsQuery, ApiResponse<List<BACAppointmentDto>>>
{
    public async Task<ApiResponse<List<BACAppointmentDto>>> Handle(GetBACAppointmentsQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var effectiveDateUtc = request.AsOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var items = request.CommitteeId.HasValue
            ? await unitOfWork.BACAppointmentRepository.GetByCommitteeIdAsync(request.CommitteeId.Value, cancellationToken)
            : await unitOfWork.BACAppointmentRepository.FindAllAsync(a => a.TenantId == tenantId && !a.IsDeleted, cancellationToken);

        var filtered = items.Where(a => a.TenantId == tenantId && !a.IsDeleted);
        if (request.Status.HasValue)
        {
            filtered = request.Status.Value switch
            {
                BACAppointmentStatus.Expired => filtered.Where(a =>
                    a.Status == BACAppointmentStatus.Expired ||
                    (a.Status == BACAppointmentStatus.Active && a.IsDateExpiredOn(effectiveDateUtc))),
                BACAppointmentStatus.Active => filtered.Where(a =>
                    a.Status == BACAppointmentStatus.Active && !a.IsDateExpiredOn(effectiveDateUtc)),
                _ => filtered.Where(a => a.Status == request.Status.Value)
            };
        }

        if (request.UserId.HasValue)
            filtered = filtered.Where(a => a.UserId == request.UserId.Value);

        if (request.AsOfDate.HasValue && request.Status != BACAppointmentStatus.Expired)
            filtered = filtered.Where(a => a.IsEffectiveOn(request.AsOfDate.Value));

        return ApiResponse<List<BACAppointmentDto>>.Success(filtered.Select(BACAppointmentMapper.ToDto).ToList());
    }
}
