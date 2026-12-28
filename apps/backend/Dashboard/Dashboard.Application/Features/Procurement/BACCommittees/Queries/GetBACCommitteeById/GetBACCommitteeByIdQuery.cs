using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACCommittees.Queries.GetBACCommitteeById;

public sealed record GetBACCommitteeByIdQuery(Guid Id) : IRequest<ApiResponse<BACCommitteeDto>>;

public sealed class GetBACCommitteeByIdQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService)
    : IRequestHandler<GetBACCommitteeByIdQuery, ApiResponse<BACCommitteeDto>>
{
    public async Task<ApiResponse<BACCommitteeDto>> Handle(GetBACCommitteeByIdQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var committee = await unitOfWork.BACCommitteeRepository.GetByIdAsync(request.Id, cancellationToken);
        if (committee == null || committee.IsDeleted || committee.TenantId != tenantId)
            throw new NotFoundException("BAC Committee not found.");

        return ApiResponse<BACCommitteeDto>.Success(BACCommitteeMapper.ToDto(committee));
    }
}
