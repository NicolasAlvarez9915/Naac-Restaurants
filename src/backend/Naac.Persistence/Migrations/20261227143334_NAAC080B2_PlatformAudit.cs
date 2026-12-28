using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC080B2_PlatformAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformAuditEvent",
                columns: table => new
                {
                    AuditEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActionCode = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    SubjectType = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    DetailsJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAuditEvent", x => x.AuditEventId);
                    table.CheckConstraint("CK_PlatformAuditEvent_DetailsJson", "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1");
                    table.ForeignKey(
                        name: "FK_PlatformAuditEvent_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEvent_ActorUserId",
                table: "PlatformAuditEvent",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEvent_OccurredAtUtc_AuditEventId",
                table: "PlatformAuditEvent",
                columns: new[] { "OccurredAtUtc", "AuditEventId" },
                descending: new[] { true, false });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEvent_SubjectType_SubjectId_OccurredAtUtc",
                table: "PlatformAuditEvent",
                columns: new[] { "SubjectType", "SubjectId", "OccurredAtUtc" },
                descending: new[] { false, false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformAuditEvent");
        }
    }
}
