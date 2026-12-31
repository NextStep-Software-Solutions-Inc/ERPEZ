using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERPEZ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBiddingRoundScopingAndIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PublicSupplierApplications_ProjectId_TinNumber",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_BiddingSubmissions_TenantId_ProcurementProjectId_SupplierId",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropIndex(
                name: "IX_BiddingEvaluations_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropIndex(
                name: "IX_BiddingDocument_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "IX_BiddingAwardRecommendations_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            // Phase 1: Add all new columns as nullable first so existing rows can be backfilled safely
            // before NOT NULL constraints, filtered unique indexes, and composite foreign keys are applied.
            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "PublicSupplierApplications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "procurement",
                table: "PublicSupplierApplications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "NoticeOfAwards",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingSubmissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingEvaluations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingDocument",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BACResolutions",
                type: "uuid",
                nullable: true);

            // Phase 2: Controlled, verified Round 1 & TenantId backfill (preserves SVP, NULL-mode, and unlinked records).
            migrationBuilder.Sql("""
                -- 2a. Backfill PublicSupplierApplications.TenantId from parent ProcurementProject (all rows).
                UPDATE procurement."PublicSupplierApplications" a
                SET "TenantId" = p."TenantId"
                FROM procurement."ProcurementProjects" p
                WHERE a."ProcurementProjectId" = p."Id"
                  AND a."TenantId" IS NULL;

                -- 2b. Backfill PublicSupplierApplications.BiddingRoundId ONLY for explicit competitive-mode projects with Round 1.
                -- Non-competitive (SVP/Shopping/etc.) and NULL-mode projects (e.g. PR-2031-0001) remain BiddingRoundId = NULL.
                UPDATE procurement."PublicSupplierApplications" a
                SET "BiddingRoundId" = br."Id"
                FROM procurement."ProcurementProjects" p
                JOIN planning."ProcurementModes" pm ON pm."Id" = p."ProcurementModeId"
                JOIN procurement."BiddingRounds" br
                  ON br."ProcurementProjectId" = p."Id"
                 AND br."TenantId" = p."TenantId"
                 AND br."RoundNumber" = 1
                 AND NOT br."IsDeleted"
                WHERE a."ProcurementProjectId" = p."Id"
                  AND a."BiddingRoundId" IS NULL
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%small value%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%shopping%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%direct contracting%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%direct acquisition%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%negotiated%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%emergency%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%repeat order%'
                  AND (
                      LOWER(TRIM(pm."Name")) LIKE '%public bidding%'
                      OR LOWER(TRIM(pm."Name")) LIKE '%competitive%'
                      OR LOWER(TRIM(pm."Name")) LIKE '%bidding%'
                  );

                -- 2c. Backfill BiddingSubmissions, BiddingEvaluations, and BiddingAwardRecommendations to matching Round 1.
                UPDATE procurement."BiddingSubmissions" t
                SET "BiddingRoundId" = br."Id"
                FROM procurement."BiddingRounds" br
                WHERE t."ProcurementProjectId" = br."ProcurementProjectId"
                  AND t."TenantId" = br."TenantId"
                  AND br."RoundNumber" = 1
                  AND NOT br."IsDeleted"
                  AND t."BiddingRoundId" IS NULL;

                UPDATE procurement."BiddingEvaluations" t
                SET "BiddingRoundId" = br."Id"
                FROM procurement."BiddingRounds" br
                WHERE t."ProcurementProjectId" = br."ProcurementProjectId"
                  AND t."TenantId" = br."TenantId"
                  AND br."RoundNumber" = 1
                  AND NOT br."IsDeleted"
                  AND t."BiddingRoundId" IS NULL;

                UPDATE procurement."BiddingAwardRecommendations" t
                SET "BiddingRoundId" = br."Id"
                FROM procurement."BiddingRounds" br
                WHERE t."ProcurementProjectId" = br."ProcurementProjectId"
                  AND t."TenantId" = br."TenantId"
                  AND br."RoundNumber" = 1
                  AND NOT br."IsDeleted"
                  AND t."BiddingRoundId" IS NULL;

                -- 2d. Backfill BiddingDocument.BiddingRoundId ONLY for explicit competitive-mode projects with Round 1.
                -- Non-competitive / SVP documents remain BiddingRoundId = NULL.
                UPDATE procurement."BiddingDocument" d
                SET "BiddingRoundId" = br."Id"
                FROM procurement."ProcurementProjects" p
                JOIN planning."ProcurementModes" pm ON pm."Id" = p."ProcurementModeId"
                JOIN procurement."BiddingRounds" br
                  ON br."ProcurementProjectId" = p."Id"
                 AND br."TenantId" = p."TenantId"
                 AND br."RoundNumber" = 1
                 AND NOT br."IsDeleted"
                WHERE d."ProcurementProjectId" = p."Id"
                  AND d."TenantId" = p."TenantId"
                  AND d."BiddingRoundId" IS NULL
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%small value%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%shopping%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%direct contracting%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%direct acquisition%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%negotiated%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%emergency%'
                  AND LOWER(TRIM(pm."Name")) NOT LIKE '%repeat order%'
                  AND (
                      LOWER(TRIM(pm."Name")) LIKE '%public bidding%'
                      OR LOWER(TRIM(pm."Name")) LIKE '%competitive%'
                      OR LOWER(TRIM(pm."Name")) LIKE '%bidding%'
                  );

                -- 2e. Backfill BACResolutions and NoticeOfAwards strictly via explicit award-recommendation chains only.
                UPDATE procurement."BACResolutions" r
                SET "BiddingRoundId" = bar."BiddingRoundId"
                FROM procurement."BiddingAwardRecommendations" bar
                WHERE r."BiddingAwardRecommendationId" = bar."Id"
                  AND r."TenantId" = bar."TenantId"
                  AND r."ProcurementProjectId" = bar."ProcurementProjectId"
                  AND bar."BiddingRoundId" IS NOT NULL
                  AND r."BiddingRoundId" IS NULL;

                UPDATE procurement."NoticeOfAwards" n
                SET "BiddingRoundId" = r."BiddingRoundId"
                FROM procurement."BACResolutions" r
                WHERE n."BACResolutionId" = r."Id"
                  AND n."TenantId" = r."TenantId"
                  AND n."ProcurementProjectId" = r."ProcurementProjectId"
                  AND r."BiddingRoundId" IS NOT NULL
                  AND n."BiddingRoundId" IS NULL;

                -- 2f. Decision 3: Pre-flight BidOpeningRecords guard + normalize post-award schedules (SystemRole 6, 7, 8) to NULL.
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM procurement."BidOpeningRecords" bor
                        JOIN procurement."BiddingActivitySchedules" bas ON bas."Id" = bor."BiddingActivityScheduleId"
                        JOIN planning."ProcurementActivityTypes" pat ON pat."Id" = bas."ProcurementActivityTypeId"
                        WHERE pat."SystemRole" IN (6, 7, 8)
                    ) THEN
                        RAISE EXCEPTION 'Phase A.2.2 aborted: BidOpeningRecords reference a post-award BiddingActivitySchedule (SystemRole 6/7/8).';
                    END IF;
                END $$;

                UPDATE procurement."BiddingActivitySchedules" bas
                SET "BiddingRoundId" = NULL
                FROM planning."ProcurementActivityTypes" pat
                WHERE bas."ProcurementActivityTypeId" = pat."Id"
                  AND pat."SystemRole" IN (6, 7, 8)
                  AND bas."BiddingRoundId" IS NOT NULL;

                -- 2g. Pre-constraint defensive assertions before tightening NOT NULL.
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM procurement."PublicSupplierApplications"
                        WHERE "TenantId" IS NULL
                           OR "TenantId" = '00000000-0000-0000-0000-000000000000'
                    ) THEN
                        RAISE EXCEPTION 'Phase A.2.2 aborted: PublicSupplierApplications has NULL or empty TenantId after backfill.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM procurement."BiddingSubmissions" WHERE "BiddingRoundId" IS NULL) THEN
                        RAISE EXCEPTION 'Phase A.2.2 aborted: BiddingSubmissions has NULL BiddingRoundId after backfill.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM procurement."BiddingEvaluations" WHERE "BiddingRoundId" IS NULL) THEN
                        RAISE EXCEPTION 'Phase A.2.2 aborted: BiddingEvaluations has NULL BiddingRoundId after backfill.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM procurement."BiddingAwardRecommendations" WHERE "BiddingRoundId" IS NULL) THEN
                        RAISE EXCEPTION 'Phase A.2.2 aborted: BiddingAwardRecommendations has NULL BiddingRoundId after backfill.';
                    END IF;
                END $$;
                """);

            // Phase 3: Tighten required columns to NOT NULL before creating indexes and composite foreign keys.
            migrationBuilder.AlterColumn<Guid>(
                name: "TenantId",
                schema: "procurement",
                table: "PublicSupplierApplications",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingSubmissions",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingEvaluations",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PublicSupplierApplications_BiddingRoundId_TenantId_Procurem~",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicSupplierApplications_ProcurementProjectId",
                schema: "procurement",
                table: "PublicSupplierApplications",
                column: "ProcurementProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicSupplierApplications_Tenant_Project_Round",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicSupplierApplications_TenantId_Id",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_PublicSupplierApplications_Tenant_Project_TinNumber_NoRound",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "TenantId", "ProcurementProjectId", "TinNumber" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"BiddingRoundId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PublicSupplierApplications_Tenant_Round_TinNumber",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "TenantId", "BiddingRoundId", "TinNumber" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"BiddingRoundId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NoticeOfAwards_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "NoticeOfAwards",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeOfAwards_Tenant_Project_Round",
                schema: "procurement",
                table: "NoticeOfAwards",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingSubmissions_BiddingRoundId_TenantId_ProcurementProje~",
                schema: "procurement",
                table: "BiddingSubmissions",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingSubmissions_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingSubmissions",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "UX_BiddingSubmissions_Tenant_Round_Supplier",
                schema: "procurement",
                table: "BiddingSubmissions",
                columns: new[] { "TenantId", "BiddingRoundId", "SupplierId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_BiddingEvaluations_BiddingRoundId_TenantId_ProcurementProje~",
                schema: "procurement",
                table: "BiddingEvaluations",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingEvaluations_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingEvaluations",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "UX_BiddingEvaluations_Tenant_Round",
                schema: "procurement",
                table: "BiddingEvaluations",
                columns: new[] { "TenantId", "BiddingRoundId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_BiddingDocument_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingDocument_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument",
                column: "ProcurementProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_BiddingDocument_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingDocument",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "UX_BiddingDocument_Tenant_Project_NoRound",
                schema: "procurement",
                table: "BiddingDocument",
                columns: new[] { "TenantId", "ProcurementProjectId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"BiddingRoundId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_BiddingDocument_Tenant_Round",
                schema: "procurement",
                table: "BiddingDocument",
                columns: new[] { "TenantId", "BiddingRoundId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"BiddingRoundId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BiddingAwardRecommendations_BiddingRoundId_TenantId_Procure~",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BiddingAwardRecommendations_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.CreateIndex(
                name: "UX_BiddingAwardRecommendations_Tenant_Round",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                columns: new[] { "TenantId", "BiddingRoundId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_BACResolutions_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACResolutions_Tenant_Project_Round",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "TenantId", "ProcurementProjectId", "BiddingRoundId" });

            migrationBuilder.AddForeignKey(
                name: "FK_BACResolutions_BiddingRounds_BiddingRoundId_TenantId_Procur~",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BiddingAwardRecommendations_BiddingRounds_BiddingRoundId_Te~",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BiddingDocument_BiddingRounds_BiddingRoundId_TenantId_Procu~",
                schema: "procurement",
                table: "BiddingDocument",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BiddingEvaluations_BiddingRounds_BiddingRoundId_TenantId_Pr~",
                schema: "procurement",
                table: "BiddingEvaluations",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BiddingSubmissions_BiddingRounds_BiddingRoundId_TenantId_Pr~",
                schema: "procurement",
                table: "BiddingSubmissions",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_NoticeOfAwards_BiddingRounds_BiddingRoundId_TenantId_Procur~",
                schema: "procurement",
                table: "NoticeOfAwards",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PublicSupplierApplications_BiddingRounds_BiddingRoundId_Ten~",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" },
                principalSchema: "procurement",
                principalTable: "BiddingRounds",
                principalColumns: new[] { "Id", "TenantId", "ProcurementProjectId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BACResolutions_BiddingRounds_BiddingRoundId_TenantId_Procur~",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropForeignKey(
                name: "FK_BiddingAwardRecommendations_BiddingRounds_BiddingRoundId_Te~",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            migrationBuilder.DropForeignKey(
                name: "FK_BiddingDocument_BiddingRounds_BiddingRoundId_TenantId_Procu~",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropForeignKey(
                name: "FK_BiddingEvaluations_BiddingRounds_BiddingRoundId_TenantId_Pr~",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropForeignKey(
                name: "FK_BiddingSubmissions_BiddingRounds_BiddingRoundId_TenantId_Pr~",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropForeignKey(
                name: "FK_NoticeOfAwards_BiddingRounds_BiddingRoundId_TenantId_Procur~",
                schema: "procurement",
                table: "NoticeOfAwards");

            migrationBuilder.DropForeignKey(
                name: "FK_PublicSupplierApplications_BiddingRounds_BiddingRoundId_Ten~",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_PublicSupplierApplications_BiddingRoundId_TenantId_Procurem~",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_PublicSupplierApplications_ProcurementProjectId",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_PublicSupplierApplications_Tenant_Project_Round",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_PublicSupplierApplications_TenantId_Id",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "UX_PublicSupplierApplications_Tenant_Project_TinNumber_NoRound",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "UX_PublicSupplierApplications_Tenant_Round_TinNumber",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropIndex(
                name: "IX_NoticeOfAwards_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "NoticeOfAwards");

            migrationBuilder.DropIndex(
                name: "IX_NoticeOfAwards_Tenant_Project_Round",
                schema: "procurement",
                table: "NoticeOfAwards");

            migrationBuilder.DropIndex(
                name: "IX_BiddingSubmissions_BiddingRoundId_TenantId_ProcurementProje~",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropIndex(
                name: "IX_BiddingSubmissions_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropIndex(
                name: "UX_BiddingSubmissions_Tenant_Round_Supplier",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropIndex(
                name: "IX_BiddingEvaluations_BiddingRoundId_TenantId_ProcurementProje~",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropIndex(
                name: "IX_BiddingEvaluations_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropIndex(
                name: "UX_BiddingEvaluations_Tenant_Round",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropIndex(
                name: "IX_BiddingDocument_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "IX_BiddingDocument_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "IX_BiddingDocument_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "UX_BiddingDocument_Tenant_Project_NoRound",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "UX_BiddingDocument_Tenant_Round",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropIndex(
                name: "IX_BiddingAwardRecommendations_BiddingRoundId_TenantId_Procure~",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            migrationBuilder.DropIndex(
                name: "IX_BiddingAwardRecommendations_Tenant_Project_Round",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            migrationBuilder.DropIndex(
                name: "UX_BiddingAwardRecommendations_Tenant_Round",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            migrationBuilder.DropIndex(
                name: "IX_BACResolutions_BiddingRoundId_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropIndex(
                name: "IX_BACResolutions_Tenant_Project_Round",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "procurement",
                table: "PublicSupplierApplications");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "NoticeOfAwards");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingSubmissions");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingEvaluations");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingDocument");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BiddingAwardRecommendations");

            migrationBuilder.DropColumn(
                name: "BiddingRoundId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.CreateIndex(
                name: "IX_PublicSupplierApplications_ProjectId_TinNumber",
                schema: "procurement",
                table: "PublicSupplierApplications",
                columns: new[] { "ProcurementProjectId", "TinNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BiddingSubmissions_TenantId_ProcurementProjectId_SupplierId",
                schema: "procurement",
                table: "BiddingSubmissions",
                columns: new[] { "TenantId", "ProcurementProjectId", "SupplierId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BiddingEvaluations_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingEvaluations",
                columns: new[] { "TenantId", "ProcurementProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BiddingDocument_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingDocument",
                column: "ProcurementProjectId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BiddingAwardRecommendations_TenantId_ProcurementProjectId",
                schema: "procurement",
                table: "BiddingAwardRecommendations",
                columns: new[] { "TenantId", "ProcurementProjectId" },
                unique: true);
        }
    }
}
