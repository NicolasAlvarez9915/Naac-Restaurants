using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC040A_OrderPersistence : Migration
    {
        private static readonly string[] TenantTables =
        [
            "Customer", "CustomerConsent", "BranchOrderCounter", "Order", "OrderLine",
            "OrderLineModifier", "OrderStatusHistory", "OrderLineStatusHistory"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BranchOrderCounter",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NextOrderNumber = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchOrderCounter", x => new { x.OrganizationId, x.BranchId });
                    table.CheckConstraint("CK_BranchOrderCounter_NextOrderNumber", "[NextOrderNumber] > 0");
                    table.ForeignKey(
                        name: "FK_BranchOrderCounter_Branch_OrganizationId_BranchId",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Customer",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: true),
                    PhoneE164 = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customer", x => x.CustomerId);
                    table.UniqueConstraint("AK_Customer_OrganizationId_CustomerId", x => new { x.OrganizationId, x.CustomerId });
                    table.CheckConstraint("CK_Customer_DisplayName", "TRIM([DisplayName]) <> ''");
                    table.CheckConstraint("CK_Customer_Status", "[Status] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_Customer_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustomerConsent",
                columns: table => new
                {
                    CustomerConsentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Purpose = table.Column<byte>(type: "tinyint", nullable: false),
                    PolicyVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Action = table.Column<byte>(type: "tinyint", nullable: false),
                    Channel = table.Column<byte>(type: "tinyint", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerConsent", x => x.CustomerConsentId);
                    table.CheckConstraint("CK_CustomerConsent_Action", "[Action] IN (1,2)");
                    table.CheckConstraint("CK_CustomerConsent_Channel", "[Channel] IN (1,2,3)");
                    table.CheckConstraint("CK_CustomerConsent_PolicyVersion", "TRIM([PolicyVersion]) <> ''");
                    table.CheckConstraint("CK_CustomerConsent_Purpose", "[Purpose] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_CustomerConsent_Customer_OrganizationId_CustomerId",
                        columns: x => new { x.OrganizationId, x.CustomerId },
                        principalTable: "Customer",
                        principalColumns: new[] { "OrganizationId", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Order",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderNumber = table.Column<long>(type: "bigint", nullable: false),
                    Channel = table.Column<byte>(type: "tinyint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    PaymentStatus = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CurrencyCode = table.Column<string>(type: "char(3)", nullable: false, defaultValue: "COP"),
                    SubtotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false, defaultValue: 0m),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false, defaultValue: 0m),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Order", x => x.OrderId);
                    table.UniqueConstraint("AK_Order_OrganizationId_OrderId", x => new { x.OrganizationId, x.OrderId });
                    table.UniqueConstraint("AK_Order_OrganizationId_RestaurantId_OrderId", x => new { x.OrganizationId, x.RestaurantId, x.OrderId });
                    table.CheckConstraint("CK_Order_Amounts", "[SubtotalAmount] >= 0 AND [TotalAmount] >= 0");
                    table.CheckConstraint("CK_Order_Channel", "[Channel] IN (1,2)");
                    table.CheckConstraint("CK_Order_CurrencyCode", "[CurrencyCode] = 'COP'");
                    table.CheckConstraint("CK_Order_PaymentStatus", "[PaymentStatus] IN (1,2,3)");
                    table.CheckConstraint("CK_Order_Status", "[Status] IN (1,2,3,4)");
                    table.ForeignKey(
                        name: "FK_Order_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Order_Branch_OrganizationId_RestaurantId_BranchId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Order_Customer_OrganizationId_CustomerId",
                        columns: x => new { x.OrganizationId, x.CustomerId },
                        principalTable: "Customer",
                        principalColumns: new[] { "OrganizationId", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLine",
                columns: table => new
                {
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProductNameSnapshot = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    VariantNameSnapshot = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    LineTotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLine", x => x.OrderLineId);
                    table.UniqueConstraint("AK_OrderLine_OrganizationId_OrderId_OrderLineId", x => new { x.OrganizationId, x.OrderId, x.OrderLineId });
                    table.UniqueConstraint("AK_OrderLine_OrganizationId_RestaurantId_OrderId_OrderLineId", x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId });
                    table.CheckConstraint("CK_OrderLine_Amounts", "[UnitAmount] >= 0 AND [LineTotalAmount] >= 0");
                    table.CheckConstraint("CK_OrderLine_Quantity", "[Quantity] BETWEEN 1 AND 999");
                    table.CheckConstraint("CK_OrderLine_Status", "[Status] IN (1,2,3,4,5,6)");
                    table.ForeignKey(
                        name: "FK_OrderLine_Order_OrganizationId_RestaurantId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLine_ProductVariant_OrganizationId_RestaurantId_ProductId_ProductVariantId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId },
                        principalTable: "ProductVariant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId", "ProductVariantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLine_Product_OrganizationId_RestaurantId_ProductId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderStatusHistory",
                columns: table => new
                {
                    OrderStatusHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    ToStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderStatusHistory", x => x.OrderStatusHistoryId);
                    table.CheckConstraint("CK_OrderStatusHistory_CancellationReason", "([ToStatus] <> 4 OR\r\n ([ReasonCode] IS NOT NULL AND [ReasonCode] COLLATE Latin1_General_100_BIN2 IN\r\n    ('CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR',\r\n     'PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER')\r\n  AND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')))");
                    table.CheckConstraint("CK_OrderStatusHistory_Status", "(([FromStatus] IS NULL AND [ToStatus] = 1)\r\n OR ([FromStatus] IS NOT NULL AND [FromStatus] IN (1,2,3,4)))\r\nAND [ToStatus] IN (1,2,3,4)");
                    table.ForeignKey(
                        name: "FK_OrderStatusHistory_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderStatusHistory_Order_OrganizationId_OrderId",
                        columns: x => new { x.OrganizationId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLineModifier",
                columns: table => new
                {
                    OrderLineModifierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifierOptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupNameSnapshot = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    OptionNameSnapshot = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    UnitAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineModifier", x => x.OrderLineModifierId);
                    table.CheckConstraint("CK_OrderLineModifier_UnitAmount", "[UnitAmount] >= 0");
                    table.ForeignKey(
                        name: "FK_OrderLineModifier_ModifierOption_OrganizationId_RestaurantId_ModifierGroupId_ModifierOptionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId },
                        principalTable: "ModifierOption",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ModifierGroupId", "ModifierOptionId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineModifier_OrderLine_OrganizationId_RestaurantId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineModifier_ProductModifierGroup_OrganizationId_RestaurantId_ProductId_ModifierGroupId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId },
                        principalTable: "ProductModifierGroup",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId", "ModifierGroupId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLineStatusHistory",
                columns: table => new
                {
                    OrderLineStatusHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    ToStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineStatusHistory", x => x.OrderLineStatusHistoryId);
                    table.CheckConstraint("CK_OrderLineStatusHistory_CancellationReason", "([ToStatus] <> 6 OR\r\n ([ReasonCode] IS NOT NULL AND [ReasonCode] COLLATE Latin1_General_100_BIN2 IN\r\n    ('CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR',\r\n     'PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER')\r\n  AND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')))");
                    table.CheckConstraint("CK_OrderLineStatusHistory_Status", "(([FromStatus] IS NULL AND [ToStatus] = 1)\r\n OR ([FromStatus] IS NOT NULL AND [FromStatus] IN (1,2,3,4,5,6)))\r\nAND [ToStatus] IN (1,2,3,4,5,6)");
                    table.ForeignKey(
                        name: "FK_OrderLineStatusHistory_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineStatusHistory_OrderLine_OrganizationId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Customer_OrganizationId_Status_DisplayName_CustomerId",
                table: "Customer",
                columns: new[] { "OrganizationId", "Status", "DisplayName", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerConsent_OrganizationId_CustomerId_Purpose_RecordedAtUtc",
                table: "CustomerConsent",
                columns: new[] { "OrganizationId", "CustomerId", "Purpose", "RecordedAtUtc" },
                descending: new[] { false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_Order_OrganizationId_BranchId_CreatedByUserId_IdempotencyKey",
                table: "Order",
                columns: new[] { "OrganizationId", "BranchId", "CreatedByUserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Order_OrganizationId_BranchId_OrderNumber",
                table: "Order",
                columns: new[] { "OrganizationId", "BranchId", "OrderNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineModifier_OrganizationId_RestaurantId_OrderId_OrderLineId_ModifierGroupId_ModifierOptionId",
                table: "OrderLineModifier",
                columns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId", "ModifierGroupId", "ModifierOptionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineStatusHistory_OrganizationId_OrderId_OrderLineId_ChangedAtUtc",
                table: "OrderLineStatusHistory",
                columns: new[] { "OrganizationId", "OrderId", "OrderLineId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderStatusHistory_OrganizationId_OrderId_ChangedAtUtc",
                table: "OrderStatusHistory",
                columns: new[] { "OrganizationId", "OrderId", "ChangedAtUtc" });

            foreach (var table in TenantTables)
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
            foreach (var table in TenantTables)
            {
                migrationBuilder.Sql($"""
                    EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                    DROP FILTER PREDICATE ON [dbo].[{table}],
                    DROP BLOCK PREDICATE ON [dbo].[{table}] AFTER INSERT,
                    DROP BLOCK PREDICATE ON [dbo].[{table}] AFTER UPDATE');
                    """);
            }

            migrationBuilder.DropTable(
                name: "BranchOrderCounter");

            migrationBuilder.DropTable(
                name: "CustomerConsent");

            migrationBuilder.DropTable(
                name: "OrderLineModifier");

            migrationBuilder.DropTable(
                name: "OrderLineStatusHistory");

            migrationBuilder.DropTable(
                name: "OrderStatusHistory");

            migrationBuilder.DropTable(
                name: "OrderLine");

            migrationBuilder.DropTable(
                name: "Order");

            migrationBuilder.DropTable(
                name: "Customer");
        }
    }
}
