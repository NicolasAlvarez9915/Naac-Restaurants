using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC044A_OrderDeliveryCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "CorrectionMovementPurpose",
                table: "InventoryMovement",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrderDeliveryCorrectionId",
                table: "InventoryMovement",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderDeliveryCorrection",
                columns: table => new
                {
                    OrderDeliveryCorrectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginalOrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReplacementOrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActualDeliveredProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActualDeliveredProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActualDeliveredProductNameSnapshot = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    ActualDeliveredVariantNameSnapshot = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDeliveryCorrection", x => x.OrderDeliveryCorrectionId);
                    table.UniqueConstraint("AK_OrderDeliveryCorrection_OrganizationId_OrderDeliveryCorrectionId", x => new { x.OrganizationId, x.OrderDeliveryCorrectionId });
                    table.CheckConstraint("CK_OrderDeliveryCorrection_Quantity", "[Quantity] BETWEEN 1 AND 999");
                    table.CheckConstraint("CK_OrderDeliveryCorrection_DistinctLines", "[OriginalOrderLineId] <> [ReplacementOrderLineId]");
                    table.CheckConstraint("CK_OrderDeliveryCorrection_ReasonCode", "[ReasonCode] COLLATE Latin1_General_100_BIN2 = 'RESTAURANT_DELIVERY_ERROR'");
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_OrderLine_OrganizationId_RestaurantId_OrderId_OriginalOrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OriginalOrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_OrderLine_OrganizationId_RestaurantId_OrderId_ReplacementOrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.ReplacementOrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_ProductVariant_OrganizationId_RestaurantId_ActualDeliveredProductId_ActualDeliveredProductVariantId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ActualDeliveredProductId, x.ActualDeliveredProductVariantId },
                        principalTable: "ProductVariant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId", "ProductVariantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveryCorrection_Product_OrganizationId_RestaurantId_ActualDeliveredProductId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ActualDeliveredProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovement_OrganizationId_OrderDeliveryCorrectionId",
                table: "InventoryMovement",
                columns: new[] { "OrganizationId", "OrderDeliveryCorrectionId" },
                filter: "[OrderDeliveryCorrectionId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryMovement_Correction",
                table: "InventoryMovement",
                sql: "([OrderDeliveryCorrectionId] IS NULL AND [CorrectionMovementPurpose] IS NULL) OR ([OrderDeliveryCorrectionId] IS NOT NULL AND [CorrectionMovementPurpose] IS NOT NULL AND [CorrectionMovementPurpose] IN (1,2))");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveryCorrection_OrganizationId_IdempotencyKey",
                table: "OrderDeliveryCorrection",
                columns: new[] { "OrganizationId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveryCorrection_OrganizationId_OrderId_CreatedAtUtc",
                table: "OrderDeliveryCorrection",
                columns: new[] { "OrganizationId", "OrderId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveryCorrection_OrganizationId_ReplacementOrderLineId",
                table: "OrderDeliveryCorrection",
                columns: new[] { "OrganizationId", "ReplacementOrderLineId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryMovement_OrderDeliveryCorrection_OrganizationId_OrderDeliveryCorrectionId",
                table: "InventoryMovement",
                columns: new[] { "OrganizationId", "OrderDeliveryCorrectionId" },
                principalTable: "OrderDeliveryCorrection",
                principalColumns: new[] { "OrganizationId", "OrderDeliveryCorrectionId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDeliveryCorrection],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDeliveryCorrection] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDeliveryCorrection] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[OrderDeliveryCorrection],
                DROP BLOCK PREDICATE ON [dbo].[OrderDeliveryCorrection] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[OrderDeliveryCorrection] AFTER UPDATE');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InventoryMovement_OrderDeliveryCorrection_OrganizationId_OrderDeliveryCorrectionId",
                table: "InventoryMovement");

            migrationBuilder.DropTable(
                name: "OrderDeliveryCorrection");

            migrationBuilder.DropIndex(
                name: "IX_InventoryMovement_OrganizationId_OrderDeliveryCorrectionId",
                table: "InventoryMovement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryMovement_Correction",
                table: "InventoryMovement");

            migrationBuilder.DropColumn(
                name: "CorrectionMovementPurpose",
                table: "InventoryMovement");

            migrationBuilder.DropColumn(
                name: "OrderDeliveryCorrectionId",
                table: "InventoryMovement");
        }
    }
}
