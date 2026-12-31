using ERPEZ.Domain.Entities.Procurement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ERPEZ.Infrastructure.Persistence.Configurations.Procurement;

public sealed class BiddingRoundConfiguration : IEntityTypeConfiguration<BiddingRound>
{
    public void Configure(EntityTypeBuilder<BiddingRound> builder)
    {
        builder.ToTable("BiddingRounds", "procurement", t =>
        {
            t.HasCheckConstraint(
                "CK_BiddingRounds_RoundNumber_Positive",
                "\"RoundNumber\" >= 1");
        });

        builder.HasKey(r => r.Id);

        // Npgsql canonical shadow xmin row-version mapping: uses PostgreSQL's built-in xmin
        // system column as an optimistic concurrency token WITHOUT creating a physical xmin column.
        builder.Property<uint>("xmin")
            .IsRowVersion();

        // Composite alternate key for tenant- and project-safe child foreign keys (e.g., BiddingActivitySchedules).
        builder.HasAlternateKey(r => new { r.Id, r.TenantId, r.ProcurementProjectId })
            .HasName("AK_BiddingRounds_Id_TenantId_ProcurementProjectId");

        // Composite tenant-safe FK to ProcurementProject(Id, TenantId) — prevents cross-tenant round attachment.
        builder.HasOne(r => r.ProcurementProject)
            .WithMany(p => p.BiddingRounds)
            .HasForeignKey(r => new { r.ProcurementProjectId, r.TenantId })
            .HasPrincipalKey(p => new { p.Id, p.TenantId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(r => r.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(r => r.SnapshotSourceType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(r => r.SnapshotABC)
            .HasPrecision(18, 2);

        builder.Property(r => r.SnapshotProcurementModeName)
            .HasMaxLength(150);

        builder.Property(r => r.SnapshotFundSourceName)
            .HasMaxLength(200);

        builder.Property(r => r.SnapshotProcurementScope)
            .HasMaxLength(1000);

        builder.Property(r => r.SnapshotSourceReference)
            .HasMaxLength(200);

        builder.Property(r => r.SnapshotSourceVersion)
            .HasMaxLength(100);

        builder.Property(r => r.ActivatedBy)
            .HasMaxLength(200);

        builder.Property(r => r.ClosedBy)
            .HasMaxLength(200);

        builder.Property(r => r.ClosureReason)
            .HasMaxLength(1000);

        // Unique round number per project within a tenant (ignoring soft-deleted records).
        builder.HasIndex(r => new { r.TenantId, r.ProcurementProjectId, r.RoundNumber })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_BiddingRounds_Tenant_Project_RoundNumber");

        // At most one open (Draft or Active) bidding round per project at any time.
        builder.HasIndex(r => new { r.TenantId, r.ProcurementProjectId })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false AND \"Status\" IN ('Draft', 'Active')")
            .HasDatabaseName("UX_BiddingRounds_Tenant_Project_SingleOpenRound");
    }
}
