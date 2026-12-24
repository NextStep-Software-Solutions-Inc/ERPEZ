using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERPEZ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStoredFileMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "storage");

            migrationBuilder.CreateTable(
                name: "StoredFileMetadata",
                schema: "storage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    StorageProvider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContainerName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BlobPath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    OriginalFileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256Checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LifecycleStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AccessScope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ConfidentialityLevel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OwnerResourceType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OwnerResourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    UploadedBySub = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    PublicUploadProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    PublicUploadTokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PublicUploadTokenConsumedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PromotionStartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PromotedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CleanupClaimToken = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CleanupClaimExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoredFileMetadata", x => x.Id);
                    table.CheckConstraint("CK_StoredFileMetadata_TenantInvariant", "(\"TenantId\" IS NOT NULL) OR (\"AccessScope\" = 'GlobalTemplate') OR (\"LifecycleStatus\" = 'QuarantinedLegacy')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_StoredFileMetadata_Lifecycle_Expiry",
                schema: "storage",
                table: "StoredFileMetadata",
                columns: new[] { "LifecycleStatus", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_StoredFileMetadata_PublicUploadTokenHash",
                schema: "storage",
                table: "StoredFileMetadata",
                column: "PublicUploadTokenHash",
                filter: "\"PublicUploadTokenHash\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StoredFileMetadata_Tenant_OwnerResource",
                schema: "storage",
                table: "StoredFileMetadata",
                columns: new[] { "TenantId", "OwnerResourceType", "OwnerResourceId" });

            migrationBuilder.CreateIndex(
                name: "UX_StoredFileMetadata_Container_BlobPath_Active",
                schema: "storage",
                table: "StoredFileMetadata",
                columns: new[] { "ContainerName", "BlobPath" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StoredFileMetadata",
                schema: "storage");
        }
    }
}
