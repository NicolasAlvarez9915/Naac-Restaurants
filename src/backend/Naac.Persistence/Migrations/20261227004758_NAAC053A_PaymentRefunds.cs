using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC053A_PaymentRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UQ_PaymentAllocation_Payment_OrderLine",
                table: "PaymentAllocation");

            migrationBuilder.AddColumn<Guid>(
                name: "RefundId",
                table: "CashMovement",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "UQ_PaymentAllocation_Payment_OrderLine",
                table: "PaymentAllocation",
                columns: new[] { "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId" });

            migrationBuilder.CreateTable(
                name: "PaymentRefund",
                columns: table => new
                {
                    PaymentRefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CashSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RefundedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    RefundedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentRefund", x => x.PaymentRefundId);
                    table.UniqueConstraint("AK_PaymentRefund_OrganizationId_RestaurantId_BranchId_PaymentRefundId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId });
                    table.UniqueConstraint("AK_PaymentRefund_OrganizationId_RestaurantId_BranchId_PaymentRefundId_PaymentId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId, x.PaymentId });
                    table.CheckConstraint("CK_PaymentRefund_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_PaymentRefund_OtherReason", "[ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> ''");
                    table.CheckConstraint("CK_PaymentRefund_ReasonCode", "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN ('CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR','PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER')");
                    table.ForeignKey(
                        name: "FK_PaymentRefund_AspNetUsers_RefundedByUserId",
                        column: x => x.RefundedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefund_CashSession_OrganizationId_RestaurantId_BranchId_CashSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId },
                        principalTable: "CashSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "CashSessionId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefund_Payment_OrganizationId_RestaurantId_BranchId_PaymentId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId },
                        principalTable: "Payment",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "PaymentId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentRefundAllocation",
                columns: table => new
                {
                    PaymentRefundAllocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentRefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentRefundAllocation", x => x.PaymentRefundAllocationId);
                    table.CheckConstraint("CK_PaymentRefundAllocation_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_PaymentRefundAllocation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefundAllocation_PaymentAllocation_OrganizationId_BranchId_PaymentId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.BranchId, x.PaymentId, x.OrderId, x.OrderLineId },
                        principalTable: "PaymentAllocation",
                        principalColumns: new[] { "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefundAllocation_PaymentRefund_OrganizationId_RestaurantId_BranchId_PaymentRefundId_PaymentId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId, x.PaymentId },
                        principalTable: "PaymentRefund",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId", "PaymentId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UQ_CashMovement_Refund",
                table: "CashMovement",
                columns: new[] { "OrganizationId", "BranchId", "RefundId" },
                unique: true,
                filter: "[RefundId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashMovement_ReferenceForm",
                table: "CashMovement",
                sql: "([ReasonCode] = 'SALE_PAYMENT' AND [PaymentId] IS NOT NULL AND [RefundId] IS NULL)\r\nOR ([ReasonCode] = 'CASH_REFUND' AND [PaymentId] IS NULL AND [RefundId] IS NOT NULL)\r\nOR ([ReasonCode] NOT IN ('SALE_PAYMENT','CASH_REFUND')\r\n    AND [PaymentId] IS NULL AND [RefundId] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "UQ_PaymentRefund_Idempotency",
                table: "PaymentRefund",
                columns: new[] { "OrganizationId", "BranchId", "RefundedByUserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_PaymentRefundAllocation_Refund_OrderLine",
                table: "PaymentRefundAllocation",
                columns: new[] { "OrganizationId", "BranchId", "PaymentRefundId", "PaymentId", "OrderId", "OrderLineId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovement_PaymentRefund_OrganizationId_RestaurantId_BranchId_RefundId",
                table: "CashMovement",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "RefundId" },
                principalTable: "PaymentRefund",
                principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefund],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefund] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefund] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefundAllocation],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefundAllocation] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentRefundAllocation] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[PaymentRefund],
                DROP BLOCK PREDICATE ON [dbo].[PaymentRefund] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[PaymentRefund] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[PaymentRefundAllocation],
                DROP BLOCK PREDICATE ON [dbo].[PaymentRefundAllocation] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[PaymentRefundAllocation] AFTER UPDATE');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_CashMovement_PaymentRefund_OrganizationId_RestaurantId_BranchId_RefundId",
                table: "CashMovement");

            migrationBuilder.DropTable(
                name: "PaymentRefundAllocation");

            migrationBuilder.DropTable(
                name: "PaymentRefund");

            migrationBuilder.DropUniqueConstraint(
                name: "UQ_PaymentAllocation_Payment_OrderLine",
                table: "PaymentAllocation");

            migrationBuilder.DropIndex(
                name: "UQ_CashMovement_Refund",
                table: "CashMovement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashMovement_ReferenceForm",
                table: "CashMovement");

            migrationBuilder.DropColumn(
                name: "RefundId",
                table: "CashMovement");

            migrationBuilder.CreateIndex(
                name: "UQ_PaymentAllocation_Payment_OrderLine",
                table: "PaymentAllocation",
                columns: new[] { "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId" },
                unique: true);
        }
    }
}
