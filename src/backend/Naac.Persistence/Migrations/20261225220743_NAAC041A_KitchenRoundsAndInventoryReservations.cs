using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC041A_KitchenRoundsAndInventoryReservations : Migration
    {
        private static readonly string[] TenantTables =
        [
            "KitchenStation", "KitchenRoute", "KitchenRound", "KitchenTicket", "KitchenTicketLine",
            "OrderLineInventoryReservation", "OrderLineInventoryReservationHistory"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ReservedBaseQuantity",
                table: "InventoryBalance",
                type: "decimal(19,6)",
                precision: 19,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                table: "Order",
                columns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" });

            migrationBuilder.CreateTable(
                name: "KitchenRound",
                columns: table => new
                {
                    KitchenRoundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoundNumber = table.Column<int>(type: "int", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    SentByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenRound", x => x.KitchenRoundId);
                    table.UniqueConstraint("AK_KitchenRound_OrganizationId_RestaurantId_BranchId_OrderId_KitchenRoundId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenRoundId });
                    table.CheckConstraint("CK_KitchenRound_RoundNumber", "[RoundNumber] > 0");
                    table.ForeignKey(
                        name: "FK_KitchenRound_AspNetUsers_SentByUserId",
                        column: x => x.SentByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRound_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenStation",
                columns: table => new
                {
                    KitchenStationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    IsDefault = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenStation", x => x.KitchenStationId);
                    table.UniqueConstraint("AK_KitchenStation_OrganizationId_BranchId_KitchenStationId", x => new { x.OrganizationId, x.BranchId, x.KitchenStationId });
                    table.UniqueConstraint("AK_KitchenStation_OrganizationId_RestaurantId_BranchId_KitchenStationId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId });
                    table.CheckConstraint("CK_KitchenStation_Code", "TRIM([Code]) <> '' AND [Code] COLLATE Latin1_General_100_BIN2 = UPPER(TRIM([Code])) COLLATE Latin1_General_100_BIN2");
                    table.CheckConstraint("CK_KitchenStation_DisplayOrder", "[DisplayOrder] >= 0");
                    table.CheckConstraint("CK_KitchenStation_Name", "TRIM([Name]) <> ''");
                    table.ForeignKey(
                        name: "FK_KitchenStation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenStation_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenStation_Branch_OrganizationId_RestaurantId_BranchId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLineInventoryReservation",
                columns: table => new
                {
                    OrderLineInventoryReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    InventoryRecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecipeVersionNumber = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineInventoryReservation", x => x.OrderLineInventoryReservationId);
                    table.UniqueConstraint("AK_OrderLineInventoryReservation_OrganizationId_OrderLineInventoryReservationId", x => new { x.OrganizationId, x.OrderLineInventoryReservationId });
                    table.CheckConstraint("CK_OrderLineInventoryReservation_BaseQuantity", "[BaseQuantity] > 0");
                    table.CheckConstraint("CK_OrderLineInventoryReservation_Recipe", "([InventoryRecipeId] IS NULL AND [RecipeVersionNumber] IS NULL) OR ([InventoryRecipeId] IS NOT NULL AND [RecipeVersionNumber] IS NOT NULL)");
                    table.CheckConstraint("CK_OrderLineInventoryReservation_RecipeVersion", "[RecipeVersionNumber] IS NULL OR [RecipeVersionNumber] > 0");
                    table.CheckConstraint("CK_OrderLineInventoryReservation_Resolution", "([Status] = 1 AND [ResolvedAtUtc] IS NULL) OR ([Status] IN (2,3) AND [ResolvedAtUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_OrderLineInventoryReservation_Status", "[Status] IN (1,2,3)");
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_Branch_OrganizationId_BranchId",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_InventoryBalance_OrganizationId_BranchId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.BranchId, x.InventoryItemId },
                        principalTable: "InventoryBalance",
                        principalColumns: new[] { "OrganizationId", "BranchId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_OrderLine_OrganizationId_RestaurantId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservation_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId },
                        principalTable: "Order",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenRoute",
                columns: table => new
                {
                    KitchenRouteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KitchenStationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenRoute", x => x.KitchenRouteId);
                    table.CheckConstraint("CK_KitchenRoute_Target", "([ProductId] IS NOT NULL AND [CategoryId] IS NULL) OR ([ProductId] IS NULL AND [CategoryId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_KitchenRoute_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRoute_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRoute_Branch_OrganizationId_RestaurantId_BranchId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRoute_Category_OrganizationId_RestaurantId_CategoryId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.CategoryId },
                        principalTable: "Category",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "CategoryId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRoute_KitchenStation_OrganizationId_RestaurantId_BranchId_KitchenStationId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId },
                        principalTable: "KitchenStation",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "KitchenStationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenRoute_Product_OrganizationId_RestaurantId_ProductId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenTicket",
                columns: table => new
                {
                    KitchenTicketId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KitchenRoundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KitchenStationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenTicket", x => x.KitchenTicketId);
                    table.UniqueConstraint("AK_KitchenTicket_OrganizationId_RestaurantId_BranchId_OrderId_KitchenTicketId", x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenTicketId });
                    table.ForeignKey(
                        name: "FK_KitchenTicket_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenTicket_KitchenRound_OrganizationId_RestaurantId_BranchId_OrderId_KitchenRoundId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenRoundId },
                        principalTable: "KitchenRound",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "KitchenRoundId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenTicket_KitchenStation_OrganizationId_RestaurantId_BranchId_KitchenStationId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId },
                        principalTable: "KitchenStation",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "KitchenStationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLineInventoryReservationHistory",
                columns: table => new
                {
                    OrderLineInventoryReservationHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineInventoryReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    ToStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineInventoryReservationHistory", x => x.OrderLineInventoryReservationHistoryId);
                    table.CheckConstraint("CK_OrderLineInventoryReservationHistory_Transition", "([FromStatus] IS NULL AND [ToStatus] = 1) OR ([FromStatus] = 1 AND [ToStatus] IN (2,3))");
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservationHistory_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineInventoryReservationHistory_OrderLineInventoryReservation_OrganizationId_OrderLineInventoryReservationId",
                        columns: x => new { x.OrganizationId, x.OrderLineInventoryReservationId },
                        principalTable: "OrderLineInventoryReservation",
                        principalColumns: new[] { "OrganizationId", "OrderLineInventoryReservationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenTicketLine",
                columns: table => new
                {
                    KitchenTicketLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KitchenTicketId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenTicketLine", x => x.KitchenTicketLineId);
                    table.ForeignKey(
                        name: "FK_KitchenTicketLine_KitchenTicket_OrganizationId_RestaurantId_BranchId_OrderId_KitchenTicketId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenTicketId },
                        principalTable: "KitchenTicket",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "KitchenTicketId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenTicketLine_OrderLine_OrganizationId_RestaurantId_OrderId_OrderLineId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId },
                        principalTable: "OrderLine",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "ModuleCode" },
                values: new object[] { "kitchen.routing.manage", "Crear, configurar, activar/desactivar estaciones y rutas de preparación por sucursal.", "kitchen" });

            migrationBuilder.InsertData(
                table: "RoleTemplatePermission",
                columns: new[] { "PermissionKey", "RoleTemplateId" },
                values: new object[,]
                {
                    { "kitchen.routing.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "kitchen.routing.manage", new Guid("012a0000-0000-5000-8000-000000000004") }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryBalance_ReservedBaseQuantity",
                table: "InventoryBalance",
                sql: "[ReservedBaseQuantity] >= 0 AND [ReservedBaseQuantity] <= [OnHandBaseQuantity]");

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenRound_Order_IdempotencyKey",
                table: "KitchenRound",
                columns: new[] { "OrganizationId", "OrderId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenRound_Order_RoundNumber",
                table: "KitchenRound",
                columns: new[] { "OrganizationId", "OrderId", "RoundNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenRoute_Branch_Category",
                table: "KitchenRoute",
                columns: new[] { "OrganizationId", "BranchId", "CategoryId" },
                unique: true,
                filter: "[CategoryId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenRoute_Branch_Product",
                table: "KitchenRoute",
                columns: new[] { "OrganizationId", "BranchId", "ProductId" },
                unique: true,
                filter: "[ProductId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenStation_ActiveDefault",
                table: "KitchenStation",
                columns: new[] { "OrganizationId", "BranchId" },
                unique: true,
                filter: "[IsActive] = 1 AND [IsDefault] = 1");

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenStation_Branch_Code",
                table: "KitchenStation",
                columns: new[] { "OrganizationId", "BranchId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenTicket_Round_Station",
                table: "KitchenTicket",
                columns: new[] { "OrganizationId", "KitchenRoundId", "KitchenStationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_KitchenTicketLine_Order_OrderLine",
                table: "KitchenTicketLine",
                columns: new[] { "OrganizationId", "OrderId", "OrderLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_OrderLineInventoryReservation_Order_Line_Item",
                table: "OrderLineInventoryReservation",
                columns: new[] { "OrganizationId", "OrderId", "OrderLineId", "InventoryItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineInventoryReservationHistory_OrganizationId_OrderLineInventoryReservationId_ChangedAtUtc",
                table: "OrderLineInventoryReservationHistory",
                columns: new[] { "OrganizationId", "OrderLineInventoryReservationId", "ChangedAtUtc" });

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
                name: "KitchenRoute");

            migrationBuilder.DropTable(
                name: "KitchenTicketLine");

            migrationBuilder.DropTable(
                name: "OrderLineInventoryReservationHistory");

            migrationBuilder.DropTable(
                name: "KitchenTicket");

            migrationBuilder.DropTable(
                name: "OrderLineInventoryReservation");

            migrationBuilder.DropTable(
                name: "KitchenRound");

            migrationBuilder.DropTable(
                name: "KitchenStation");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Order_OrganizationId_RestaurantId_BranchId_OrderId",
                table: "Order");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryBalance_ReservedBaseQuantity",
                table: "InventoryBalance");

            migrationBuilder.DeleteData(
                table: "RoleTemplatePermission",
                keyColumns: new[] { "PermissionKey", "RoleTemplateId" },
                keyValues: new object[] { "kitchen.routing.manage", new Guid("012a0000-0000-5000-8000-000000000003") });

            migrationBuilder.DeleteData(
                table: "RoleTemplatePermission",
                keyColumns: new[] { "PermissionKey", "RoleTemplateId" },
                keyValues: new object[] { "kitchen.routing.manage", new Guid("012a0000-0000-5000-8000-000000000004") });

            migrationBuilder.DeleteData(
                table: "Permission",
                keyColumn: "PermissionKey",
                keyValue: "kitchen.routing.manage");

            migrationBuilder.DropColumn(
                name: "ReservedBaseQuantity",
                table: "InventoryBalance");
        }
    }
}
