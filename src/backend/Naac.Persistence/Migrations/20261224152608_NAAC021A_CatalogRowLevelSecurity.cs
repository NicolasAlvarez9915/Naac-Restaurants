using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC021A_CatalogRowLevelSecurity : Migration
    {
        private static readonly string[] CatalogTables =
        [
            "Category", "Product", "ProductVariant", "ModifierGroup", "ModifierOption",
            "ProductModifierGroup", "BranchProduct", "BranchPrice", "BranchModifierOptionPrice"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "UQ_Branch_Organization_Restaurant_Branch",
                table: "Branch",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId" });

            migrationBuilder.CreateTable(
                name: "Category",
                columns: table => new
                {
                    CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Category", x => x.CategoryId);
                    table.UniqueConstraint("UQ_Category_Organization_Restaurant_Category", x => new { x.OrganizationId, x.RestaurantId, x.CategoryId });
                    table.CheckConstraint("CK_Category_DisplayOrder", "[DisplayOrder] >= 0");
                    table.CheckConstraint("CK_Category_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_Category_Restaurant",
                        columns: x => new { x.OrganizationId, x.RestaurantId },
                        principalTable: "Restaurant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId" });
                });

            migrationBuilder.CreateTable(
                name: "ModifierGroup",
                columns: table => new
                {
                    ModifierGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModifierGroup", x => x.ModifierGroupId);
                    table.UniqueConstraint("UQ_ModifierGroup_Organization_Restaurant_Group", x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId });
                    table.CheckConstraint("CK_ModifierGroup_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_ModifierGroup_Restaurant",
                        columns: x => new { x.OrganizationId, x.RestaurantId },
                        principalTable: "Restaurant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId" });
                });

            migrationBuilder.CreateTable(
                name: "Product",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Product", x => x.ProductId);
                    table.UniqueConstraint("UQ_Product_Organization_Restaurant_Product", x => new { x.OrganizationId, x.RestaurantId, x.ProductId });
                    table.CheckConstraint("CK_Product_DisplayOrder", "[DisplayOrder] >= 0");
                    table.CheckConstraint("CK_Product_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_Product_Category",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.CategoryId },
                        principalTable: "Category",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "CategoryId" });
                });

            migrationBuilder.CreateTable(
                name: "ModifierOption",
                columns: table => new
                {
                    ModifierOptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModifierOption", x => x.ModifierOptionId);
                    table.UniqueConstraint("UQ_ModifierOption_Organization_Restaurant_Group_Option", x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId });
                    table.CheckConstraint("CK_ModifierOption_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_ModifierOption_ModifierGroup",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId },
                        principalTable: "ModifierGroup",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ModifierGroupId" });
                });

            migrationBuilder.CreateTable(
                name: "BranchProduct",
                columns: table => new
                {
                    BranchProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    AvailabilityStatus = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchProduct", x => x.BranchProductId);
                    table.UniqueConstraint("UQ_BranchProduct_Organization_Restaurant_Branch_Product", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId });
                    table.CheckConstraint("CK_BranchProduct_AvailabilityStatus", "[AvailabilityStatus] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_BranchProduct_Branch",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" });
                    table.ForeignKey(
                        name: "FK_BranchProduct_Product",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" });
                });

            migrationBuilder.CreateTable(
                name: "ProductModifierGroup",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MinimumSelections = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                    MaximumSelections = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductModifierGroup", x => new { x.ProductId, x.ModifierGroupId });
                    table.UniqueConstraint("UQ_ProductModifierGroup_Organization_Restaurant_Product_Group", x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId });
                    table.CheckConstraint("CK_ProductModifierGroup_MaximumSelections", "[MaximumSelections] BETWEEN 1 AND 100");
                    table.CheckConstraint("CK_ProductModifierGroup_MinimumSelections", "[MinimumSelections] >= 0");
                    table.CheckConstraint("CK_ProductModifierGroup_SelectionRange", "[MinimumSelections] <= [MaximumSelections]");
                    table.ForeignKey(
                        name: "FK_ProductModifierGroup_ModifierGroup",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId },
                        principalTable: "ModifierGroup",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ModifierGroupId" });
                    table.ForeignKey(
                        name: "FK_ProductModifierGroup_Product",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" });
                });

            migrationBuilder.CreateTable(
                name: "ProductVariant",
                columns: table => new
                {
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductVariant", x => x.ProductVariantId);
                    table.UniqueConstraint("UQ_ProductVariant_Organization_Restaurant_Product_Variant", x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId });
                    table.CheckConstraint("CK_ProductVariant_DisplayOrder", "[DisplayOrder] >= 0");
                    table.CheckConstraint("CK_ProductVariant_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_ProductVariant_Product",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" });
                });

            migrationBuilder.CreateTable(
                name: "BranchModifierOptionPrice",
                columns: table => new
                {
                    BranchModifierOptionPriceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierOptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchModifierOptionPrice", x => x.BranchModifierOptionPriceId);
                    table.CheckConstraint("CK_BranchModifierOptionPrice_Amount", "[Amount] >= 0");
                    table.CheckConstraint("CK_BranchModifierOptionPrice_ValidToUtc", "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]");
                    table.ForeignKey(
                        name: "FK_BranchModifierOptionPrice_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchModifierOptionPrice_BranchProduct",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId },
                        principalTable: "BranchProduct",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "ProductId" });
                    table.ForeignKey(
                        name: "FK_BranchModifierOptionPrice_ModifierOption",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId },
                        principalTable: "ModifierOption",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ModifierGroupId", "ModifierOptionId" });
                    table.ForeignKey(
                        name: "FK_BranchModifierOptionPrice_ProductModifierGroup",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId },
                        principalTable: "ProductModifierGroup",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId", "ModifierGroupId" });
                });

            migrationBuilder.CreateTable(
                name: "BranchPrice",
                columns: table => new
                {
                    BranchPriceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchPrice", x => x.BranchPriceId);
                    table.CheckConstraint("CK_BranchPrice_Amount", "[Amount] >= 0");
                    table.CheckConstraint("CK_BranchPrice_ValidToUtc", "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]");
                    table.ForeignKey(
                        name: "FK_BranchPrice_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchPrice_BranchProduct",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId },
                        principalTable: "BranchProduct",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "ProductId" });
                    table.ForeignKey(
                        name: "FK_BranchPrice_ProductVariant",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId },
                        principalTable: "ProductVariant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId", "ProductVariantId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_BranchModifierOptionPrice_History",
                table: "BranchModifierOptionPrice",
                columns: new[] { "BranchId", "ProductId", "ModifierOptionId", "ValidFromUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_BranchModifierOptionPrice_Current",
                table: "BranchModifierOptionPrice",
                columns: new[] { "BranchId", "ProductId", "ModifierOptionId" },
                unique: true,
                filter: "[ValidToUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BranchPrice_History",
                table: "BranchPrice",
                columns: new[] { "BranchId", "ProductId", "ValidFromUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_BranchPrice_CurrentBase",
                table: "BranchPrice",
                columns: new[] { "BranchId", "ProductId" },
                unique: true,
                filter: "[ProductVariantId] IS NULL AND [ValidToUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_BranchPrice_CurrentVariant",
                table: "BranchPrice",
                columns: new[] { "BranchId", "ProductId", "ProductVariantId" },
                unique: true,
                filter: "[ProductVariantId] IS NOT NULL AND [ValidToUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_BranchProduct_Branch_Product",
                table: "BranchProduct",
                columns: new[] { "BranchId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_Category_Restaurant_Name",
                table: "Category",
                columns: new[] { "RestaurantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_ModifierGroup_Restaurant_Name",
                table: "ModifierGroup",
                columns: new[] { "RestaurantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_ModifierOption_Group_Name",
                table: "ModifierOption",
                columns: new[] { "ModifierGroupId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Product_Organization_Restaurant_Category_Status_DisplayOrder",
                table: "Product",
                columns: new[] { "OrganizationId", "RestaurantId", "CategoryId", "Status", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "UQ_ProductVariant_Product_Name",
                table: "ProductVariant",
                columns: new[] { "ProductId", "Name" },
                unique: true);

            foreach (var table in CatalogTables)
            {
                migrationBuilder.Sql($"""
                    EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                    ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[{table}],
                    ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[{table}] AFTER INSERT,
                    ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[{table}] AFTER UPDATE');
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in CatalogTables)
            {
                migrationBuilder.Sql($"""
                    EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                    DROP FILTER PREDICATE ON [dbo].[{table}],
                    DROP BLOCK PREDICATE ON [dbo].[{table}] AFTER INSERT,
                    DROP BLOCK PREDICATE ON [dbo].[{table}] AFTER UPDATE');
                    """);
            }

            migrationBuilder.DropTable(
                name: "BranchModifierOptionPrice");

            migrationBuilder.DropTable(
                name: "BranchPrice");

            migrationBuilder.DropTable(
                name: "ModifierOption");

            migrationBuilder.DropTable(
                name: "ProductModifierGroup");

            migrationBuilder.DropTable(
                name: "BranchProduct");

            migrationBuilder.DropTable(
                name: "ProductVariant");

            migrationBuilder.DropTable(
                name: "ModifierGroup");

            migrationBuilder.DropTable(
                name: "Product");

            migrationBuilder.DropTable(
                name: "Category");

            migrationBuilder.DropUniqueConstraint(
                name: "UQ_Branch_Organization_Restaurant_Branch",
                table: "Branch");
        }
    }
}
