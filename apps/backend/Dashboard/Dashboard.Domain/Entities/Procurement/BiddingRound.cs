using System;
using System.Collections.Generic;
using ERPEZ.Domain.Common;
using ERPEZ.Domain.Enums;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// First-class entity representing a single bidding attempt (Round 1..N) under a ProcurementProject.
/// Preserves an immutable procurement context snapshot (ABC, mode, funding source, scope, source ref/version)
/// so later upstream APP/Consolidated PR amendments never rewrite historical bidding rounds.
/// </summary>
public class BiddingRound : TenantScopedEntity
{
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid ProcurementProjectId { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public int RoundNumber { get; set; } = 1;

    [Sieve(CanFilter = true, CanSort = true)]
    public BiddingRoundStatus Status { get; set; } = BiddingRoundStatus.Draft;

    // ── Immutable Procurement Context Snapshot (captured at round creation) ──

    [Sieve(CanFilter = true, CanSort = true)]
    public decimal SnapshotABC { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? SnapshotProcurementModeId { get; set; }

    public string? SnapshotProcurementModeName { get; set; }

    public Guid? SnapshotFundSourceId { get; set; }

    public string? SnapshotFundSourceName { get; set; }

    public string? SnapshotProcurementScope { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public ProcurementProjectSourceType SnapshotSourceType { get; set; }

    public string? SnapshotSourceReference { get; set; }

    public string? SnapshotSourceVersion { get; set; }

    public DateTime SnapshotCapturedAtUtc { get; set; } = DateTime.UtcNow;

    // ── Explicit Lifecycle Audit Fields (never auto-set for statutory decisions) ──

    public DateTime? ActivatedAtUtc { get; set; }
    public string? ActivatedBy { get; set; }

    public DateTime? ClosedAtUtc { get; set; }
    public string? ClosedBy { get; set; }
    public string? ClosureReason { get; set; }

    // ── Navigation Properties ────────────────────────────────────────────────

    public virtual ProcurementProject ProcurementProject { get; set; } = null!;
    public virtual List<BiddingActivitySchedule> BiddingActivitySchedules { get; set; } = [];
    public virtual List<PublicSupplierApplication> PublicSupplierApplications { get; set; } = [];
    public virtual List<BiddingSubmission> BiddingSubmissions { get; set; } = [];
    public virtual List<BiddingEvaluation> BiddingEvaluations { get; set; } = [];
    public virtual List<BiddingAwardRecommendation> BiddingAwardRecommendations { get; set; } = [];
    public virtual List<BiddingDocument> BiddingDocuments { get; set; } = [];
    public virtual List<BACResolution> BACResolutions { get; set; } = [];
    public virtual List<NoticeOfAward> NoticesOfAward { get; set; } = [];

    // ── Domain Factory & Invariant Guards ────────────────────────────────────

    /// <summary>
    /// Creates Round 1 for a ProcurementProject with an immutable procurement context snapshot.
    /// </summary>
    public static BiddingRound CreateRound1(
        Guid procurementProjectId,
        Guid tenantId,
        decimal snapshotAbc,
        Guid? snapshotProcurementModeId,
        string? snapshotProcurementModeName,
        Guid? snapshotFundSourceId,
        string? snapshotFundSourceName,
        string? snapshotProcurementScope,
        ProcurementProjectSourceType snapshotSourceType,
        string? snapshotSourceReference,
        string? snapshotSourceVersion,
        DateTime? capturedAtUtc = null)
    {
        if (procurementProjectId == Guid.Empty)
            throw new ArgumentException("ProcurementProjectId is required to create BiddingRound 1.", nameof(procurementProjectId));

        if (snapshotAbc < 0)
            throw new ArgumentOutOfRangeException(nameof(snapshotAbc), "SnapshotABC cannot be negative.");

        return new BiddingRound
        {
            ProcurementProjectId = procurementProjectId,
            TenantId = tenantId,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Draft,
            SnapshotABC = snapshotAbc,
            SnapshotProcurementModeId = snapshotProcurementModeId,
            SnapshotProcurementModeName = snapshotProcurementModeName,
            SnapshotFundSourceId = snapshotFundSourceId,
            SnapshotFundSourceName = snapshotFundSourceName,
            SnapshotProcurementScope = snapshotProcurementScope,
            SnapshotSourceType = snapshotSourceType,
            SnapshotSourceReference = snapshotSourceReference,
            SnapshotSourceVersion = snapshotSourceVersion,
            SnapshotCapturedAtUtc = capturedAtUtc ?? DateTime.UtcNow
        };
    }

    /// <summary>
    /// Explicitly blocks Round 2+ / rebidding creation in Phase A.1 (Baseline AD-04).
    /// Round 2+ requires Phase A.3 human-led Failure of Bidding and Mandatory Review workflows.
    /// </summary>
    public static BiddingRound CreateSubsequentRound(Guid procurementProjectId, int roundNumber)
    {
        if (roundNumber < 2)
            throw new ArgumentOutOfRangeException(nameof(roundNumber), "Subsequent round number must be 2 or greater.");

        throw new InvalidOperationException(
            $"Cannot create BiddingRound {roundNumber} for project '{procurementProjectId}': Round 2+ and rebidding are disabled until Phase A.3.");
    }

    /// <summary>
    /// Validates whether transitioning from <paramref name="from"/> to <paramref name="to"/> is permitted
    /// by the approved 5-state BiddingRound lifecycle model.
    /// Terminal states (Awarded, Failed, Cancelled) never transition further.
    /// </summary>
    public static bool IsValidTransition(BiddingRoundStatus from, BiddingRoundStatus to) =>
        (from, to) switch
        {
            (BiddingRoundStatus.Draft, BiddingRoundStatus.Active) => true,
            (BiddingRoundStatus.Draft, BiddingRoundStatus.Cancelled) => true,
            (BiddingRoundStatus.Active, BiddingRoundStatus.Awarded) => true,
            (BiddingRoundStatus.Active, BiddingRoundStatus.Failed) => true,
            (BiddingRoundStatus.Active, BiddingRoundStatus.Cancelled) => true,
            _ => false
        };

    /// <summary>
    /// Applies a validated status transition.
    /// In Phase A.1, terminal statutory outcomes (Awarded, Failed, Cancelled) are disabled by default
    /// (<paramref name="allowTerminalOutcomeTransitions"/> = false) so no statutory decision is automated.
    /// </summary>
    public void TransitionTo(
        BiddingRoundStatus target,
        string? actor,
        string? reason = null,
        bool allowTerminalOutcomeTransitions = false)
    {
        if (!IsValidTransition(Status, target))
        {
            throw new InvalidOperationException(
                $"Invalid BiddingRound status transition from '{Status}' to '{target}'.");
        }

        var isTerminal = target is BiddingRoundStatus.Awarded or BiddingRoundStatus.Failed or BiddingRoundStatus.Cancelled;
        if (isTerminal && !allowTerminalOutcomeTransitions)
        {
            throw new InvalidOperationException(
                $"BiddingRound transition to '{target}' is disabled in Phase A.1 and requires explicit Phase A.2/A.3 statutory decision workflows.");
        }

        Status = target;
        var now = DateTime.UtcNow;

        if (target == BiddingRoundStatus.Active)
        {
            ActivatedAtUtc ??= now;
            ActivatedBy ??= actor;
        }
        else if (isTerminal)
        {
            ClosedAtUtc = now;
            ClosedBy = actor;
            ClosureReason = reason;
        }
    }
}
