using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACCommittees.Queries.GetBACCommittees;

public sealed record GetBACCommitteesQuery(bool ActiveOnly = false) : IRequest<ApiResponse<List<BACCommitteeDto>>>;

public sealed class GetBACCommitteesQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService)
    : IRequestHandler<GetBACCommitteesQuery, ApiResponse<List<BACCommitteeDto>>>
{
    public async Task<ApiResponse<List<BACCommitteeDto>>> Handle(GetBACCommitteesQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == System.Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var committees = await unitOfWork.BACCommitteeRepository.GetAllWithAppointmentsAsync(request.ActiveOnly, cancellationToken);
        var dtos = committees
            .Where(c => c.TenantId == tenantId)
            .Select(BACCommitteeMapper.ToDto)
            .ToList();

        return ApiResponse<List<BACCommitteeDto>>.Success(dtos);
    }
}
