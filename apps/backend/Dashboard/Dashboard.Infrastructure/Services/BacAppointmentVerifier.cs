using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Enums;
using ERPEZ.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Authoritative verifier for official BAC/TWG appointments (Phase B0.2 / Baseline AD-08).
/// Strictly independent of ERP RBAC permissions: never grants permissions or statutory approval authority.
/// </summary>
public sealed class BacAppointmentVerifier(
    ApplicationDbContext dbContext,
    ILogger<BacAppointmentVerifier> logger) : IBacAppointmentVerifier
{
    public async Task<BacAppointmentVerificationResult> VerifyAsync(
        BacAppointmentVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.UserId == Guid.Empty)
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied("Authenticated ERP user ID is required."));

        if (request.TenantId == Guid.Empty)
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied("Tenant context is required."));

        // Confirm the linked ERP user account itself is active and not deleted (deactivating a user
        // blocks authenticated actions without deleting or erasing official appointment history).
        var user = await dbContext.Users!
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.UserId && !u.IsDeleted, cancellationToken);

        if (user == null || !user.IsActive)
        {
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied(
                "Linked ERP user account is inactive or does not exist."));
        }

        // Load all non-deleted appointments linked to this user strictly within the requested tenant.
        var candidates = await dbContext.BACAppointments!
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(a => a.Committee)
            .Include(a => a.ProjectAssignments)
            .Where(a => !a.IsDeleted && a.TenantId == request.TenantId && a.UserId == request.UserId)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied(
                "No official BAC/TWG appointment is linked to this user in the active tenant."));
        }

        var effectiveCandidates = candidates
            .Where(a => a.Committee != null && !a.Committee.IsDeleted && a.Committee.IsActive && a.IsEffectiveOn(request.AsOfDate))
            .ToList();

        if (effectiveCandidates.Count == 0)
        {
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied(
                "No active, effective-dated official BAC/TWG appointment covers the requested date."));
        }

        if (request.AllowedCommitteeTypes is { Count: > 0 })
        {
            effectiveCandidates = effectiveCandidates
                .Where(a => request.AllowedCommitteeTypes.Contains(a.Committee.CommitteeType))
                .ToList();
        }

        if (request.AllowedRoles is { Count: > 0 })
        {
            effectiveCandidates = effectiveCandidates
                .Where(a => request.AllowedRoles.Contains(a.AppointmentRole))
                .ToList();
        }

        if (effectiveCandidates.Count == 0)
        {
            return AuditAndReturn(request, BacAppointmentVerificationResult.Denied(
                "Active official appointment does not match the required committee type or role."));
        }

        // Evaluate project scope:
        // - Standing committee appointments cover agency projects unless RequireProjectAssignment == true.
        // - ProjectSpecific appointments ALWAYS require a matching active effective-dated BACProjectAssignment.
        foreach (var appt in effectiveCandidates)
        {
            var needsProjectMatch = appt.Scope == BACAppointmentScope.ProjectSpecific || request.RequireProjectAssignment;
            if (!needsProjectMatch)
            {
                return AuditAndReturn(request, BacAppointmentVerificationResult.Verified(
                    appt.Id, appt.BACCommitteeId, appt.OfficialName, appt.AppointmentRole));
            }

            if (!request.ProcurementProjectId.HasValue || request.ProcurementProjectId.Value == Guid.Empty)
                continue;

            var hasProjectAssignment = appt.ProjectAssignments.Any(pa =>
                pa.TenantId == request.TenantId &&
                pa.ProcurementProjectId == request.ProcurementProjectId.Value &&
                pa.IsEffectiveOn(request.AsOfDate));

            if (hasProjectAssignment)
            {
                return AuditAndReturn(request, BacAppointmentVerificationResult.Verified(
                    appt.Id, appt.BACCommitteeId, appt.OfficialName, appt.AppointmentRole));
            }
        }

        return AuditAndReturn(request, BacAppointmentVerificationResult.Denied(
            "Official appointment does not have an active project assignment for the target procurement project."));
    }

    private BacAppointmentVerificationResult AuditAndReturn(
        BacAppointmentVerificationRequest req,
        BacAppointmentVerificationResult result)
    {
        logger.LogInformation(
            "BAC_APPOINTMENT_AUDIT action=Verify outcome={Outcome} tenantId={TenantId} userId={UserId} projectId={ProjectId} asOf={AsOf} appointmentId={AppointmentId} timestampUtc={TimestampUtc} reason={Reason}",
            result.IsVerified ? "VERIFIED" : "DENIED",
            req.TenantId,
            req.UserId,
            req.ProcurementProjectId?.ToString() ?? "(none)",
            req.AsOfDate.ToString("yyyy-MM-dd"),
            result.MatchedAppointmentId?.ToString() ?? "(none)",
            DateTime.UtcNow.ToString("O"),
            result.Reason);

        return result;
    }
}
