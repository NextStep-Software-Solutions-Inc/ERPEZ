using ERPEZ.Domain.Common;
using ERPEZ.Domain.Entities.Procurement;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// Represents a public supplier's bid application submission
/// for a specific procurement project and bidding round.
/// </summary>
public class PublicSupplierApplication : TenantScopedEntity
{
    public Guid ProcurementProjectId { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public Guid? BiddingRoundId { get; set; }

    public string CompanyName     { get; set; } = string.Empty;
    public string ContactPerson   { get; set; } = string.Empty;
    public string EmailAddress    { get; set; } = string.Empty;
    public string ContactNumber   { get; set; } = string.Empty;
    public string TinNumber       { get; set; } = string.Empty;
    public string BusinessAddress { get; set; } = string.Empty;

    /// <summary>Submitted | UnderEvaluation | Disqualified | Responsive | Passed | Failed</summary>
    public string   Status      { get; set; } = "Submitted";
    public DateTime SubmittedAt { get; set; }

    public string? Remarks { get; set; }
    public string? EvaluatedBy { get; set; }
    public DateTime? EvaluatedAt { get; set; }

    // Navigation properties
    public virtual ProcurementProject                ProcurementProject { get; set; } = null!;
    public virtual BiddingRound?                     BiddingRound       { get; set; }
    public virtual List<ApplicationUploadedDocument> UploadedDocuments  { get; set; } = [];
}