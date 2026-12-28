using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.BACResolutions.Queries.GetBACResolutionSignatoriesPreview;

public sealed record GetBACResolutionSignatoriesPreviewQuery(Guid ResolutionId)
    : IRequest<ApiResponse<ResolvedBacResolutionSignatories>>;

public sealed class GetBACResolutionSignatoriesPreviewQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    IBacResolutionSignatoryResolver signatoryResolver)
    : IRequestHandler<GetBACResolutionSignatoriesPreviewQuery, ApiResponse<ResolvedBacResolutionSignatories>>
{
    public async Task<ApiResponse<ResolvedBacResolutionSignatories>> Handle(
        GetBACResolutionSignatoriesPreviewQuery request,
        CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;

        var resolution = await unitOfWork.BACResolutionRepository.Query()
            .Include(r => r.ProcurementProject)
                .ThenInclude(p => p.ApprovalEvents)
            .FirstOrDefaultAsync(
                r => r.Id == request.ResolutionId && !r.IsDeleted && r.TenantId == tenantId,
                cancellationToken);

        if (resolution == null || resolution.ProcurementProject == null || resolution.ProcurementProject.IsDeleted || resolution.ProcurementProject.TenantId != tenantId)
            throw new NotFoundException("BAC Resolution not found.");

        var resolved = await signatoryResolver.ResolveAsync(
            resolution.ProcurementProject,
            resolution,
            officeId: null,
            explicitApproverName: null,
            cancellationToken: cancellationToken);

        return ApiResponse<ResolvedBacResolutionSignatories>.Success(resolved);
    }
}
