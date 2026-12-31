using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERPEZ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBiddingRoundFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingActivitySchedules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ProcurementProjects_Id_TenantId",
                schema: "procurement",
                table: "ProcurementProjects",
                columns: new[] { "Id", "TenantId" });

            migrationBuilder.CreateTable(
                name: "BiddingRounds",
                schema: "procurement",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcurementProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoundNumber = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SnapshotABC = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    SnapshotProcurementModeId = table.Column<Guid>(type: "uuid", nullable: true),
                    SnapshotProcurementModeName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    SnapshotFundSourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SnapshotFundSourceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SnapshotProcurementScope = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SnapshotSourceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SnapshotSourceReference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SnapshotSourceVersion = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SnapshotCapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ActivatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActivatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ClosureReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "text", nullable: true),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BiddingRounds", x => x.Id);
                    table.UniqueConstraint("AK_BiddingRounds_Id_TenantId_ProcurementProjectId", x => new { x.Id, x.TenantId, x.ProcurementProjectId });
                    table.CheckConstraint("CK_BiddingRounds_RoundNumber_Positive", "\"RoundNumber\" >= 1");
                    table.ForeignKey(
                        name: "FK_BiddingRounds_ProcurementProjects_ProcurementProjectId_Tena~",
                        columns: x => new { x.ProcurementProjectId, x.TenantId },
                        principalSchema: "procurement",
                        principalTable: "ProcurementProjects",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingActivitySchedules_BiddingRoundId_TenantId_Procuremen~",
                schema: "procurement",
                table: "BiddingActivitySchedules",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingActivitySchedules_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingActivitySchedules",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingRounds_ProcurementProjectId_TenantId",
                schema: "procurement",
                table: "BiddingRounds",
                columns: new[] { "ProcurementProjectId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingRounds_TenantId_Id",
                schema: "procurement",
                table: "BiddingRounds",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_BiddingRounds_Tenant_Project_RoundNumber",
                schema: "procurement",
                table: "BiddingRounds",
                columns: new[] { "TenantId", "ProcurementProjectId", "RoundNumber" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "UX_BiddingRounds_Tenant_Project_SingleOpenRound",
                schema: "procurement",
                table: "BiddingRounds",
                columns: new[] { "TenantId", "ProcurementProjectId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"Status\" IN ('Draft', 'Active')");

            migrationBuilder.AddForeignKey(
                name: "FK_BiddingActivitySchedules_BiddingRounds_BiddingRoundId_Tenan~",
                schema: "procurement",
                table: "BiddingActivitySchedules",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            // Phase A.1.2: Conservative, idempotent legacy Round 1 backfill.
            // - Preserves both ConsolidatedPR and APPItem source paths.
            // - Backfills ONLY non-deleted projects with a non-empty TenantId and an existing non-deleted source record.
            // - Does NOT fabricate missing historical values (NULL remains NULL if absent on the source).
            // - Uses deterministic UUID v5-style hash (md5 -> uuid) so repeated execution is idempotent.
            migrationBuilder.Sql(@"
INSERT INTO procurement.""BiddingRounds"" (
    ""Id"",
    ""ProcurementProjectId"",
    ""RoundNumber"",
    ""Status"",
    ""SnapshotABC"",
    ""SnapshotProcurementModeId"",
    ""SnapshotProcurementModeName"",
    ""SnapshotFundSourceId"",
    ""SnapshotFundSourceName"",
    ""SnapshotProcurementScope"",
    ""SnapshotSourceType"",
    ""SnapshotSourceReference"",
    ""SnapshotSourceVersion"",
    ""SnapshotCapturedAtUtc"",
    ""ActivatedAtUtc"",
    ""ActivatedBy"",
    ""ClosedAtUtc"",
    ""ClosedBy"",
    ""ClosureReason"",
    ""CreatedAt"",
    ""CreatedBy"",
    ""UpdatedAt"",
    ""UpdatedBy"",
    ""IsDeleted"",
    ""DeletedAt"",
    ""DeletedBy"",
    ""TenantId""
)
SELECT
    md5('erpez:bidding-round-1:' || p.""Id""::text)::uuid AS ""Id"",
    p.""Id"" AS ""ProcurementProjectId"",
    1 AS ""RoundNumber"",
    CASE
        WHEN EXISTS (
            SELECT 1 FROM procurement.""BiddingActivitySchedules"" s
            WHERE s.""ProcurementProjectId"" = p.""Id""
              AND s.""TenantId"" = p.""TenantId""
              AND NOT s.""IsDeleted""
              AND LOWER(COALESCE(s.""ScheduleStatus"", '')) IN ('confirmed', 'locked')
        )
        OR EXISTS (
            SELECT 1
            FROM procurement.""BidOpeningRecords"" bo
            JOIN procurement.""BiddingActivitySchedules"" s ON s.""Id"" = bo.""BiddingActivityScheduleId""
            WHERE s.""ProcurementProjectId"" = p.""Id""
              AND s.""TenantId"" = p.""TenantId""
              AND NOT bo.""IsDeleted""
        )
        OR p.""Status"" IN ('Posted', 'Open', 'ClosingSoon', 'Closed', 'Active', 'Published', 'ROUTED_TO_PORTAL')
        THEN 'Active'
        ELSE 'Draft'
    END AS ""Status"",
    p.""ABC"" AS ""SnapshotABC"",
    p.""ProcurementModeId"" AS ""SnapshotProcurementModeId"",
    LEFT(pm.""Name"", 150) AS ""SnapshotProcurementModeName"",
    CASE WHEN p.""SourceType"" = 'APPItem' THEN ai.""FundSourceId"" ELSE NULL END AS ""SnapshotFundSourceId"",
    CASE WHEN p.""SourceType"" = 'APPItem' THEN LEFT(fs.""Name"", 200) ELSE NULL END AS ""SnapshotFundSourceName"",
    LEFT(COALESCE(
        NULLIF(BTRIM(p.""ScopeOfWork""), ''),
        NULLIF(BTRIM(cpr.""Purpose""), ''),
        NULLIF(BTRIM(ai.""GeneralDescription""), ''),
        p.""Title""
    ), 1000) AS ""SnapshotProcurementScope"",
    p.""SourceType"" AS ""SnapshotSourceType"",
    LEFT(CASE
        WHEN p.""SourceType"" = 'ConsolidatedPR' THEN cpr.""CPRNumber""
        WHEN p.""SourceType"" = 'APPItem' THEN app.""APPNumber""
        ELSE NULL
    END, 200) AS ""SnapshotSourceReference"",
    LEFT(CASE
        WHEN p.""SourceType"" = 'ConsolidatedPR'
            THEN to_char(COALESCE(cpr.""UpdatedAt"", cpr.""CreatedAt"") AT TIME ZONE 'UTC', 'YYYY-MM-DD""T""HH24:MI:SS""Z""')
        WHEN p.""SourceType"" = 'APPItem' AND app.""VersionNumber"" IS NOT NULL
            THEN 'v' || app.""VersionNumber""::text
        WHEN p.""SourceType"" = 'APPItem'
            THEN to_char(COALESCE(app.""UpdatedAt"", app.""CreatedAt"") AT TIME ZONE 'UTC', 'YYYY-MM-DD""T""HH24:MI:SS""Z""')
        ELSE NULL
    END, 100) AS ""SnapshotSourceVersion"",
    COALESCE(p.""CreatedAt"", NOW() AT TIME ZONE 'UTC') AS ""SnapshotCapturedAtUtc"",
    CASE
        WHEN p.""Status"" IN ('Posted', 'Open', 'ClosingSoon', 'Closed', 'Active', 'Published', 'ROUTED_TO_PORTAL')
        THEN COALESCE(p.""UpdatedAt"", p.""CreatedAt"")
        ELSE NULL
    END AS ""ActivatedAtUtc"",
    CASE
        WHEN p.""Status"" IN ('Posted', 'Open', 'ClosingSoon', 'Closed', 'Active', 'Published', 'ROUTED_TO_PORTAL')
        THEN 'migration:AddBiddingRoundFoundation'
        ELSE NULL
    END AS ""ActivatedBy"",
    NULL AS ""ClosedAtUtc"",
    NULL AS ""ClosedBy"",
    NULL AS ""ClosureReason"",
    COALESCE(p.""CreatedAt"", NOW() AT TIME ZONE 'UTC') AS ""CreatedAt"",
    'migration:AddBiddingRoundFoundation' AS ""CreatedBy"",
    NULL AS ""UpdatedAt"",
    NULL AS ""UpdatedBy"",
    false AS ""IsDeleted"",
    NULL AS ""DeletedAt"",
    NULL AS ""DeletedBy"",
    p.""TenantId"" AS ""TenantId""
FROM procurement.""ProcurementProjects"" p
LEFT JOIN procurement.""ConsolidatedPRs"" cpr
    ON p.""SourceType"" = 'ConsolidatedPR'
   AND cpr.""Id"" = p.""ConsolidatedPRId""
   AND cpr.""TenantId"" = p.""TenantId""
   AND NOT cpr.""IsDeleted""
LEFT JOIN planning.""APPItems"" ai
    ON p.""SourceType"" = 'APPItem'
   AND ai.""Id"" = p.""APPItemId""
   AND ai.""TenantId"" = p.""TenantId""
   AND NOT ai.""IsDeleted""
LEFT JOIN planning.""APPs"" app
    ON ai.""APPId"" = app.""Id""
   AND app.""TenantId"" = p.""TenantId""
   AND NOT app.""IsDeleted""
LEFT JOIN planning.""ProcurementModes"" pm
    ON pm.""Id"" = p.""ProcurementModeId""
   AND NOT pm.""IsDeleted""
LEFT JOIN planning.""FundSources"" fs
    ON fs.""Id"" = ai.""FundSourceId""
   AND NOT fs.""IsDeleted""
WHERE NOT p.""IsDeleted""
  AND p.""TenantId"" <> '00000000-0000-0000-0000-000000000000'::uuid
  AND (
      (p.""SourceType"" = 'ConsolidatedPR' AND cpr.""Id"" IS NOT NULL)
      OR
      (p.""SourceType"" = 'APPItem' AND ai.""Id"" IS NOT NULL AND app.""Id"" IS NOT NULL)
  )
  AND NOT EXISTS (
      SELECT 1
      FROM procurement.""BiddingRounds"" r
      WHERE r.""ProcurementProjectId"" = p.""Id""
        AND r.""TenantId"" = p.""TenantId""
        AND r.""RoundNumber"" = 1
        AND NOT r.""IsDeleted""
  );

UPDATE procurement.""BiddingActivitySchedules"" s
SET ""BiddingRoundId"" = r.""Id""
FROM procurement.""BiddingRounds"" r
WHERE s.""ProcurementProjectId"" = r.""ProcurementProjectId""
  AND s.""TenantId"" = r.""TenantId""
  AND r.""RoundNumber"" = 1
  AND NOT r.""IsDeleted""
  AND NOT s.""IsDeleted""
  AND s.""BiddingRoundId"" IS NULL;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Phase A.1.2: Guarded rollback — block destructive rollback if Round 2+ data exists.
            migrationBuilder.Sql(@"
DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM procurement.""BiddingRounds""
        WHERE ""RoundNumber"" > 1
          AND NOT ""IsDeleted""
    ) THEN
        RAISE EXCEPTION 'Cannot roll back AddBiddingRoundFoundation while active Round 2+ BiddingRounds exist.';
    END IF;
END $$;

UPDATE procurement.""BiddingActivitySchedules""
SET ""BiddingRoundId"" = NULL
WHERE ""BiddingRoundId"" IS NOT NULL;
");

            migrationBuilder.DropForeignKey(
                name: "FK_BiddingActivitySchedules_BiddingRounds_BiddingRoundId_Tenan~",
                schema: "procurement",
                table: "BiddingActivitySchedules");

            migrationBuilder.DropTable(
                name: "BiddingRounds",
                schema: "procurement");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_ProcurementProjects_Id_TenantId",
                schema: "procurement",
                table: "ProcurementProjects");

            migrationBuilder.DropIndex(
                name: "IX_BiddingActivitySchedules_BiddingRoundId_TenantId_Procuremen~",
                schema: "procurement",
                table: "BiddingActivitySchedules");

            migrationBuilder.DropIndex(
                name: "IX_BiddingActivitySchedules_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingActivitySchedules");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingActivitySchedules");
        }
    }
}
