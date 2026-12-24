using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC010_PersistenciaTenant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Organization",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    LegalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CommercialName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TaxIdentifier = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    TimeZoneId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, defaultValue: "America/Bogota"),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)0),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Organization", x => x.OrganizationId);
                    table.CheckConstraint("CK_Organization_Status", "[Status] IN (0, 1, 2, 3)");
                });

            migrationBuilder.CreateTable(
                name: "PlatformCity",
                columns: table => new
                {
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    CountryCode = table.Column<string>(type: "char(2)", fixedLength: true, nullable: false, defaultValue: "CO"),
                    DepartmentName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    OfficialCode = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformCity", x => x.CityId);
                    table.CheckConstraint("CK_PlatformCity_Status", "[Status] IN (1, 2)");
                });

            migrationBuilder.CreateTable(
                name: "Restaurant",
                columns: table => new
                {
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Restaurant", x => x.RestaurantId);
                    table.UniqueConstraint("UQ_Restaurant_Organization_Restaurant", x => new { x.OrganizationId, x.RestaurantId });
                    table.CheckConstraint("CK_Restaurant_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_Restaurant_Organization",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId");
                });

            migrationBuilder.CreateTable(
                name: "Branch",
                columns: table => new
                {
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    TimeZoneId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Branch", x => x.BranchId);
                    table.UniqueConstraint("UQ_Branch_Organization_Branch", x => new { x.OrganizationId, x.BranchId });
                    table.CheckConstraint("CK_Branch_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_Branch_PlatformCity",
                        column: x => x.CityId,
                        principalTable: "PlatformCity",
                        principalColumn: "CityId");
                    table.ForeignKey(
                        name: "FK_Branch_Restaurant_Organization",
                        columns: x => new { x.OrganizationId, x.RestaurantId },
                        principalTable: "Restaurant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId" });
                });

            migrationBuilder.CreateTable(
                name: "BranchCityHistory",
                columns: table => new
                {
                    BranchCityHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchCityHistory", x => x.BranchCityHistoryId);
                    table.CheckConstraint("CK_BranchCityHistory_ValidToUtc", "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]");
                    table.ForeignKey(
                        name: "FK_BranchCityHistory_Branch_Organization",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" });
                    table.ForeignKey(
                        name: "FK_BranchCityHistory_PlatformCity",
                        column: x => x.CityId,
                        principalTable: "PlatformCity",
                        principalColumn: "CityId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Branch_CityId",
                table: "Branch",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "UQ_Branch_Organization_Restaurant_Name",
                table: "Branch",
                columns: new[] { "OrganizationId", "RestaurantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BranchCityHistory_CityId",
                table: "BranchCityHistory",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "UQ_BranchCityHistory_Current",
                table: "BranchCityHistory",
                columns: new[] { "OrganizationId", "BranchId" },
                unique: true,
                filter: "[ValidToUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_BranchCityHistory_Organization_Branch_ValidFrom",
                table: "BranchCityHistory",
                columns: new[] { "OrganizationId", "BranchId", "ValidFromUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_PlatformCity_Country_Department_Name",
                table: "PlatformCity",
                columns: new[] { "CountryCode", "DepartmentName", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_PlatformCity_Country_OfficialCode",
                table: "PlatformCity",
                columns: new[] { "CountryCode", "OfficialCode" },
                unique: true,
                filter: "[OfficialCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_Restaurant_Organization_Name",
                table: "Restaurant",
                columns: new[] { "OrganizationId", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BranchCityHistory");

            migrationBuilder.DropTable(
                name: "Branch");

            migrationBuilder.DropTable(
                name: "PlatformCity");

            migrationBuilder.DropTable(
                name: "Restaurant");

            migrationBuilder.DropTable(
                name: "Organization");
        }
    }
}
