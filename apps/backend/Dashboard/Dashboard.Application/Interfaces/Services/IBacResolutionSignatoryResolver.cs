using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;

namespace ERPEZ.Application.Interfaces.Services;

public enum BacResolutionSignatorySourceMode
{
    Snapshot = 0,
    Appointments = 1,
    LegacyFallback = 2
}

public sealed class BacResolutionSignatoryEntry
{
    public Guid? AppointmentId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Position { get; set; } = string.Empty;
    public string RoleLabel { get; set; } = string.Empty;
    public string AppointmentRole { get; set; } = string.Empty;
    public int Order { get; set; }
}

public sealed class BacResolutionSignatorySnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public BacResolutionSignatorySourceMode SourceMode { get; set; }
    public Guid? CommitteeId { get; set; }
    public string? CommitteeCode { get; set; }
    public string? CommitteeName { get; set; }
    public DateOnly ResolvedAsOfDate { get; set; }
    public string EndUserRepName { get; set; } = string.Empty;
    public string EndUserRepPosition { get; set; } = string.Empty;
    public string TechRepName { get; set; } = string.Empty;
    public string TechRepPosition { get; set; } = string.Empty;
    public List<BacResolutionSignatoryEntry> BacMembers { get; set; } = [];
    public string HeadOfAgencyName { get; set; } = string.Empty;
    public string HeadOfAgencyTitle { get; set; } = string.Empty;
    public DateTime? LockedAtUtc { get; set; }
    public string? LockedBy { get; set; }
}

public sealed class ResolvedBacResolutionSignatories
{
    public BacResolutionSignatorySnapshot Snapshot { get; init; } = new();
    public List<string> Warnings { get; init; } = [];
    public List<string> BlockingErrors { get; init; } = [];
    public bool IsValidForFinalization => BlockingErrors.Count == 0;
}

/// <summary>
/// Centralized B0.6 resolver and finalizer for BAC Resolution signatories.
/// Separates signatory display resolution from meeting quorum rules and HoPE approval authority.
/// </summary>
public interface IBacResolutionSignatoryResolver
{
    Task<ResolvedBacResolutionSignatories> ResolveAsync(
        ProcurementProject project,
        BACResolution resolution,
        Guid? officeId = null,
        string? explicitApproverName = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates an explicitly requested BACCommitteeId (same tenant, non-deleted, active, CommitteeType == BAC).
    /// </summary>
    Task ValidateCommitteeSelectionAsync(
        Guid tenantId,
        Guid committeeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates and materializes BACResolution.BACCommitteeId when transitioning to Submitted
    /// so committee selection is frozen for the review cycle.
    /// </summary>
    Task FreezeCommitteeOnSubmissionAsync(
        ProcurementProject project,
        BACResolution resolution,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates signatories and populates the immutable SignatoriesSnapshotJson + lock metadata
    /// on <paramref name="resolution"/>. Caller must persist atomically in the approval transaction.
    /// Idempotent: if already locked, returns the existing snapshot without mutating it.
    /// </summary>
    Task<BacResolutionSignatorySnapshot> FinalizeAndLockSignatoriesAsync(
        ProcurementProject project,
        BACResolution resolution,
        Guid? officeId,
        string actor,
        string? explicitApproverName = null,
        CancellationToken cancellationToken = default);
}
