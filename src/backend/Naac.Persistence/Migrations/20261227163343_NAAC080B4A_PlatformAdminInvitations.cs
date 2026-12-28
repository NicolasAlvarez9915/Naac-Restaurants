using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC080B4A_PlatformAdminInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformAdminInvitation",
                columns: table => new
                {
                    PlatformAdminInvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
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
                    table.PrimaryKey("PK_PlatformAdminInvitation", x => x.PlatformAdminInvitationId);
                    table.CheckConstraint("CK_PlatformAdminInvitation_ExpiresAfterCreated", "[ExpiresAtUtc] > [CreatedAtUtc]");
                    table.CheckConstraint("CK_PlatformAdminInvitation_NotAcceptedAndRevoked", "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");
                    table.ForeignKey(
                        name: "FK_PlatformAdminInvitation_AspNetUsers_AcceptedByUserId",
                        column: x => x.AcceptedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PlatformAdminInvitation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAdminInvitation_AcceptedByUserId",
                table: "PlatformAdminInvitation",
                column: "AcceptedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAdminInvitation_CreatedByUserId",
                table: "PlatformAdminInvitation",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAdminInvitation_State_ExpiresAtUtc",
                table: "PlatformAdminInvitation",
                columns: new[] { "AcceptedAtUtc", "RevokedAtUtc", "ExpiresAtUtc" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "UQ_PlatformAdminInvitation_NormalizedEmail_Unresolved",
                table: "PlatformAdminInvitation",
                column: "NormalizedEmail",
                unique: true,
                filter: "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_PlatformAdminInvitation_TokenHash",
                table: "PlatformAdminInvitation",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformAdminInvitation");
        }
    }
}
