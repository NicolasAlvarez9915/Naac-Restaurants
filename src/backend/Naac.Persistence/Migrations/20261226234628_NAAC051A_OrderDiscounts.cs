using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC051A_OrderDiscounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Order_Amounts",
                table: "Order");

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountAmount",
                table: "Order",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "OrderDiscount",
                columns: table => new
                {
                    OrderDiscountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Percentage = table.Column<decimal>(type: "decimal(7,4)", precision: 7, scale: 4, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDiscount", x => x.OrderDiscountId);
                    table.UniqueConstraint("AK_OrderDiscount_OrganizationId_RestaurantId_BranchId_OrderId_OrderDiscountId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderDiscountId });
                    table.CheckConstraint("CK_OrderDiscount_Percentage", "[Percentage] > 0 AND [Percentage] <= 100");
                    table.ForeignKey(
                        name: "FK_OrderDiscount_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscount_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscount_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscount_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderDiscountHistory",
                columns: table => new
                {
                    OrderDiscountHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderDiscountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventType = table.Column<byte>(type: "tinyint", nullable: false),
                    PreviousPercentage = table.Column<decimal>(type: "decimal(7,4)", precision: 7, scale: 4, nullable: true),
                    NewPercentage = table.Column<decimal>(type: "decimal(7,4)", precision: 7, scale: 4, nullable: true),
                    DiscountAmountDelta = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDiscountHistory", x => x.OrderDiscountHistoryId);
                    table.CheckConstraint("CK_OrderDiscountHistory_Event", "([EventType] = 1 AND [PreviousPercentage] IS NULL\r\n    AND [NewPercentage] > 0 AND [NewPercentage] <= 100)\r\nOR ([EventType] = 2 AND [PreviousPercentage] > 0\r\n    AND [PreviousPercentage] <= 100 AND [NewPercentage] > 0 AND [NewPercentage] <= 100)\r\nOR ([EventType] = 3 AND [PreviousPercentage] > 0\r\n    AND [PreviousPercentage] <= 100 AND [NewPercentage] IS NULL)");
                    table.ForeignKey(
                        name: "FK_OrderDiscountHistory_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscountHistory_OrderDiscount_OrganizationId_RestaurantId_BranchId_OrderId_OrderDiscountId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderDiscountId },
                        principalTable: "OrderDiscount",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderDiscountId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscountHistory_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDiscountHistory_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Order_Amounts",
                table: "Order",
                sql: "[SubtotalAmount] >= 0 AND [DiscountAmount] >= 0 AND [TotalAmount] >= 0 AND [TotalAmount] + [DiscountAmount] = [SubtotalAmount]");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDiscount_OrganizationId_RestaurantId_BranchId_OrderId",
                table: "OrderDiscount",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                unique: true,
                filter: "[IsActive] = 1 AND [OrderLineId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDiscount_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                table: "OrderDiscount",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                unique: true,
                filter: "[IsActive] = 1 AND [OrderLineId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDiscountHistory_OrganizationId_BranchId_OrderId_OccurredAtUtc",
                table: "OrderDiscountHistory",
                columns: new[] { "OrganizationId", "BranchId", "OrderId", "OccurredAtUtc" });

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscount],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscount] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscount] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscountHistory],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscountHistory] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrderDiscountHistory] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[OrderDiscount],
                DROP BLOCK PREDICATE ON [dbo].[OrderDiscount] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[OrderDiscount] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[OrderDiscountHistory],
                DROP BLOCK PREDICATE ON [dbo].[OrderDiscountHistory] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[OrderDiscountHistory] AFTER UPDATE');
                """);

            migrationBuilder.DropTable(
                name: "OrderDiscountHistory");

            migrationBuilder.DropTable(
                name: "OrderDiscount");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Order_Amounts",
                table: "Order");

            migrationBuilder.DropColumn(
                name: "DiscountAmount",
                table: "Order");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Order_Amounts",
                table: "Order",
                sql: "[SubtotalAmount] >= 0 AND [TotalAmount] >= 0");
        }
    }
}
