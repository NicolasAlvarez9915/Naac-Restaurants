using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC080C3_RemoveSelfRegistrationVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrganizationSelfRegistration");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrganizationSelfRegistration",
                columns: table => new
                {
                    OrganizationSelfRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    AcceptedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CommercialName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    DisplayName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    LegalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    TaxIdentifier = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    TimeZoneId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TokenHash = table.Column<byte[]>(type: "binary(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationSelfRegistration", x => x.OrganizationSelfRegistrationId);
                    table.CheckConstraint("CK_OrganizationSelfRegistration_AcceptancePair", "([AcceptedAtUtc] IS NULL AND [AcceptedByUserId] IS NULL) OR ([AcceptedAtUtc] IS NOT NULL AND [AcceptedByUserId] IS NOT NULL)");
                    table.CheckConstraint("CK_OrganizationSelfRegistration_ExpiresAfterCreated", "[ExpiresAtUtc] > [CreatedAtUtc]");
                    table.ForeignKey(
                        name: "FK_OrganizationSelfRegistration_AspNetUsers_AcceptedByUserId",
                        column: x => x.AcceptedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationSelfRegistration_AcceptedByUserId",
                table: "OrganizationSelfRegistration",
                column: "AcceptedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationSelfRegistration_Retention",
                table: "OrganizationSelfRegistration",
                columns: new[] { "AcceptedAtUtc", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationSelfRegistration_TokenHash",
                table: "OrganizationSelfRegistration",
                column: "TokenHash",
                unique: true);
        }
    }
}
