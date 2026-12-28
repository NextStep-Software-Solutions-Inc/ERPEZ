using System;
using System.Collections.Generic;
using System.Linq;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;

namespace ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;

public sealed record CreateBACAppointmentRequest(
    Guid BACCommitteeId,
    string OfficialName,
    string? OfficialPosition,
    string? OfficeOrUnitName,
    BACAppointmentRole AppointmentRole,
    string? CustomRoleLabel,
    BACAppointmentScope Scope,
    string AppointmentOrderNumber,
    DateOnly AppointmentDate,
    string AppointingAuthority,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    Guid? SupportingDocumentFileId = null,
    Guid? UserId = null);

public sealed record LinkAppointmentUserRequest(Guid UserId);

public sealed record SupersedeBACAppointmentRequest(
    string OfficialName,
    string? OfficialPosition,
    string? OfficeOrUnitName,
    BACAppointmentRole AppointmentRole,
    string? CustomRoleLabel,
    BACAppointmentScope Scope,
    string AppointmentOrderNumber,
    DateOnly AppointmentDate,
    string AppointingAuthority,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Reason,
    Guid? SupportingDocumentFileId = null,
    Guid? UserId = null,
    bool ActivateImmediately = false);

public sealed record RevokeBACAppointmentRequest(
    string? RevocationOrderNumber,
    string Reason);

public sealed record CreateBACProjectAssignmentRequest(
    Guid ProcurementProjectId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo = null,
    string? Remarks = null);

public sealed record BACProjectAssignmentDto(
    Guid Id,
    Guid BACAppointmentId,
    Guid ProcurementProjectId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Remarks,
    bool IsActive);

public sealed record BACAppointmentDto(
    Guid Id,
    Guid TenantId,
    Guid BACCommitteeId,
    string? CommitteeName,
    string OfficialName,
    string? OfficialPosition,
    string? OfficeOrUnitName,
    string AppointmentRole,
    string? CustomRoleLabel,
    string Scope,
    string AppointmentOrderNumber,
    DateOnly AppointmentDate,
    string AppointingAuthority,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    Guid? SupportingDocumentFileId,
    Guid? UserId,
    Guid? SupersedesAppointmentId,
    DateTime? SupersededAtUtc,
    string? SupersessionReason,
    string? RevocationOrderNumber,
    DateTime? RevokedAtUtc,
    string? RevocationReason,
    List<BACProjectAssignmentDto> ProjectAssignments,
    DateTime CreatedAt);

public static class BACAppointmentMapper
{
    public static BACProjectAssignmentDto ToDto(BACProjectAssignment pa) =>
        new(pa.Id, pa.BACAppointmentId, pa.ProcurementProjectId, pa.EffectiveFrom, pa.EffectiveTo, pa.Remarks, pa.IsActive);

    public static BACAppointmentDto ToDto(BACAppointment a) =>
        new(
            a.Id,
            a.TenantId,
            a.BACCommitteeId,
            a.Committee?.Name,
            a.OfficialName,
            a.OfficialPosition,
            a.OfficeOrUnitName,
            a.AppointmentRole.ToString(),
            a.CustomRoleLabel,
            a.Scope.ToString(),
            a.AppointmentOrderNumber,
            a.AppointmentDate,
            a.AppointingAuthority,
            a.EffectiveFrom,
            a.EffectiveTo,
            a.Status.ToString(),
            a.SupportingDocumentFileId,
            a.UserId,
            a.SupersedesAppointmentId,
            a.SupersededAtUtc,
            a.SupersessionReason,
            a.RevocationOrderNumber,
            a.RevokedAtUtc,
            a.RevocationReason,
            a.ProjectAssignments.Where(pa => !pa.IsDeleted).Select(ToDto).ToList(),
            a.CreatedAt);
}
