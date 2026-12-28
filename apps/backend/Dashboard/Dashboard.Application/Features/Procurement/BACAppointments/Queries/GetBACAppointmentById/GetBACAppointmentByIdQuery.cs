using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointmentById;

public sealed record GetBACAppointmentByIdQuery(Guid Id) : IRequest<ApiResponse<BACAppointmentDto>>;

public sealed class GetBACAppointmentByIdQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService)
    : IRequestHandler<GetBACAppointmentByIdQuery, ApiResponse<BACAppointmentDto>>
{
    public async Task<ApiResponse<BACAppointmentDto>> Handle(GetBACAppointmentByIdQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var appt = await unitOfWork.BACAppointmentRepository.GetWithDetailsAsync(request.Id, cancellationToken);
        if (appt == null || appt.IsDeleted || appt.TenantId != tenantId)
            throw new NotFoundException("BAC Appointment not found.");

        return ApiResponse<BACAppointmentDto>.Success(BACAppointmentMapper.ToDto(appt));
    }
}
