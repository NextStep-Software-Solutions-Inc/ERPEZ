using ERPEZ.Domain.Entities.Procurement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ERPEZ.Infrastructure.Persistence.Configurations.Procurement;

public sealed class BACCommitteeConfiguration : IEntityTypeConfiguration<BACCommittee>
{
    public void Configure(EntityTypeBuilder<BACCommittee> builder)
    {
        builder.ToTable("BACCommittees", "procurement");
        builder.HasKey(c => c.Id);

        // Npgsql shadow xmin optimistic concurrency (zero physical xmin column).
        builder.Property<uint>("xmin").IsRowVersion();

        // Composite alternate key for tenant-safe child FKs.
        builder.HasAlternateKey(c => new { c.Id, c.TenantId })
            .HasName("AK_BACCommittees_Id_TenantId");

        builder.Property(c => c.Name).HasMaxLength(200).IsRequired();
        builder.Property(c => c.Code).HasMaxLength(64).IsRequired();
        builder.Property(c => c.CommitteeType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(c => c.CustomClassification).HasMaxLength(150);
        builder.Property(c => c.Description).HasMaxLength(1000);

        builder.HasIndex(c => new { c.TenantId, c.Code })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_BACCommittees_Tenant_Code_Active");
    }
}

public sealed class BACAppointmentConfiguration : IEntityTypeConfiguration<BACAppointment>
{
    public void Configure(EntityTypeBuilder<BACAppointment> builder)
    {
        builder.ToTable("BACAppointments", "procurement", t =>
        {
            t.HasCheckConstraint(
                "CK_BACAppointments_EffectiveDates",
                "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" >= \"EffectiveFrom\"");
            t.HasCheckConstraint(
                "CK_BACAppointments_NoSelfSupersession",
                "\"SupersedesAppointmentId\" IS NULL OR \"SupersedesAppointmentId\" <> \"Id\"");
        });

        builder.HasKey(a => a.Id);

        // Npgsql shadow xmin optimistic concurrency (zero physical xmin column).
        builder.Property<uint>("xmin").IsRowVersion();

        // Composite alternate key for tenant-safe child FKs (BACProjectAssignments & supersession self-FK).
        builder.HasAlternateKey(a => new { a.Id, a.TenantId })
            .HasName("AK_BACAppointments_Id_TenantId");

        // Composite tenant-safe FK to BACCommittee(Id, TenantId).
        builder.HasOne(a => a.Committee)
            .WithMany(c => c.Appointments)
            .HasForeignKey(a => new { a.BACCommitteeId, a.TenantId })
            .HasPrincipalKey(c => new { c.Id, c.TenantId })
            .OnDelete(DeleteBehavior.Restrict);

        // Nullable ERP user account link — deleting/deactivating a User NEVER deletes the official appointment.
        builder.HasOne(a => a.User)
            .WithMany()
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        // Explicit supersession chain (same-tenant composite FK).
        builder.HasOne(a => a.SupersedesAppointment)
            .WithMany(a => a.SupersededByAppointments)
            .HasForeignKey(a => new { a.SupersedesAppointmentId, a.TenantId })
            .HasPrincipalKey(a => new { a.Id, a.TenantId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(a => a.OfficialName).HasMaxLength(200).IsRequired();
        builder.Property(a => a.OfficialPosition).HasMaxLength(200);
        builder.Property(a => a.OfficeOrUnitName).HasMaxLength(200);
        builder.Property(a => a.AppointmentRole).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(a => a.CustomRoleLabel).HasMaxLength(150);
        builder.Property(a => a.Scope).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(a => a.AppointmentOrderNumber).HasMaxLength(120).IsRequired();
        builder.Property(a => a.AppointingAuthority).HasMaxLength(200).IsRequired();
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(a => a.AccountLinkedBy).HasMaxLength(200);
        builder.Property(a => a.AccountUnlinkedBy).HasMaxLength(200);
        builder.Property(a => a.ActivatedBy).HasMaxLength(200);
        builder.Property(a => a.SupersededBy).HasMaxLength(200);
        builder.Property(a => a.SupersessionReason).HasMaxLength(1000);
        builder.Property(a => a.RevocationOrderNumber).HasMaxLength(120);
        builder.Property(a => a.RevokedBy).HasMaxLength(200);
        builder.Property(a => a.RevocationReason).HasMaxLength(1000);

        // Query indexes only — deliberately NO restrictive uniqueness on role or user per B0.2 safeguards.
        builder.HasIndex(a => new { a.TenantId, a.BACCommitteeId, a.Status })
            .HasDatabaseName("IX_BACAppointments_Tenant_Committee_Status");

        builder.HasIndex(a => new { a.TenantId, a.UserId, a.Status })
            .HasDatabaseName("IX_BACAppointments_Tenant_User_Status");
    }
}

public sealed class BACProjectAssignmentConfiguration : IEntityTypeConfiguration<BACProjectAssignment>
{
    public void Configure(EntityTypeBuilder<BACProjectAssignment> builder)
    {
        builder.ToTable("BACProjectAssignments", "procurement", t =>
        {
            t.HasCheckConstraint(
                "CK_BACProjectAssignments_EffectiveDates",
                "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" >= \"EffectiveFrom\"");
        });

        builder.HasKey(pa => pa.Id);

        // Npgsql shadow xmin optimistic concurrency (zero physical xmin column).
        builder.Property<uint>("xmin").IsRowVersion();

        // Composite tenant-safe FK to BACAppointment(Id, TenantId).
        builder.HasOne(pa => pa.Appointment)
            .WithMany(a => a.ProjectAssignments)
            .HasForeignKey(pa => new { pa.BACAppointmentId, pa.TenantId })
            .HasPrincipalKey(a => new { a.Id, a.TenantId })
            .OnDelete(DeleteBehavior.Restrict);

        // Composite tenant-safe FK to ProcurementProject(Id, TenantId).
        builder.HasOne(pa => pa.ProcurementProject)
            .WithMany()
            .HasForeignKey(pa => new { pa.ProcurementProjectId, pa.TenantId })
            .HasPrincipalKey(p => new { p.Id, p.TenantId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(pa => pa.Remarks).HasMaxLength(1000);

        builder.HasIndex(pa => new { pa.TenantId, pa.ProcurementProjectId, pa.BACAppointmentId })
            .HasDatabaseName("IX_BACProjectAssignments_Tenant_Project_Appointment");

        builder.HasIndex(pa => new { pa.TenantId, pa.BACAppointmentId, pa.ProcurementProjectId })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false AND \"IsActive\" = true")
            .HasDatabaseName("UX_BACProjectAssignments_Tenant_Appointment_Project_Active");
    }
}
