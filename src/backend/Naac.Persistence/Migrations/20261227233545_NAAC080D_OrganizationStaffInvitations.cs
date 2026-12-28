using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC080D_OrganizationStaffInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrganizationStaffInvitation",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationStaffInvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    TokenHash = table.Column<byte[]>(type: "binary(32)", maxLength: 32, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    AcceptedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationStaffInvitation", x => new { x.OrganizationId, x.OrganizationStaffInvitationId });
                    table.CheckConstraint("CK_OrganizationStaffInvitation_AcceptancePair", "([AcceptedAtUtc] IS NULL AND [AcceptedByUserId] IS NULL) OR ([AcceptedAtUtc] IS NOT NULL AND [AcceptedByUserId] IS NOT NULL)");
                    table.CheckConstraint("CK_OrganizationStaffInvitation_ExpiresAfterCreated", "[ExpiresAtUtc] > [CreatedAtUtc]");
                    table.CheckConstraint("CK_OrganizationStaffInvitation_NotAcceptedAndRevoked", "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");
                    table.ForeignKey(
                        name: "FK_OrganizationStaffInvitation_AspNetUsers_AcceptedByUserId",
                        column: x => x.AcceptedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrganizationStaffInvitation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrganizationStaffInvitation_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId");
                });

            migrationBuilder.CreateTable(
                name: "OrganizationStaffInvitationTokenLookup",
                columns: table => new
                {
                    TokenHash = table.Column<byte[]>(type: "binary(32)", maxLength: 32, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationStaffInvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationStaffInvitationTokenLookup", x => x.TokenHash);
                    table.ForeignKey(
                        name: "FK_OrganizationStaffInvitationTokenLookup_OrganizationStaffInvitation",
                        columns: x => new { x.OrganizationId, x.OrganizationStaffInvitationId },
                        principalTable: "OrganizationStaffInvitation",
                        principalColumns: new[] { "OrganizationId", "OrganizationStaffInvitationId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationStaffInvitation_AcceptedByUserId",
                table: "OrganizationStaffInvitation",
                column: "AcceptedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationStaffInvitation_CreatedByUserId",
                table: "OrganizationStaffInvitation",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationStaffInvitation_State_ExpiresAtUtc",
                table: "OrganizationStaffInvitation",
                columns: new[] { "OrganizationId", "AcceptedAtUtc", "RevokedAtUtc", "ExpiresAtUtc" },
                descending: new[] { false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationStaffInvitation_Organization_NormalizedEmail_Unresolved",
                table: "OrganizationStaffInvitation",
                columns: new[] { "OrganizationId", "NormalizedEmail" },
                unique: true,
                filter: "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationStaffInvitation_Organization_TokenHash",
                table: "OrganizationStaffInvitation",
                columns: new[] { "OrganizationId", "TokenHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationStaffInvitationTokenLookup_OrganizationId_OrganizationStaffInvitationId",
                table: "OrganizationStaffInvitationTokenLookup",
                columns: new[] { "OrganizationId", "OrganizationStaffInvitationId" });

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationStaffInvitation],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationStaffInvitation] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationStaffInvitation] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[OrganizationStaffInvitation],
                DROP BLOCK PREDICATE ON [dbo].[OrganizationStaffInvitation] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[OrganizationStaffInvitation] AFTER UPDATE');
                """);

            migrationBuilder.DropTable(
                name: "OrganizationStaffInvitationTokenLookup");

            migrationBuilder.DropTable(
                name: "OrganizationStaffInvitation");
        }
    }
}
