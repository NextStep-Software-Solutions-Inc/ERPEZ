using System.Collections.Generic;
using ERPEZ.Domain.Common;
using ERPEZ.Domain.Enums;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// Agency-level procurement committee (BAC, TWG, Secretariat, or other authorized agency body).
/// Supports multiple committees per tenant without hardcoding agency organizational structure.
/// </summary>
public class BACCommittee : TenantScopedEntity
{
    [Sieve(CanFilter = true, CanSort = true)]
    public string Name { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public string Code { get; set; } = string.Empty;

    [Sieve(CanFilter = true, CanSort = true)]
    public BACCommitteeType CommitteeType { get; set; } = BACCommitteeType.BAC;

    /// <summary>
    /// Optional extensible classification label (e.g., "Infrastructure BAC", "Goods & Services TWG", "Special BAC").
    /// </summary>
    public string? CustomClassification { get; set; }

    public string? Description { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public bool IsActive { get; set; } = true;

    // Navigation properties
    public virtual List<BACAppointment> Appointments { get; set; } = [];
}
