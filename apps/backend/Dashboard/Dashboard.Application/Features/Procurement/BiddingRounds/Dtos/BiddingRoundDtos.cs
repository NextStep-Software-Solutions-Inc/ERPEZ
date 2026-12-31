using System;
using ERPEZ.Domain.Enums;

namespace ERPEZ.Application.Features.Procurement.BiddingRounds.Dtos;

public record BiddingRoundSummaryDto
{
    public Guid Id { get; init; }
    public Guid ProcurementProjectId { get; init; }
    public int RoundNumber { get; init; }
    public BiddingRoundStatus Status { get; init; }
    public string StatusName { get; init; } = string.Empty;
    public decimal SnapshotABC { get; init; }
    public Guid? SnapshotProcurementModeId { get; init; }
    public string? SnapshotProcurementModeName { get; init; }
    public DateTime SnapshotCapturedAtUtc { get; init; }
    public DateTime? ActivatedAtUtc { get; init; }
    public string? ActivatedBy { get; init; }
    public DateTime? ClosedAtUtc { get; init; }
    public string? ClosedBy { get; init; }
    public string? ClosureReason { get; init; }
}

public record BiddingRoundDetailDto : BiddingRoundSummaryDto
{
    public Guid? SnapshotFundSourceId { get; init; }
    public string? SnapshotFundSourceName { get; init; }
    public string? SnapshotProcurementScope { get; init; }
    public ProcurementProjectSourceType SnapshotSourceType { get; init; }
    public string? SnapshotSourceReference { get; init; }
    public string? SnapshotSourceVersion { get; init; }
    public int SubmissionCount { get; init; }
    public bool HasEvaluation { get; init; }
    public bool HasAwardRecommendation { get; init; }
}
