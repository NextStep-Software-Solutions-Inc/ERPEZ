using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Enums;

namespace ERPEZ.Application.Interfaces.Services;

public sealed record BacAppointmentVerificationRequest(
    Guid UserId,
    Guid TenantId,
    DateOnly AsOfDate,
    Guid? ProcurementProjectId = null,
    bool RequireProjectAssignment = false,
    IReadOnlyCollection<BACAppointmentRole>? AllowedRoles = null,
    IReadOnlyCollection<BACCommitteeType>? AllowedCommitteeTypes = null);

public sealed record BacAppointmentVerificationResult(
    bool IsVerified,
    string Reason,
    Guid? MatchedAppointmentId = null,
    Guid? MatchedCommitteeId = null,
    string? OfficialName = null,
    BACAppointmentRole? MatchedRole = null)
{
    public static BacAppointmentVerificationResult Verified(
        Guid appointmentId,
        Guid committeeId,
        string officialName,
        BACAppointmentRole role) =>
        new(true, "Active official BAC/TWG appointment verified.", appointmentId, committeeId, officialName, role);

    public static BacAppointmentVerificationResult Denied(string reason) =>
        new(false, reason);
}

/// <summary>
/// Reusable verifier confirming that an authenticated ERP user holds an active, linked, effective-dated
/// official BAC/TWG appointment for the tenant (and project when required).
/// Strictly independent of ERP RBAC permissions: never grants permissions or statutory approval authority.
/// </summary>
public interface IBacAppointmentVerifier
{
    Task<BacAppointmentVerificationResult> VerifyAsync(
        BacAppointmentVerificationRequest request,
        CancellationToken cancellationToken = default);
}
