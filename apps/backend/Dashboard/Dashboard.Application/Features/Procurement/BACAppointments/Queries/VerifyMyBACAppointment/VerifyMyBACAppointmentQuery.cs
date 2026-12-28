using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Queries.VerifyMyBACAppointment;

public sealed record VerifyMyBACAppointmentQuery(
    string ActorSubject,
    Guid? ProcurementProjectId = null,
    bool RequireProjectAssignment = false,
    DateOnly? AsOfDate = null) : IRequest<ApiResponse<BacAppointmentVerificationResult>>;

public sealed class VerifyMyBACAppointmentQueryHandler(
    IUnitOfWork unitOfWork,
    ITenantContextService tenantContextService,
    IBacAppointmentVerifier appointmentVerifier)
    : IRequestHandler<VerifyMyBACAppointmentQuery, ApiResponse<BacAppointmentVerificationResult>>
{
    public async Task<ApiResponse<BacAppointmentVerificationResult>> Handle(VerifyMyBACAppointmentQuery request, CancellationToken cancellationToken)
    {
        if (!tenantContextService.IsResolved || !tenantContextService.TenantId.HasValue || tenantContextService.TenantId.Value == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var tenantId = tenantContextService.TenantId.Value;
        var user = await unitOfWork.UserRepository.FindAsync(
            u => !u.IsDeleted && (u.ExternalIdentityId == request.ActorSubject || u.Id.ToString() == request.ActorSubject),
            cancellationToken);

        if (user == null)
        {
            return ApiResponse<BacAppointmentVerificationResult>.Success(
                BacAppointmentVerificationResult.Denied("Authenticated ERP user record not found."));
        }

        var result = await appointmentVerifier.VerifyAsync(
            new BacAppointmentVerificationRequest(
                UserId: user.Id,
                TenantId: tenantId,
                AsOfDate: request.AsOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow),
                ProcurementProjectId: request.ProcurementProjectId,
                RequireProjectAssignment: request.RequireProjectAssignment),
            cancellationToken);

        return ApiResponse<BacAppointmentVerificationResult>.Success(result);
    }
}
