using System;
using ERPEZ.Domain.Common;
using Sieve.Attributes;

namespace ERPEZ.Domain.Entities.Procurement;

/// <summary>
/// Links an existing BACAppointment (standing or project-specific) to one or more ProcurementProjects
/// without requiring duplicate appointments per project.
/// </summary>
public class BACProjectAssignment : TenantScopedEntity
{
    [Sieve(CanFilter = true, CanSort = true)]
    public Guid BACAppointmentId { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public Guid ProcurementProjectId { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public DateOnly EffectiveFrom { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public DateOnly? EffectiveTo { get; set; }

    public string? Remarks { get; set; }

    [Sieve(CanFilter = true, CanSort = true)]
    public bool IsActive { get; set; } = true;

    // Navigation properties
    public virtual BACAppointment Appointment { get; set; } = null!;
    public virtual ProcurementProject ProcurementProject { get; set; } = null!;

    public bool IsEffectiveOn(DateOnly asOfDate)
    {
        if (IsDeleted || !IsActive)
            return false;

        if (asOfDate < EffectiveFrom)
            return false;

        if (EffectiveTo.HasValue && asOfDate > EffectiveTo.Value)
            return false;

        return true;
    }
}
