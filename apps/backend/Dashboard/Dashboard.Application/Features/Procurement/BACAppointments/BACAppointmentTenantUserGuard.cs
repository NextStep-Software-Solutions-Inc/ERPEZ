using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Exceptions;

namespace ERPEZ.Application.Features.Procurement.BACAppointments;

/// <summary>
/// Enforces tenant-safe ERP user linkage for BAC/TWG appointments (B0.2-H1).
/// User is a global BaseEntity without an EF tenant query filter; therefore, linkage
/// requires positive, verifiable association with the active tenant via Office.TenantId
/// or an active PersonnelPosition in the active tenant, and rejects any user whose
/// primary Office belongs to another tenant or cannot be verified.
/// </summary>
internal static class BACAppointmentTenantUserGuard
{
    public static async Task<User> EnsureActiveTenantUserAsync(
        IUnitOfWork unitOfWork,
        Guid userId,
        Guid activeTenantId,
        CancellationToken cancellationToken)
    {
        var user = await unitOfWork.UserRepository.GetByIdWithOfficeAsync(userId, cancellationToken);
        if (user == null || user.IsDeleted || !user.IsActive)
        {
            throw new ValidationException("Linked ERP user account was not found or is inactive.");
        }

        // If the user is assigned to an Office, that Office MUST exist, be active/non-deleted,
        // and belong to the active tenant (under EF tenant filters a cross-tenant Office resolves as null).
        if (user.OfficeId.HasValue)
        {
            if (user.Office == null || user.Office.IsDeleted || user.Office.TenantId != activeTenantId)
            {
                throw new ForbiddenException(
                    "Target ERP user account does not belong to the active tenant.");
            }

            return user;
        }

        // If the user has no OfficeId, require an active, non-deleted PersonnelPosition in the active tenant.
        var hasActiveTenantPosition = user.PersonnelPositions.Any(pp =>
            !pp.IsDeleted &&
            pp.IsActive &&
            pp.TenantId == activeTenantId);

        if (!hasActiveTenantPosition)
        {
            throw new ForbiddenException(
                "Target ERP user account is not verifiably associated with the active tenant.");
        }

        return user;
    }
}
