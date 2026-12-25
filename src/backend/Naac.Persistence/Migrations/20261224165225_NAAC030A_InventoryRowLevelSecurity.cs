using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC030A_InventoryRowLevelSecurity : Migration
    {
        private static readonly string[] TenantTables =
        [
            "InventoryItem", "InventoryItemUnit", "ProductInventoryTracking", "InventoryRecipe",
            "InventoryRecipeLine", "InventoryBalance", "InventoryMovement", "InventoryTransfer",
            "InventoryTransferLine", "InventoryTransferStatusHistory"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryRecipe",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryRecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActivatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActivatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryRecipe", x => new { x.OrganizationId, x.RestaurantId, x.InventoryRecipeId });
                    table.UniqueConstraint("AK_InventoryRecipe_OrganizationId_InventoryRecipeId", x => new { x.OrganizationId, x.InventoryRecipeId });
                    table.CheckConstraint("CK_InventoryRecipe_Activation", "([Status] = 1 AND [ActivatedAtUtc] IS NULL AND [ActivatedByUserId] IS NULL) OR ([Status] IN (2,3) AND [ActivatedAtUtc] IS NOT NULL AND [ActivatedByUserId] IS NOT NULL)");
                    table.CheckConstraint("CK_InventoryRecipe_Name", "TRIM([Name]) <> ''");
                    table.CheckConstraint("CK_InventoryRecipe_Version", "[VersionNumber] > 0");
                    table.ForeignKey(
                        name: "FK_InventoryRecipe_AspNetUsers_ActivatedByUserId",
                        column: x => x.ActivatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRecipe_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRecipe_Product_OrganizationId_RestaurantId_ProductId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRecipe_Restaurant_OrganizationId_RestaurantId",
                        columns: x => new { x.OrganizationId, x.RestaurantId },
                        principalTable: "Restaurant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransfer",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryTransferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceBranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DestinationBranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DispatchedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReceivedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransfer", x => new { x.OrganizationId, x.InventoryTransferId });
                    table.CheckConstraint("CK_InventoryTransfer_Branches", "[SourceBranchId] <> [DestinationBranchId]");
                    table.CheckConstraint("CK_InventoryTransfer_Cancellation", "([Status] = 4 AND [CancelledAtUtc] IS NOT NULL AND [CancelledByUserId] IS NOT NULL)\r\nOR ([Status] <> 4 AND [CancelledAtUtc] IS NULL AND [CancelledByUserId] IS NULL)");
                    table.CheckConstraint("CK_InventoryTransfer_Dispatch", "([Status] IN (2,3) AND [DispatchedAtUtc] IS NOT NULL AND [DispatchedByUserId] IS NOT NULL)\r\nOR ([Status] IN (1,4) AND [DispatchedAtUtc] IS NULL AND [DispatchedByUserId] IS NULL)");
                    table.CheckConstraint("CK_InventoryTransfer_Reason", "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN ('RESTOCK','REBALANCE','PREPARATION','OTHER')\r\nAND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')");
                    table.CheckConstraint("CK_InventoryTransfer_Receipt", "([Status] = 3 AND [ReceivedAtUtc] IS NOT NULL AND [ReceivedByUserId] IS NOT NULL)\r\nOR ([Status] <> 3 AND [ReceivedAtUtc] IS NULL AND [ReceivedByUserId] IS NULL)");
                    table.CheckConstraint("CK_InventoryTransfer_Status", "[Status] IN (1,2,3,4)");
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_AspNetUsers_CancelledByUserId",
                        column: x => x.CancelledByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_AspNetUsers_DispatchedByUserId",
                        column: x => x.DispatchedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_AspNetUsers_ReceivedByUserId",
                        column: x => x.ReceivedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_Branch_OrganizationId_DestinationBranchId",
                        columns: x => new { x.OrganizationId, x.DestinationBranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_Branch_OrganizationId_SourceBranchId",
                        columns: x => new { x.OrganizationId, x.SourceBranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfer_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasure",
                columns: table => new
                {
                    UnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(24)", unicode: false, maxLength: 24, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Dimension = table.Column<byte>(type: "tinyint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitOfMeasure", x => x.UnitOfMeasureId);
                    table.CheckConstraint("CK_UnitOfMeasure_Code", "[Code] <> '' AND [Code] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^A-Z0-9_]%'");
                    table.CheckConstraint("CK_UnitOfMeasure_Dimension", "[Dimension] IN (1,2,3,4)");
                    table.CheckConstraint("CK_UnitOfMeasure_NameSymbol", "TRIM([Name]) <> '' AND TRIM([Symbol]) <> ''");
                    table.CheckConstraint("CK_UnitOfMeasure_Status", "[Status] IN (1,2)");
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransferStatusHistory",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryTransferStatusHistoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryTransferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromStatus = table.Column<byte>(type: "tinyint", nullable: true),
                    ToStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransferStatusHistory", x => new { x.OrganizationId, x.InventoryTransferStatusHistoryId });
                    table.CheckConstraint("CK_InventoryTransferStatusHistory_Transition", "([FromStatus] IS NULL AND [ToStatus] = 1)\r\nOR ([FromStatus] IS NOT NULL AND\r\n    (([FromStatus] = 1 AND [ToStatus] IN (2,4)) OR ([FromStatus] = 2 AND [ToStatus] = 3)))");
                    table.ForeignKey(
                        name: "FK_InventoryTransferStatusHistory_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransferStatusHistory_InventoryTransfer_OrganizationId_InventoryTransferId",
                        columns: x => new { x.OrganizationId, x.InventoryTransferId },
                        principalTable: "InventoryTransfer",
                        principalColumns: new[] { "OrganizationId", "InventoryTransferId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransferStatusHistory_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryItem",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ItemKind = table.Column<byte>(type: "tinyint", nullable: false),
                    BaseUnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItem", x => new { x.OrganizationId, x.InventoryItemId });
                    table.CheckConstraint("CK_InventoryItem_ItemKind", "[ItemKind] IN (1,2,3)");
                    table.CheckConstraint("CK_InventoryItem_Name", "TRIM([Name]) <> ''");
                    table.CheckConstraint("CK_InventoryItem_Status", "[Status] IN (1,2)");
                    table.ForeignKey(
                        name: "FK_InventoryItem_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryItem_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryItem_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryItem_UnitOfMeasure_BaseUnitOfMeasureId",
                        column: x => x.BaseUnitOfMeasureId,
                        principalTable: "UnitOfMeasure",
                        principalColumn: "UnitOfMeasureId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryBalance",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OnHandBaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false, defaultValue: 0m),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryBalance", x => new { x.OrganizationId, x.BranchId, x.InventoryItemId });
                    table.CheckConstraint("CK_InventoryBalance_Quantity", "[OnHandBaseQuantity] >= 0");
                    table.ForeignKey(
                        name: "FK_InventoryBalance_Branch_OrganizationId_BranchId",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryBalance_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryItemUnit",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaseQuantityPerUnit = table.Column<decimal>(type: "decimal(19,9)", precision: 19, scale: 9, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItemUnit", x => new { x.OrganizationId, x.InventoryItemId, x.UnitOfMeasureId });
                    table.CheckConstraint("CK_InventoryItemUnit_Factor", "[BaseQuantityPerUnit] > 0");
                    table.ForeignKey(
                        name: "FK_InventoryItemUnit_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryItemUnit_UnitOfMeasure_UnitOfMeasureId",
                        column: x => x.UnitOfMeasureId,
                        principalTable: "UnitOfMeasure",
                        principalColumn: "UnitOfMeasureId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryRecipeLine",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryRecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryRecipeLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryRecipeLine", x => new { x.OrganizationId, x.InventoryRecipeId, x.InventoryRecipeLineId });
                    table.CheckConstraint("CK_InventoryRecipeLine_Order", "[DisplayOrder] >= 0");
                    table.CheckConstraint("CK_InventoryRecipeLine_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_InventoryRecipeLine_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRecipeLine_InventoryRecipe_OrganizationId_InventoryRecipeId",
                        columns: x => new { x.OrganizationId, x.InventoryRecipeId },
                        principalTable: "InventoryRecipe",
                        principalColumns: new[] { "OrganizationId", "InventoryRecipeId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRecipeLine_UnitOfMeasure_UnitOfMeasureId",
                        column: x => x.UnitOfMeasureId,
                        principalTable: "UnitOfMeasure",
                        principalColumn: "UnitOfMeasureId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransferLine",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryTransferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryTransferLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedBaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    DispatchedBaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: true),
                    ReceivedBaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: true),
                    DiscrepancyCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    DiscrepancyText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransferLine", x => new { x.OrganizationId, x.InventoryTransferId, x.InventoryTransferLineId });
                    table.UniqueConstraint("AK_InventoryTransferLine_OrganizationId_InventoryTransferLineId", x => new { x.OrganizationId, x.InventoryTransferLineId });
                    table.CheckConstraint("CK_InventoryTransferLine_Discrepancy", "[DiscrepancyCode] IS NULL OR\r\n([DiscrepancyCode] COLLATE Latin1_General_100_BIN2 IN ('SHORTAGE','DAMAGE','EXCESS','OTHER')\r\n AND ([DiscrepancyCode] <> 'OTHER' OR TRIM(COALESCE([DiscrepancyText],'')) <> ''))");
                    table.CheckConstraint("CK_InventoryTransferLine_Dispatched", "[DispatchedBaseQuantity] IS NULL OR [DispatchedBaseQuantity] > 0");
                    table.CheckConstraint("CK_InventoryTransferLine_Received", "[ReceivedBaseQuantity] IS NULL OR\r\n([DispatchedBaseQuantity] IS NOT NULL AND [ReceivedBaseQuantity] >= 0\r\n AND ([ReceivedBaseQuantity] = [DispatchedBaseQuantity] OR [DiscrepancyCode] IS NOT NULL))");
                    table.CheckConstraint("CK_InventoryTransferLine_Requested", "[RequestedBaseQuantity] > 0");
                    table.ForeignKey(
                        name: "FK_InventoryTransferLine_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransferLine_InventoryTransfer_OrganizationId_InventoryTransferId",
                        columns: x => new { x.OrganizationId, x.InventoryTransferId },
                        principalTable: "InventoryTransfer",
                        principalColumns: new[] { "OrganizationId", "InventoryTransferId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductInventoryTracking",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TrackingMode = table.Column<byte>(type: "tinyint", nullable: false),
                    DirectInventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductInventoryTracking", x => new { x.OrganizationId, x.RestaurantId, x.ProductId });
                    table.CheckConstraint("CK_ProductInventoryTracking_Mode", "([TrackingMode] = 2 AND [DirectInventoryItemId] IS NOT NULL) OR ([TrackingMode] IN (1,3) AND [DirectInventoryItemId] IS NULL)");
                    table.ForeignKey(
                        name: "FK_ProductInventoryTracking_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductInventoryTracking_InventoryItem_OrganizationId_DirectInventoryItemId",
                        columns: x => new { x.OrganizationId, x.DirectInventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductInventoryTracking_Product_OrganizationId_RestaurantId_ProductId",
                        columns: x => new { x.OrganizationId, x.RestaurantId, x.ProductId },
                        principalTable: "Product",
                        principalColumns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryMovement",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryMovementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MovementType = table.Column<byte>(type: "tinyint", nullable: false),
                    EnteredQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    EnteredUnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaseQuantity = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    Direction = table.Column<byte>(type: "tinyint", nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    InventoryTransferLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryMovement", x => new { x.OrganizationId, x.InventoryMovementId });
                    table.CheckConstraint("CK_InventoryMovement_Direction", "[Direction] IN (1,2)");
                    table.CheckConstraint("CK_InventoryMovement_Quantity", "[EnteredQuantity] > 0 AND [BaseQuantity] > 0");
                    table.CheckConstraint("CK_InventoryMovement_Reason", "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN\r\n('INITIAL_STOCK','PURCHASE_RECEIPT','SALE_CONSUMPTION','PRODUCTION_CONSUMPTION',\r\n 'TRANSFER_IN','TRANSFER_OUT','WASTE_SPOILAGE','DAMAGE','COUNT_CORRECTION','SUPPLIER_RETURN','OTHER')\r\nAND ([ReasonCode] NOT IN ('OTHER','COUNT_CORRECTION','WASTE_SPOILAGE','DAMAGE','SUPPLIER_RETURN')\r\n     OR TRIM(COALESCE([ReasonText],'')) <> '')");
                    table.CheckConstraint("CK_InventoryMovement_Type", "[MovementType] BETWEEN 1 AND 11");
                    table.ForeignKey(
                        name: "FK_InventoryMovement_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryMovement_Branch_OrganizationId_BranchId",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryMovement_InventoryItem_OrganizationId_InventoryItemId",
                        columns: x => new { x.OrganizationId, x.InventoryItemId },
                        principalTable: "InventoryItem",
                        principalColumns: new[] { "OrganizationId", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryMovement_InventoryTransferLine_OrganizationId_InventoryTransferLineId",
                        columns: x => new { x.OrganizationId, x.InventoryTransferLineId },
                        principalTable: "InventoryTransferLine",
                        principalColumns: new[] { "OrganizationId", "InventoryTransferLineId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryMovement_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryMovement_UnitOfMeasure_EnteredUnitOfMeasureId",
                        column: x => x.EnteredUnitOfMeasureId,
                        principalTable: "UnitOfMeasure",
                        principalColumn: "UnitOfMeasureId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "UnitOfMeasure",
                columns: new[] { "UnitOfMeasureId", "Code", "Dimension", "Name", "Status", "Symbol" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-000000030001"), "EA", (byte)1, "Unidad", (byte)1, "u" },
                    { new Guid("00000000-0000-0000-0000-000000030002"), "G", (byte)2, "Gramo", (byte)1, "g" },
                    { new Guid("00000000-0000-0000-0000-000000030003"), "KG", (byte)2, "Kilogramo", (byte)1, "kg" },
                    { new Guid("00000000-0000-0000-0000-000000030004"), "ML", (byte)3, "Mililitro", (byte)1, "ml" },
                    { new Guid("00000000-0000-0000-0000-000000030005"), "L", (byte)3, "Litro", (byte)1, "l" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItem_OrganizationId_Status_Name_InventoryItemId",
                table: "InventoryItem",
                columns: new[] { "OrganizationId", "Status", "Name", "InventoryItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovement_OrganizationId_BranchId_InventoryItemId_OccurredAtUtc",
                table: "InventoryMovement",
                columns: new[] { "OrganizationId", "BranchId", "InventoryItemId", "OccurredAtUtc" },
                descending: new[] { false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovement_OrganizationId_IdempotencyKey",
                table: "InventoryMovement",
                columns: new[] { "OrganizationId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovement_OrganizationId_OccurredAtUtc",
                table: "InventoryMovement",
                columns: new[] { "OrganizationId", "OccurredAtUtc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRecipe_OrganizationId_RestaurantId_ProductId",
                table: "InventoryRecipe",
                columns: new[] { "OrganizationId", "RestaurantId", "ProductId" },
                unique: true,
                filter: "[Status] = 2");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRecipe_OrganizationId_RestaurantId_ProductId_VersionNumber",
                table: "InventoryRecipe",
                columns: new[] { "OrganizationId", "RestaurantId", "ProductId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRecipeLine_OrganizationId_InventoryRecipeId_InventoryItemId_UnitOfMeasureId",
                table: "InventoryRecipeLine",
                columns: new[] { "OrganizationId", "InventoryRecipeId", "InventoryItemId", "UnitOfMeasureId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfer_OrganizationId_DestinationBranchId_Status",
                table: "InventoryTransfer",
                columns: new[] { "OrganizationId", "DestinationBranchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfer_OrganizationId_SourceBranchId_Status",
                table: "InventoryTransfer",
                columns: new[] { "OrganizationId", "SourceBranchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransferLine_OrganizationId_InventoryTransferId_InventoryItemId",
                table: "InventoryTransferLine",
                columns: new[] { "OrganizationId", "InventoryTransferId", "InventoryItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransferStatusHistory_OrganizationId_InventoryTransferId_ChangedAtUtc",
                table: "InventoryTransferStatusHistory",
                columns: new[] { "OrganizationId", "InventoryTransferId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasure_Code",
                table: "UnitOfMeasure",
                column: "Code",
                unique: true);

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
                name: "InventoryBalance");

            migrationBuilder.DropTable(
                name: "InventoryItemUnit");

            migrationBuilder.DropTable(
                name: "InventoryMovement");

            migrationBuilder.DropTable(
                name: "InventoryRecipeLine");

            migrationBuilder.DropTable(
                name: "InventoryTransferStatusHistory");

            migrationBuilder.DropTable(
                name: "ProductInventoryTracking");

            migrationBuilder.DropTable(
                name: "InventoryTransferLine");

            migrationBuilder.DropTable(
                name: "InventoryRecipe");

            migrationBuilder.DropTable(
                name: "InventoryItem");

            migrationBuilder.DropTable(
                name: "InventoryTransfer");

            migrationBuilder.DropTable(
                name: "UnitOfMeasure");
        }
    }
}
