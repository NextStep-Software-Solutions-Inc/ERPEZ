namespace ERPEZ.Domain.Enums;

/// <summary>
/// Tracks the lifecycle outcome of a single BiddingRound (bidding attempt) under RA 12009.
/// Decoupled from post-NOA contract execution status (Baseline AD-09).
/// </summary>
public enum BiddingRoundStatus
{
    Draft = 0,
    Active = 1,
    Awarded = 2,
    Failed = 3,
    Cancelled = 4
}
