using ERPEZ.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ERPEZ.Infrastructure.Persistence.Configurations.Storage;

public sealed class StoredFileMetadataConfiguration : IEntityTypeConfiguration<StoredFileMetadata>
{
    public void Configure(EntityTypeBuilder<StoredFileMetadata> builder)
    {
        builder.ToTable("StoredFileMetadata", "storage", t =>
        {
            t.HasCheckConstraint(
                "CK_StoredFileMetadata_TenantInvariant",
                "(\"TenantId\" IS NOT NULL) OR (\"AccessScope\" = 'GlobalTemplate') OR (\"LifecycleStatus\" = 'QuarantinedLegacy')");
        });

        builder.HasKey(x => x.Id);

        // Npgsql canonical shadow xmin row-version mapping: uses PostgreSQL's built-in xmin system column
        // as an optimistic concurrency token WITHOUT creating a physical xmin column in CREATE TABLE.
        builder.Property<uint>("xmin")
            .IsRowVersion();

        builder.Property(x => x.StorageProvider)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.ContainerName)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.BlobPath)
            .HasMaxLength(512)
            .IsRequired();

        builder.Property(x => x.OriginalFileName)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.ContentType)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.Sha256Checksum)
            .HasMaxLength(64);

        builder.Property(x => x.LifecycleStatus)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.AccessScope)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.ConfidentialityLevel)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.OwnerResourceType)
            .HasMaxLength(64);

        builder.Property(x => x.UploadedBySub)
            .HasMaxLength(128);

        builder.Property(x => x.PublicUploadTokenHash)
            .HasMaxLength(64);

        builder.Property(x => x.CleanupClaimToken)
            .HasMaxLength(64);

        builder.HasIndex(x => new { x.ContainerName, x.BlobPath })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_StoredFileMetadata_Container_BlobPath_Active");

        builder.HasIndex(x => new { x.TenantId, x.OwnerResourceType, x.OwnerResourceId })
            .HasDatabaseName("IX_StoredFileMetadata_Tenant_OwnerResource");

        builder.HasIndex(x => new { x.LifecycleStatus, x.ExpiresAtUtc })
            .HasDatabaseName("IX_StoredFileMetadata_Lifecycle_Expiry");

        builder.HasIndex(x => x.PublicUploadTokenHash)
            .HasFilter("\"PublicUploadTokenHash\" IS NOT NULL")
            .HasDatabaseName("IX_StoredFileMetadata_PublicUploadTokenHash");
    }
}
