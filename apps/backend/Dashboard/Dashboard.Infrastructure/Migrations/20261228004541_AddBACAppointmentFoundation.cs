using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERPEZ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBACAppointmentFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BACCommittees",
                schema: "procurement",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CommitteeType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CustomClassification = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_BACCommittees", x => x.Id);
                    table.UniqueConstraint("AK_BACCommittees_Id_TenantId", x => new { x.Id, x.TenantId });
                });

            migrationBuilder.CreateTable(
                name: "BACAppointments",
                schema: "procurement",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BACCommitteeId = table.Column<Guid>(type: "uuid", nullable: false),
                    OfficialName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    OfficialPosition = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OfficeOrUnitName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AppointmentRole = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CustomRoleLabel = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AppointmentOrderNumber = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    AppointmentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    AppointingAuthority = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SupportingDocumentFileId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AccountLinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AccountLinkedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AccountUnlinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AccountUnlinkedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ActivatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActivatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SupersedesAppointmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SupersededAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SupersededBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SupersessionReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RevocationOrderNumber = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RevocationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_BACAppointments", x => x.Id);
                    table.UniqueConstraint("AK_BACAppointments_Id_TenantId", x => new { x.Id, x.TenantId });
                    table.CheckConstraint("CK_BACAppointments_EffectiveDates", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" >= \"EffectiveFrom\"");
                    table.CheckConstraint("CK_BACAppointments_NoSelfSupersession", "\"SupersedesAppointmentId\" IS NULL OR \"SupersedesAppointmentId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_BACAppointments_BACAppointments_SupersedesAppointmentId_Ten~",
                        columns: x => new { x.SupersedesAppointmentId, x.TenantId },
                        principalSchema: "procurement",
                        principalTable: "BACAppointments",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BACAppointments_BACCommittees_BACCommitteeId_TenantId",
                        columns: x => new { x.BACCommitteeId, x.TenantId },
                        principalSchema: "procurement",
                        principalTable: "BACCommittees",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BACAppointments_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "planning",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "BACProjectAssignments",
                schema: "procurement",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BACAppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcurementProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Remarks = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_BACProjectAssignments", x => x.Id);
                    table.CheckConstraint("CK_BACProjectAssignments_EffectiveDates", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" >= \"EffectiveFrom\"");
                    table.ForeignKey(
                        name: "FK_BACProjectAssignments_BACAppointments_BACAppointmentId_Tena~",
                        columns: x => new { x.BACAppointmentId, x.TenantId },
                        principalSchema: "procurement",
                        principalTable: "BACAppointments",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BACProjectAssignments_ProcurementProjects_ProcurementProjec~",
                        columns: x => new { x.ProcurementProjectId, x.TenantId },
                        principalSchema: "procurement",
                        principalTable: "ProcurementProjects",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_BACCommitteeId_TenantId",
                schema: "procurement",
                table: "BACAppointments",
                columns: new[] { "BACCommitteeId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_SupersedesAppointmentId_TenantId",
                schema: "procurement",
                table: "BACAppointments",
                columns: new[] { "SupersedesAppointmentId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_Tenant_Committee_Status",
                schema: "procurement",
                table: "BACAppointments",
                columns: new[] { "TenantId", "BACCommitteeId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_Tenant_User_Status",
                schema: "procurement",
                table: "BACAppointments",
                columns: new[] { "TenantId", "UserId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_TenantId_Id",
                schema: "procurement",
                table: "BACAppointments",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_BACAppointments_UserId",
                schema: "procurement",
                table: "BACAppointments",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_BACCommittees_TenantId_Id",
                schema: "procurement",
                table: "BACCommittees",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_BACCommittees_Tenant_Code_Active",
                schema: "procurement",
                table: "BACCommittees",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_BACProjectAssignments_BACAppointmentId_TenantId",
                schema: "procurement",
                table: "BACProjectAssignments",
                columns: new[] { "BACAppointmentId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACProjectAssignments_ProcurementProjectId_TenantId",
                schema: "procurement",
                table: "BACProjectAssignments",
                columns: new[] { "ProcurementProjectId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACProjectAssignments_Tenant_Project_Appointment",
                schema: "procurement",
                table: "BACProjectAssignments",
                columns: new[] { "TenantId", "ProcurementProjectId", "BACAppointmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_BACProjectAssignments_TenantId_Id",
                schema: "procurement",
                table: "BACProjectAssignments",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_BACProjectAssignments_Tenant_Appointment_Project_Active",
                schema: "procurement",
                table: "BACProjectAssignments",
                columns: new[] { "TenantId", "BACAppointmentId", "ProcurementProjectId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"IsActive\" = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BACProjectAssignments",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "BACAppointments",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "BACCommittees",
                schema: "procurement");
        }
    }
}
