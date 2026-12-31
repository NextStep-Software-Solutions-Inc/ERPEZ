using System;
using System.Collections.Generic;
using ERPEZ.Domain.Common;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// Represents a BAC resolution linked to a procurement project.
/// Dual purpose:
/// 1. Pre-bidding: Mode/Proceeding decision (BiddingAwardRecommendationId is null)
/// 2. Post-qualification: Award Recommendation resolution (BiddingAwardRecommendationId points to authoritative award recommendation)
/// </summary>
public class BACResolution : TenantScopedEntity
{
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid ProcurementProjectId { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public string ResolutionType { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public string ResolutionNumber { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public DateTime DateResolved { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public string Status { get; set; } = string.Empty;

    public string? WhereasClause { get; set; }
    public string? ResolvedLocation { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? BiddingAwardRecommendationId { get; set; }

    /// <summary>
    /// Optional explicit association to a specific competitive BiddingRound (e.g., Award Recommendation or Failure of Bidding).
    /// Remains NULL for pre-bidding Mode-of-Procurement resolutions and non-competitive procurement modes.
    /// </summary>
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? BiddingRoundId { get; set; }

    /// <summary>
    /// Specific BAC Committee responsible for this resolution (defaults from ProcurementProject.BACCommitteeId).
    /// Frozen on Submitted and permanently immutable on Approved.
    /// </summary>
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? BACCommitteeId { get; set; }

    /// <summary>
    /// Versioned JSON snapshot of the resolved signatories frozen atomically upon formal BAC Resolution approval.
    /// </summary>
    public string? SignatoriesSnapshotJson { get; set; }

    /// <summary>UTC timestamp when the immutable signatory snapshot was locked on approval.</summary>
    public DateTime? SignatoriesLockedAtUtc { get; set; }

    /// <summary>Actor who authorized approval and froze the signatory snapshot.</summary>
    public string? SignatoriesLockedBy { get; set; }

    public bool IsSignatoriesLocked =>
        SignatoriesLockedAtUtc.HasValue && !string.IsNullOrWhiteSpace(SignatoriesSnapshotJson);

    // Navigation properties
    public virtual ProcurementProject ProcurementProject { get; set; } = null!;
    public virtual BiddingRound? BiddingRound { get; set; }
    public virtual BiddingAwardRecommendation? BiddingAwardRecommendation { get; set; }
    public virtual BACCommittee? BACCommittee { get; set; }
    public virtual ICollection<BACResolutionWhereasClauseItem> WhereasClauseItems { get; set; } = new List<BACResolutionWhereasClauseItem>();
    public virtual ICollection<BACResolutionClauseLink> ClauseLinks { get; set; } = new List<BACResolutionClauseLink>();
}
