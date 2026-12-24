using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC012D_AccessAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrganizationAuditEvent",
                columns: table => new
                {
                    AuditEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActionCode = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    SubjectType = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    DetailsJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationAuditEvent", x => x.AuditEventId);
                    table.CheckConstraint("CK_OrganizationAuditEvent_DetailsJson", "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1");
                    table.ForeignKey(
                        name: "FK_OrganizationAuditEvent_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrganizationAuditEvent_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAuditEvent_ActorUserId",
                table: "OrganizationAuditEvent",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAuditEvent_Organization_OccurredAtUtc_AuditEventId",
                table: "OrganizationAuditEvent",
                columns: new[] { "OrganizationId", "OccurredAtUtc", "AuditEventId" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAuditEvent_Organization_Subject_OccurredAtUtc",
                table: "OrganizationAuditEvent",
                columns: new[] { "OrganizationId", "SubjectType", "SubjectId", "OccurredAtUtc" },
                descending: new[] { false, false, false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrganizationAuditEvent");
        }
    }
}
