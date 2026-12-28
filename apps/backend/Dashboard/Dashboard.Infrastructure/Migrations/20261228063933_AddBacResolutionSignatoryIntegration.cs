using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERPEZ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBacResolutionSignatoryIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BACCommitteeId",
                schema: "procurement",
                table: "ProcurementProjects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BACCommitteeId",
                schema: "procurement",
                table: "BACResolutions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SignatoriesLockedAtUtc",
                schema: "procurement",
                table: "BACResolutions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignatoriesLockedBy",
                schema: "procurement",
                table: "BACResolutions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignatoriesSnapshotJson",
                schema: "procurement",
                table: "BACResolutions",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcurementProjects_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "ProcurementProjects",
                columns: new[] { "BACCommitteeId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProcurementProjects_Tenant_BACCommitteeId",
                schema: "procurement",
                table: "ProcurementProjects",
                columns: new[] { "TenantId", "BACCommitteeId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACResolutions_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "BACCommitteeId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACResolutions_Tenant_BACCommitteeId",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "TenantId", "BACCommitteeId" });

            migrationBuilder.AddForeignKey(
                name: "FK_BACResolutions_BACCommittees_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "BACResolutions",
                columns: new[] { "BACCommitteeId", "TenantId" },
                principalSchema: "procurement",
                principalTable: "BACCommittees",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProcurementProjects_BACCommittees_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "ProcurementProjects",
                columns: new[] { "BACCommitteeId", "TenantId" },
                principalSchema: "procurement",
                principalTable: "BACCommittees",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BACResolutions_BACCommittees_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropForeignKey(
                name: "FK_ProcurementProjects_BACCommittees_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "ProcurementProjects");

            migrationBuilder.DropIndex(
                name: "IX_ProcurementProjects_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "ProcurementProjects");

            migrationBuilder.DropIndex(
                name: "IX_ProcurementProjects_Tenant_BACCommitteeId",
                schema: "procurement",
                table: "ProcurementProjects");

            migrationBuilder.DropIndex(
                name: "IX_BACResolutions_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropIndex(
                name: "IX_BACResolutions_Tenant_BACCommitteeId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropColumn(
                name: "BACCommitteeId",
                schema: "procurement",
                table: "ProcurementProjects");

            migrationBuilder.DropColumn(
                name: "BACCommitteeId",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropColumn(
                name: "SignatoriesLockedAtUtc",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropColumn(
                name: "SignatoriesLockedBy",
                schema: "procurement",
                table: "BACResolutions");

            migrationBuilder.DropColumn(
                name: "SignatoriesSnapshotJson",
                schema: "procurement",
                table: "BACResolutions");
        }
    }
}
