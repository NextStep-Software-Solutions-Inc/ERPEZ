using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;

namespace ERPEZ.Application.Interfaces.Services;

/// <summary>
/// Stage-aware BiddingRound lifecycle requirements enforced independently of workflow-stage rules.
/// </summary>
public enum BiddingRoundStageRequirement
{
    /// <summary>Any non-deleted round status (Draft, Active, Failed, Awarded, Cancelled).</summary>
    ReadOnly,

    /// <summary>Pre-bidding schedule creation/regeneration (Draft only).</summary>
    DraftOnly,

    /// <summary>Schedule milestone editing prior to schedule lock (Draft or Active).</summary>
    DraftOrActive,

    /// <summary>Live competitive bidding execution: portal publication, submissions, opening, evaluation, post-qual, award recommendation (Active only).</summary>
    ActiveOnly
}

/// <summary>
/// Centralized, stage-aware BiddingRound context resolver and validator.
/// Implements temporary Option B single-round compatibility (to be removed in Phase A.3.2):
/// when BiddingRoundId is omitted, permits resolution ONLY when exactly one Round 1 exists;
/// fails closed when multiple rounds exist and never silently selects an active or latest round.
/// </summary>
public interface IBiddingRoundContextValidator
{
    Task<BiddingRound> ResolveAndValidateAsync(
        Guid projectId,
        Guid? biddingRoundId,
        BiddingRoundStageRequirement stageRequirement,
        CancellationToken cancellationToken = default);

    Task<BiddingRound> ResolveForPublicPortalAsync(
        Guid projectId,
        Guid? biddingRoundId,
        CancellationToken cancellationToken = default);

    bool IsCompetitiveBiddingMode(string? procurementModeName);

    bool IsPostAwardSystemRole(ProcurementActivitySystemRole? systemRole);
}
