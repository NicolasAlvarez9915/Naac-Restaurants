using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC050A_PaymentsAndCash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CashRegister",
                columns: table => new
                {
                    CashRegisterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashRegister", x => x.CashRegisterId);
                    table.UniqueConstraint("AK_CashRegister_OrganizationId_RestaurantId_BranchId_CashRegisterId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashRegisterId });
                    table.CheckConstraint("CK_CashRegister_Code", "TRIM([Code]) <> ''");
                    table.CheckConstraint("CK_CashRegister_Name", "TRIM([Name]) <> ''");
                    table.CheckConstraint("CK_CashRegister_Status", "[Status] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_CashRegister_Branch_OrganizationId_RestaurantId_BranchId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashSession",
                columns: table => new
                {
                    CashSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CashRegisterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    OpeningAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    OpenedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClosingExpectedAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    CountedAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    DifferenceAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    DifferenceReasonCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    DifferenceReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashSession", x => x.CashSessionId);
                    table.UniqueConstraint("AK_CashSession_OrganizationId_RestaurantId_BranchId_CashSessionId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId });
                    table.CheckConstraint("CK_CashSession_ClosingAmounts", "([Status] = 1 AND [ClosingExpectedAmount] IS NULL AND [CountedAmount] IS NULL\r\n    AND [DifferenceAmount] IS NULL AND [DifferenceReasonCode] IS NULL\r\n    AND [DifferenceReasonText] IS NULL AND [ClosedAtUtc] IS NULL\r\n    AND [ClosedByUserId] IS NULL)\r\nOR\r\n([Status] = 2 AND [ClosingExpectedAmount] IS NOT NULL AND [CountedAmount] IS NOT NULL\r\n    AND [DifferenceAmount] IS NOT NULL AND [ClosedAtUtc] IS NOT NULL\r\n    AND [ClosedByUserId] IS NOT NULL\r\n    AND [DifferenceAmount] = [CountedAmount] - [ClosingExpectedAmount]\r\n    AND (([DifferenceAmount] = 0 AND [DifferenceReasonCode] IS NULL\r\n            AND [DifferenceReasonText] IS NULL)\r\n        OR ([DifferenceAmount] <> 0 AND [DifferenceReasonCode] IS NOT NULL\r\n            AND [DifferenceReasonCode] COLLATE Latin1_General_100_BIN2 IN\r\n                ('COUNTING_ERROR','CHANGE_GIVEN','UNRECORDED_CASH_IN',\r\n                 'UNRECORDED_CASH_OUT','CASH_DAMAGE_OR_COUNTERFEIT','OTHER')\r\n            AND ([DifferenceReasonCode] <> 'OTHER'\r\n                OR TRIM(COALESCE([DifferenceReasonText],'')) <> ''))))");
                    table.CheckConstraint("CK_CashSession_OpeningAmount", "[OpeningAmount] >= 0");
                    table.CheckConstraint("CK_CashSession_Status", "[Status] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_CashSession_AspNetUsers_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashSession_AspNetUsers_OpenedByUserId",
                        column: x => x.OpenedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashSession_CashRegister_OrganizationId_RestaurantId_BranchId_CashRegisterId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashRegisterId },
                        principalTable: "CashRegister",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "CashRegisterId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Payment",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TableBillId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Method = table.Column<byte>(type: "tinyint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ExternalReference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CashSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payment", x => x.PaymentId);
                    table.UniqueConstraint("AK_Payment_OrganizationId_RestaurantId_BranchId_PaymentId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId });
                    table.CheckConstraint("CK_Payment_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_Payment_CashSession", "([Method] = 1 AND [CashSessionId] IS NOT NULL)\r\nOR ([Method] IN (2,3) AND [CashSessionId] IS NULL)");
                    table.CheckConstraint("CK_Payment_Destination", "([OrderId] IS NOT NULL AND [TableSessionId] IS NULL AND [TableBillId] IS NULL)\r\nOR ([OrderId] IS NULL AND [TableSessionId] IS NOT NULL AND [TableBillId] IS NOT NULL)");
                    table.CheckConstraint("CK_Payment_Method", "[Method] IN (1,2,3)");
                    table.ForeignKey(
                        name: "FK_Payment_AspNetUsers_RecordedByUserId",
                        column: x => x.RecordedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payment_CashSession_OrganizationId_RestaurantId_BranchId_CashSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId },
                        principalTable: "CashSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "CashSessionId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payment_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payment_TableBill_OrganizationId_RestaurantId_BranchId_TableSessionId_TableBillId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId },
                        principalTable: "TableBill",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashMovement",
                columns: table => new
                {
                    CashMovementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CashSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Direction = table.Column<byte>(type: "tinyint", nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashMovement", x => x.CashMovementId);
                    table.CheckConstraint("CK_CashMovement_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_CashMovement_Direction", "[Direction] IN (1,2)");
                    table.CheckConstraint("CK_CashMovement_OtherReason", "[ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> ''");
                    table.CheckConstraint("CK_CashMovement_ReasonCode", "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN ('PETTY_CASH_EXPENSE','CASH_IN','CASH_OUT','CHANGE_FUND','CORRECTION','OTHER','SALE_PAYMENT','CASH_REFUND')");
                    table.ForeignKey(
                        name: "FK_CashMovement_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashMovement_CashSession_OrganizationId_RestaurantId_BranchId_CashSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId },
                        principalTable: "CashSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "CashSessionId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashMovement_Payment_OrganizationId_RestaurantId_BranchId_PaymentId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId },
                        principalTable: "Payment",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "PaymentId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentAllocation",
                columns: table => new
                {
                    PaymentAllocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentAllocation", x => x.PaymentAllocationId);
                    table.CheckConstraint("CK_PaymentAllocation_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_PaymentAllocation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocation_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocation_Payment_OrganizationId_RestaurantId_BranchId_PaymentId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId },
                        principalTable: "Payment",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "PaymentId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CashMovement_Session_OccurredAtUtc",
                table: "CashMovement",
                columns: new[] { "OrganizationId", "BranchId", "CashSessionId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_CashMovement_Idempotency",
                table: "CashMovement",
                columns: new[] { "OrganizationId", "BranchId", "ActorUserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_CashMovement_Payment",
                table: "CashMovement",
                columns: new[] { "OrganizationId", "BranchId", "PaymentId" },
                unique: true,
                filter: "[PaymentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_CashRegister_Branch_Code",
                table: "CashRegister",
                columns: new[] { "OrganizationId", "BranchId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_CashSession_OpenRegister",
                table: "CashSession",
                columns: new[] { "OrganizationId", "BranchId", "CashRegisterId" },
                unique: true,
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "UQ_Payment_Idempotency",
                table: "Payment",
                columns: new[] { "OrganizationId", "BranchId", "RecordedByUserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_PaymentAllocation_Payment_OrderLine",
                table: "PaymentAllocation",
                columns: new[] { "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId" },
                unique: true);

            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashRegister],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashRegister] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashRegister] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashSession],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashSession] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashSession] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashMovement],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashMovement] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[CashMovement] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Payment],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Payment] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Payment] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentAllocation],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentAllocation] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[PaymentAllocation] AFTER UPDATE');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'ALTER SECURITY POLICY [Security].[TenantIsolationPolicy]
                DROP FILTER PREDICATE ON [dbo].[CashRegister],
                DROP BLOCK PREDICATE ON [dbo].[CashRegister] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[CashRegister] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[CashSession],
                DROP BLOCK PREDICATE ON [dbo].[CashSession] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[CashSession] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[CashMovement],
                DROP BLOCK PREDICATE ON [dbo].[CashMovement] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[CashMovement] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[Payment],
                DROP BLOCK PREDICATE ON [dbo].[Payment] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[Payment] AFTER UPDATE,
                DROP FILTER PREDICATE ON [dbo].[PaymentAllocation],
                DROP BLOCK PREDICATE ON [dbo].[PaymentAllocation] AFTER INSERT,
                DROP BLOCK PREDICATE ON [dbo].[PaymentAllocation] AFTER UPDATE');
                """);

            migrationBuilder.DropTable(
                name: "CashMovement");

            migrationBuilder.DropTable(
                name: "PaymentAllocation");

            migrationBuilder.DropTable(
                name: "Payment");

            migrationBuilder.DropTable(
                name: "CashSession");

            migrationBuilder.DropTable(
                name: "CashRegister");
        }
    }
}
