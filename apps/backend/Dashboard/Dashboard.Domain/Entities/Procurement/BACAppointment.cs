using System;
using System.Collections.Generic;
using ERPEZ.Domain.Common;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Enums;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// Authoritative, effective-dated official appointment to a BAC, TWG, or Secretariat committee (Baseline AD-08).
/// Official identity is strictly independent of ERP user account linkage (UserId is nullable).
/// Uses explicit supersession and revocation rather than destructive overwrites.
/// </summary>
public class BACAppointment : TenantScopedEntity
{
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid BACCommitteeId { get; set; }

    // ── Official Appointee Identity (preserved independently of ERP account linkage) ──

    [Sieve(CanFilter = true, CanSort = true)]
    public string OfficialName { get; set; } = string.Empty;

    public string? OfficialPosition { get; set; }

    public string? OfficeOrUnitName { get; set; }

    // ── Role, Scope & Appointment Authority ──────────────────────────────────

    [Sieve(CanFilter = true, CanSort = true)]
    public BACAppointmentRole AppointmentRole { get; set; } = BACAppointmentRole.RegularMember;

    /// <summary>Optional extensible label when AppointmentRole is OtherAuthorizedRole or agency-specific.</summary>
    public string? CustomRoleLabel { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public BACAppointmentScope Scope { get; set; } = BACAppointmentScope.CommitteeStanding;

    [Sieve(CanFilter = true, CanSort = true)]
    public string AppointmentOrderNumber { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public DateOnly AppointmentDate { get; set; }

    public string AppointingAuthority { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public DateOnly EffectiveFrom { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public DateOnly? EffectiveTo { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public BACAppointmentStatus Status { get; set; } = BACAppointmentStatus.Draft;

    /// <summary>Reference to centrally registered appointment order PDF in storage.StoredFileMetadata.</summary>
    public Guid? SupportingDocumentFileId { get; set; }

    // ── Optional ERP Account Linkage (nullable; never defines or deletes official appointment) ──

    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? UserId { get; set; }

    public DateTime? AccountLinkedAtUtc { get; set; }
    public string? AccountLinkedBy { get; set; }
    public DateTime? AccountUnlinkedAtUtc { get; set; }
    public string? AccountUnlinkedBy { get; set; }

    // ── Explicit Activation, Supersession & Revocation History ───────────────

    public DateTime? ActivatedAtUtc { get; set; }
    public string? ActivatedBy { get; set; }

    /// <summary>Prior appointment explicitly replaced/superseded by this appointment.</summary>
    public Guid? SupersedesAppointmentId { get; set; }

    public DateTime? SupersededAtUtc { get; set; }
    public string? SupersededBy { get; set; }
    public string? SupersessionReason { get; set; }

    public string? RevocationOrderNumber { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevocationReason { get; set; }

    // ── Navigation Properties ────────────────────────────────────────────────

    public virtual BACCommittee Committee { get; set; } = null!;
    public virtual User? User { get; set; }
    public virtual BACAppointment? SupersedesAppointment { get; set; }
    public virtual List<BACAppointment> SupersededByAppointments { get; set; } = [];
    public virtual List<BACProjectAssignment> ProjectAssignments { get; set; } = [];

    // ── Domain Invariant Methods ─────────────────────────────────────────────

    public static void ValidateEffectiveDates(DateOnly effectiveFrom, DateOnly? effectiveTo)
    {
        if (effectiveTo.HasValue && effectiveTo.Value < effectiveFrom)
        {
            throw new ArgumentException("EffectiveTo date cannot be earlier than EffectiveFrom date.");
        }
    }

    public bool IsDateExpiredOn(DateOnly asOfDate) =>
        EffectiveTo.HasValue && asOfDate > EffectiveTo.Value;

    public bool IsEffectiveOn(DateOnly asOfDate)
    {
        if (IsDeleted || Status != BACAppointmentStatus.Active)
            return false;

        if (asOfDate < EffectiveFrom)
            return false;

        if (IsDateExpiredOn(asOfDate))
            return false;

        return true;
    }

    /// <summary>
    /// Evaluates whether this appointment was historically effective on <paramref name="asOfDate"/>,
    /// accounting for appointments that were active on that date and subsequently expired,
    /// were superseded (Replaced), or were revoked after <paramref name="asOfDate"/>.
    /// Does not modify current-day <see cref="IsEffectiveOn"/> semantics.
    /// </summary>
    public bool WasHistoricallyEffectiveOn(DateOnly asOfDate)
    {
        if (IsDeleted || Status == BACAppointmentStatus.Draft)
            return false;

        // A Draft appointment that was revoked or replaced before ever being activated was never effective.
        if (Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked && !ActivatedAtUtc.HasValue)
            return false;

        if (asOfDate < EffectiveFrom)
            return false;

        if (IsDateExpiredOn(asOfDate))
            return false;

        if (Status == BACAppointmentStatus.Replaced)
        {
            if (!SupersededAtUtc.HasValue)
                return false;

            if (DateOnly.FromDateTime(SupersededAtUtc.Value) <= asOfDate)
                return false;
        }

        if (Status == BACAppointmentStatus.Revoked)
        {
            if (!RevokedAtUtc.HasValue)
                return false;

            if (DateOnly.FromDateTime(RevokedAtUtc.Value) <= asOfDate)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Returns true if this appointment was superseded on the exact calendar date <paramref name="asOfDate"/>
    /// after having been activated and within its effective window (used to detect same-day supersession ambiguity).
    /// </summary>
    public bool WasSupersededOnExactDate(DateOnly asOfDate)
    {
        if (IsDeleted || Status != BACAppointmentStatus.Replaced || !ActivatedAtUtc.HasValue || !SupersededAtUtc.HasValue)
            return false;

        if (asOfDate < EffectiveFrom || IsDateExpiredOn(asOfDate))
            return false;

        return DateOnly.FromDateTime(SupersededAtUtc.Value) == asOfDate;
    }

    public void Activate(string? actor)
    {
        if (Status != BACAppointmentStatus.Draft)
            throw new InvalidOperationException($"Only Draft appointments can be activated (current status: {Status}).");

        ValidateEffectiveDates(EffectiveFrom, EffectiveTo);

        Status = BACAppointmentStatus.Active;
        ActivatedAtUtc = DateTime.UtcNow;
        ActivatedBy = actor;
    }

    public void LinkUser(Guid userId, string? actor, DateOnly? asOfDate = null)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId must be a valid non-empty GUID.", nameof(userId));

        if (Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked or BACAppointmentStatus.Expired)
            throw new InvalidOperationException($"Cannot link an ERP account to a closed appointment (status: {Status}).");

        var checkDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (IsDateExpiredOn(checkDate))
            throw new InvalidOperationException("Cannot link an ERP account to a date-expired appointment.");

        // OfficialName, OfficialPosition, and authority fields remain untouched.
        UserId = userId;
        AccountLinkedAtUtc = DateTime.UtcNow;
        AccountLinkedBy = actor;
    }

    public void UnlinkUser(string? actor)
    {
        if (Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked or BACAppointmentStatus.Expired)
            throw new InvalidOperationException($"Cannot unlink an ERP account from a closed historical appointment (status: {Status}).");

        if (!UserId.HasValue)
            return;

        // Official identity and appointment history remain preserved.
        UserId = null;
        AccountUnlinkedAtUtc = DateTime.UtcNow;
        AccountUnlinkedBy = actor;
    }

    public void MarkReplaced(string? actor, string? reason)
    {
        if (Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked)
            throw new InvalidOperationException($"Appointment is already closed (status: {Status}).");

        Status = BACAppointmentStatus.Replaced;
        SupersededAtUtc = DateTime.UtcNow;
        SupersededBy = actor;
        SupersessionReason = reason;
    }

    public void Revoke(string? revocationOrderNumber, string? actor, string? reason)
    {
        if (Status is BACAppointmentStatus.Replaced or BACAppointmentStatus.Revoked)
            throw new InvalidOperationException($"Appointment is already closed (status: {Status}).");

        Status = BACAppointmentStatus.Revoked;
        RevocationOrderNumber = revocationOrderNumber;
        RevokedAtUtc = DateTime.UtcNow;
        RevokedBy = actor;
        RevocationReason = reason;
    }
}
