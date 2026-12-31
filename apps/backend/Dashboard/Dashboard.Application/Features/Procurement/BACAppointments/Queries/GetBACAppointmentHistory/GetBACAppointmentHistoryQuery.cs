using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointmentHistory;

public sealed record GetBACAppointmentHistoryQuery(Guid Id) : IRequest<ApiResponse<List<BACAppointmentDto>>>;

public sealed class GetBACAppointmentHistoryQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService)
    : IRequestHandler<GetBACAppointmentHistoryQuery, ApiResponse<List<BACAppointmentDto>>>
{
    public async Task<ApiResponse<List<BACAppointmentDto>>> Handle(GetBACAppointmentHistoryQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var chain = await unitOfWork.BACAppointmentRepository.GetHistoryChainAsync(request.Id, cancellationToken);
        var tenantChain = chain.Where(a => a.TenantId == tenantId).Select(BACAppointmentMapper.ToDto).ToList();
        if (tenantChain.Count == 0)
            throw new NotFoundException("BAC Appointment not found.");

        return ApiResponse<List<BACAppointmentDto>>.Success(tenantChain);
    }
}
