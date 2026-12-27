using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC045A_TablesAndSplitBills : Migration
    {
        private static readonly string[] TenantTables =
        [
            "DiningTable", "DiningTableStatusHistory", "TableSession", "TableSessionOrder",
            "TableSessionHistory", "TableBill", "TableBillLine", "TableBillLineHistory"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderLine_Order_OrganizationId_RestaurantId_OrderId",
                table: "OrderLine");

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                table: "OrderLine",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql("""
                ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = OFF);

                UPDATE line
                SET BranchId = [order].BranchId
                FROM dbo.OrderLine AS line
                INNER JOIN dbo.[Order] AS [order]
                    ON [order].OrganizationId = line.OrganizationId
                    AND [order].RestaurantId = line.RestaurantId
                    AND [order].OrderId = line.OrderId;

                ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = ON);
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "BranchId",
                table: "OrderLine",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                table: "OrderLine",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" });

            migrationBuilder.CreateTable(
                name: "DiningTable",
                columns: table => new
                {
                    DiningTableId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Capacity = table.Column<short>(type: "smallint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiningTable", x => x.DiningTableId);
                    table.UniqueConstraint("AK_DiningTable_OrganizationId_RestaurantId_BranchId_DiningTableId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId });
                    table.CheckConstraint("CK_DiningTable_Capacity", "[Capacity] BETWEEN 1 AND 999");
                    table.CheckConstraint("CK_DiningTable_Code", "TRIM([Code]) <> ''");
                    table.CheckConstraint("CK_DiningTable_Name", "TRIM([Name]) <> ''");
                    table.CheckConstraint("CK_DiningTable_Status", "[Status] IN (1,2,3,4)");
                    table.ForeignKey(
                        name: "FK_DiningTable_Branch_OrganizationId_RestaurantId_BranchId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableSession",
                columns: table => new
                {
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DiningTableId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    OpenedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableSession", x => x.TableSessionId);
                    table.UniqueConstraint("AK_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId });
                    table.CheckConstraint("CK_TableSession_ClosedAt", "([Status] = 3 AND [ClosedAtUtc] IS NOT NULL AND [ClosedByUserId] IS NOT NULL) OR ([Status] IN (1,2) AND [ClosedAtUtc] IS NULL AND [ClosedByUserId] IS NULL)");
                    table.CheckConstraint("CK_TableSession_Status", "[Status] IN (1,2,3)");
                    table.ForeignKey(
                        name: "FK_TableSession_AspNetUsers_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSession_AspNetUsers_OpenedByUserId",
                        column: x => x.OpenedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSession_DiningTable_OrganizationId_RestaurantId_BranchId_DiningTableId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId },
                        principalTable: "DiningTable",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "DiningTableId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DiningTableStatusHistory",
                columns: table => new
                {
                    DiningTableStatusHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DiningTableId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PreviousStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    NewStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiningTableStatusHistory", x => x.DiningTableStatusHistoryId);
                    table.CheckConstraint("CK_DiningTableStatusHistory_NewStatus", "[NewStatus] IN (1,2,3,4)");
                    table.CheckConstraint("CK_DiningTableStatusHistory_PreviousStatus", "[PreviousStatus] IN (1,2,3,4)");
                    table.ForeignKey(
                        name: "FK_DiningTableStatusHistory_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DiningTableStatusHistory_DiningTable_OrganizationId_RestaurantId_BranchId_DiningTableId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId },
                        principalTable: "DiningTable",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "DiningTableId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DiningTableStatusHistory_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId },
                        principalTable: "TableSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableBill",
                columns: table => new
                {
                    TableBillId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<short>(type: "smallint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableBill", x => x.TableBillId);
                    table.UniqueConstraint("AK_TableBill_OrganizationId_RestaurantId_BranchId_TableSessionId_TableBillId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId });
                    table.CheckConstraint("CK_TableBill_ClosedAt", "([Status] = 1 AND [ClosedAtUtc] IS NULL) OR ([Status] = 2 AND [ClosedAtUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_TableBill_Number", "[Number] > 0");
                    table.CheckConstraint("CK_TableBill_Status", "[Status] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_TableBill_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBill_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId },
                        principalTable: "TableSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableSessionHistory",
                columns: table => new
                {
                    TableSessionHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<byte>(type: "tinyint", nullable: false),
                    FromDiningTableId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ToDiningTableId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PreviousStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    NewStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableSessionHistory", x => x.TableSessionHistoryId);
                    table.CheckConstraint("CK_TableSessionHistory_EventType", "[EventType] IN (1,2,3,4,5)");
                    table.CheckConstraint("CK_TableSessionHistory_MovedTables", "[EventType] <> 2 OR ([FromDiningTableId] IS NOT NULL AND [ToDiningTableId] IS NOT NULL)");
                    table.CheckConstraint("CK_TableSessionHistory_Status", "([PreviousStatus] IS NULL OR [PreviousStatus] IN (1,2,3))\r\nAND ([NewStatus] IS NULL OR [NewStatus] IN (1,2,3))");
                    table.ForeignKey(
                        name: "FK_TableSessionHistory_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSessionHistory_DiningTable_OrganizationId_RestaurantId_BranchId_FromDiningTableId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.FromDiningTableId },
                        principalTable: "DiningTable",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "DiningTableId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSessionHistory_DiningTable_OrganizationId_RestaurantId_BranchId_ToDiningTableId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ToDiningTableId },
                        principalTable: "DiningTable",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "DiningTableId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSessionHistory_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId },
                        principalTable: "TableSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableSessionOrder",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableSessionOrder", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId });
                    table.ForeignKey(
                        name: "FK_TableSessionOrder_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSessionOrder_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableSessionOrder_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId },
                        principalTable: "TableSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableBillLine",
                columns: table => new
                {
                    TableBillLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableBillId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableBillLine", x => x.TableBillLineId);
                    table.CheckConstraint("CK_TableBillLine_Quantity", "[Quantity] BETWEEN 1 AND 999");
                    table.ForeignKey(
                        name: "FK_TableBillLine_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLine_TableBill_OrganizationId_RestaurantId_BranchId_TableSessionId_TableBillId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId },
                        principalTable: "TableBill",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLine_TableSessionOrder_OrganizationId_RestaurantId_BranchId_TableSessionId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId },
                        principalTable: "TableSessionOrder",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableBillLineHistory",
                columns: table => new
                {
                    TableBillLineHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<byte>(type: "tinyint", nullable: false),
                    FromTableBillId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ToTableBillId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableBillLineHistory", x => x.TableBillLineHistoryId);
                    table.CheckConstraint("CK_TableBillLineHistory_EventType", "[EventType] IN (1,2,3,4)");
                    table.CheckConstraint("CK_TableBillLineHistory_Quantity", "[Quantity] BETWEEN 1 AND 999");
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_TableBill_OrganizationId_RestaurantId_BranchId_TableSessionId_FromTableBillId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.FromTableBillId },
                        principalTable: "TableBill",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_TableBill_OrganizationId_RestaurantId_BranchId_TableSessionId_ToTableBillId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.ToTableBillId },
                        principalTable: "TableBill",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_TableSessionOrder_OrganizationId_RestaurantId_BranchId_TableSessionId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId },
                        principalTable: "TableSessionOrder",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableBillLineHistory_TableSession_OrganizationId_RestaurantId_BranchId_TableSessionId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId },
                        principalTable: "TableSession",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "ModuleCode" },
                values: new object[,]
                {
                    { "tables.manage", "Configurar mesas físicas de la sucursal.", "tables" },
                    { "tables.mark_clean", "Registrar que una mesa terminó de limpiarse.", "tables" }
                });

            migrationBuilder.InsertData(
                table: "RoleTemplatePermission",
                columns: new[] { "PermissionKey", "RoleTemplateId" },
                values: new object[,]
                {
                    { "tables.manage", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.mark_clean", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.mark_clean", new Guid("012a0000-0000-5000-8000-000000000006") }
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiningTable_Branch_Status_Code",
                table: "DiningTable",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "Status", "Code" });

            migrationBuilder.CreateIndex(
                name: "UQ_DiningTable_Organization_Branch_Code",
                table: "DiningTable",
                columns: new[] { "OrganizationId", "BranchId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DiningTableStatusHistory_Table_OccurredAtUtc",
                table: "DiningTableStatusHistory",
                columns: new[] { "OrganizationId", "BranchId", "DiningTableId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TableBill_Session_Status",
                table: "TableBill",
                columns: new[] { "OrganizationId", "BranchId", "TableSessionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UQ_TableBill_Session_Number",
                table: "TableBill",
                columns: new[] { "OrganizationId", "BranchId", "TableSessionId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_TableBillLine_Bill_OrderLine",
                table: "TableBillLine",
                columns: new[] { "OrganizationId", "BranchId", "TableBillId", "OrderLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TableBillLineHistory_Session_OccurredAtUtc",
                table: "TableBillLineHistory",
                columns: new[] { "OrganizationId", "BranchId", "TableSessionId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TableSession_Branch_Status_OpenedAtUtc",
                table: "TableSession",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "Status", "OpenedAtUtc" },
                descending: new[] { false, false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "UQ_TableSession_ActiveTable",
                table: "TableSession",
                columns: new[] { "OrganizationId", "BranchId", "DiningTableId" },
                unique: true,
                filter: "[Status] IN (1,2)");

            migrationBuilder.CreateIndex(
                name: "IX_TableSessionHistory_Session_OccurredAtUtc",
                table: "TableSessionHistory",
                columns: new[] { "OrganizationId", "BranchId", "TableSessionId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_TableSessionOrder_Order",
                table: "TableSessionOrder",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_OrderLine_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                table: "OrderLine",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                principalTable: "Order",
                principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                onDelete: ReferentialAction.Restrict);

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

            migrationBuilder.DropForeignKey(
                name: "FK_OrderLine_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                table: "OrderLine");

            migrationBuilder.DropTable(
                name: "DiningTableStatusHistory");

            migrationBuilder.DropTable(
                name: "TableBillLine");

            migrationBuilder.DropTable(
                name: "TableBillLineHistory");

            migrationBuilder.DropTable(
                name: "TableSessionHistory");

            migrationBuilder.DropTable(
                name: "TableBill");

            migrationBuilder.DropTable(
                name: "TableSessionOrder");

            migrationBuilder.DropTable(
                name: "TableSession");

            migrationBuilder.DropTable(
                name: "DiningTable");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_OrderLine_OrganizationId_RestaurantId_BranchId_OrderId_OrderLineId",
                table: "OrderLine");

            migrationBuilder.DeleteData(
                table: "RoleTemplatePermission",
                keyColumns: new[] { "PermissionKey", "RoleTemplateId" },
                keyValues: new object[] { "tables.manage", new Guid("012a0000-0000-5000-8000-000000000004") });

            migrationBuilder.DeleteData(
                table: "RoleTemplatePermission",
                keyColumns: new[] { "PermissionKey", "RoleTemplateId" },
                keyValues: new object[] { "tables.mark_clean", new Guid("012a0000-0000-5000-8000-000000000004") });

            migrationBuilder.DeleteData(
                table: "RoleTemplatePermission",
                keyColumns: new[] { "PermissionKey", "RoleTemplateId" },
                keyValues: new object[] { "tables.mark_clean", new Guid("012a0000-0000-5000-8000-000000000006") });

            migrationBuilder.DeleteData(
                table: "Permission",
                keyColumn: "PermissionKey",
                keyValue: "tables.manage");

            migrationBuilder.DeleteData(
                table: "Permission",
                keyColumn: "PermissionKey",
                keyValue: "tables.mark_clean");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "OrderLine");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderLine_Order_OrganizationId_RestaurantId_OrderId",
                table: "OrderLine",
                columns: new[] { "OrganizationId", "RestaurantId", "OrderId" },
                principalTable: "Order",
                principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId" },
                onDelete: ReferentialAction.Restrict);
        }
    }
}
