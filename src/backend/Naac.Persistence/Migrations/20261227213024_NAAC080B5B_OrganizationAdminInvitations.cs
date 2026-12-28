using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC080B5B_OrganizationAdminInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrganizationAdminInvitation",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationAdminInvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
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
                    table.PrimaryKey("PK_OrganizationAdminInvitation", x => new { x.OrganizationId, x.OrganizationAdminInvitationId });
                    table.CheckConstraint("CK_OrganizationAdminInvitation_ExpiresAfterCreated", "[ExpiresAtUtc] > [CreatedAtUtc]");
                    table.CheckConstraint("CK_OrganizationAdminInvitation_NotAcceptedAndRevoked", "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");
                    table.ForeignKey(
                        name: "FK_OrganizationAdminInvitation_AspNetUsers_AcceptedByUserId",
                        column: x => x.AcceptedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrganizationAdminInvitation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrganizationAdminInvitation_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId");
                });

            migrationBuilder.CreateTable(
                name: "OrganizationAdminInvitationTokenLookup",
                columns: table => new
                {
                    TokenHash = table.Column<byte[]>(type: "binary(32)", maxLength: 32, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationAdminInvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationAdminInvitationTokenLookup", x => x.TokenHash);
                    table.ForeignKey(
                        name: "FK_OrganizationAdminInvitationTokenLookup_OrganizationAdminInvitation",
                        columns: x => new { x.OrganizationId, x.OrganizationAdminInvitationId },
                        principalTable: "OrganizationAdminInvitation",
                        principalColumns: new[] { "OrganizationId", "OrganizationAdminInvitationId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAdminInvitation_AcceptedByUserId",
                table: "OrganizationAdminInvitation",
                column: "AcceptedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAdminInvitation_CreatedByUserId",
                table: "OrganizationAdminInvitation",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAdminInvitation_State_ExpiresAtUtc",
                table: "OrganizationAdminInvitation",
                columns: new[] { "OrganizationId", "AcceptedAtUtc", "RevokedAtUtc", "ExpiresAtUtc" },
                descending: new[] { false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationAdminInvitation_Organization_TokenHash",
                table: "OrganizationAdminInvitation",
                columns: new[] { "OrganizationId", "TokenHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationAdminInvitation_Organization_Unresolved",
                table: "OrganizationAdminInvitation",
                column: "OrganizationId",
                unique: true,
                filter: "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationAdminInvitationTokenLookup_OrganizationId_OrganizationAdminInvitationId",
                table: "OrganizationAdminInvitationTokenLookup",
                columns: new[] { "OrganizationId", "OrganizationAdminInvitationId" });

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAdminInvitation],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAdminInvitation] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAdminInvitation] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[OrganizationAdminInvitation],
                DROP BLOCK PREDICATE ON [dbo].[OrganizationAdminInvitation] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[OrganizationAdminInvitation] AFTER UPDATE');
                """);

            migrationBuilder.DropTable(
                name: "OrganizationAdminInvitationTokenLookup");

            migrationBuilder.DropTable(
                name: "OrganizationAdminInvitation");
        }
    }
}
