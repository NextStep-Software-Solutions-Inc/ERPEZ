using System;
using System.Linq;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;

namespace ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;

public sealed record CreateBACCommitteeRequest(
    string Name,
    string Code,
    BACCommitteeType CommitteeType,
    string? CustomClassification = null,
    string? Description = null);

public sealed record UpdateBACCommitteeRequest(
    string Name,
    BACCommitteeType CommitteeType,
    string? CustomClassification = null,
    string? Description = null,
    bool IsActive = true);

public sealed record BACCommitteeDto(
    Guid Id,
    Guid TenantId,
    string Name,
    string Code,
    string CommitteeType,
    string? CustomClassification,
    string? Description,
    bool IsActive,
    int ActiveAppointmentCount,
    DateTime CreatedAt);

public static class BACCommitteeMapper
{
    public static BACCommitteeDto ToDto(BACCommittee c) =>
        new(
            c.Id,
            c.TenantId,
            c.Name,
            c.Code,
            c.CommitteeType.ToString(),
            c.CustomClassification,
            c.Description,
            c.IsActive,
            c.Appointments.Count(a => !a.IsDeleted && a.Status == BACAppointmentStatus.Active),
            c.CreatedAt);
}
