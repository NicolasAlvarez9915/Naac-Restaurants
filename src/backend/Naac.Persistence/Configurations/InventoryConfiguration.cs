using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class InventoryConfiguration :
    IEntityTypeConfiguration<UnitOfMeasure>,
    IEntityTypeConfiguration<InventoryItem>,
    IEntityTypeConfiguration<InventoryItemUnit>,
    IEntityTypeConfiguration<ProductInventoryTracking>,
    IEntityTypeConfiguration<InventoryRecipe>,
    IEntityTypeConfiguration<InventoryRecipeLine>,
    IEntityTypeConfiguration<InventoryBalance>,
    IEntityTypeConfiguration<InventoryMovement>
{
    public void Configure(EntityTypeBuilder<UnitOfMeasure> b)
    {
        b.ToTable("UnitOfMeasure", t =>
        {
            t.HasCheckConstraint("CK_UnitOfMeasure_Dimension", "[Dimension] IN (1,2,3,4)");
            t.HasCheckConstraint("CK_UnitOfMeasure_Status", "[Status] IN (1,2)");
            t.HasCheckConstraint("CK_UnitOfMeasure_Code",
                "[Code] <> '' AND [Code] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^A-Z0-9_]%'");
            t.HasCheckConstraint("CK_UnitOfMeasure_NameSymbol", "TRIM([Name]) <> '' AND TRIM([Symbol]) <> ''");
        });
        b.HasKey(x => x.UnitOfMeasureId);
        b.Property(x => x.UnitOfMeasureId).ValueGeneratedNever();
        b.Property(x => x.Code).IsUnicode(false).HasMaxLength(24);
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Symbol).HasMaxLength(16);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasData(
            Unit("00000000-0000-0000-0000-000000030001", "EA", "Unidad", "u", UnitDimension.Count),
            Unit("00000000-0000-0000-0000-000000030002", "G", "Gramo", "g", UnitDimension.Mass),
            Unit("00000000-0000-0000-0000-000000030003", "KG", "Kilogramo", "kg", UnitDimension.Mass),
            Unit("00000000-0000-0000-0000-000000030004", "ML", "Mililitro", "ml", UnitDimension.Volume),
            Unit("00000000-0000-0000-0000-000000030005", "L", "Litro", "l", UnitDimension.Volume));
    }

    private static UnitOfMeasure Unit(string id, string code, string name, string symbol, UnitDimension dimension) =>
        new()
        {
            UnitOfMeasureId = Guid.Parse(id), Code = code, Name = name, Symbol = symbol,
            Dimension = dimension, Status = InventoryStatus.Active
        };

    public void Configure(EntityTypeBuilder<InventoryItem> b)
    {
        b.ToTable("InventoryItem", t =>
        {
            t.HasCheckConstraint("CK_InventoryItem_Name", "TRIM([Name]) <> ''");
            t.HasCheckConstraint("CK_InventoryItem_ItemKind", "[ItemKind] IN (1,2,3)");
            t.HasCheckConstraint("CK_InventoryItem_Status", "[Status] IN (1,2)");
        });
        b.HasKey(x => new { x.OrganizationId, x.InventoryItemId });
        b.Property(x => x.Name).HasMaxLength(160);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.BaseUnitOfMeasureId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.Status, x.Name, x.InventoryItemId });
    }

    public void Configure(EntityTypeBuilder<InventoryItemUnit> b)
    {
        b.ToTable("InventoryItemUnit", t =>
            t.HasCheckConstraint("CK_InventoryItemUnit_Factor", "[BaseQuantityPerUnit] > 0"));
        b.HasKey(x => new { x.OrganizationId, x.InventoryItemId, x.UnitOfMeasureId });
        b.Property(x => x.BaseQuantityPerUnit).HasPrecision(19, 9);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitOfMeasureId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<ProductInventoryTracking> b)
    {
        b.ToTable("ProductInventoryTracking", t => t.HasCheckConstraint("CK_ProductInventoryTracking_Mode",
            "([TrackingMode] = 2 AND [DirectInventoryItemId] IS NOT NULL) OR " +
            "([TrackingMode] IN (1,3) AND [DirectInventoryItemId] IS NULL)"));
        b.HasKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId });
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.DirectInventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<InventoryRecipe> b)
    {
        b.ToTable("InventoryRecipe", t =>
        {
            t.HasCheckConstraint("CK_InventoryRecipe_Name", "TRIM([Name]) <> ''");
            t.HasCheckConstraint("CK_InventoryRecipe_Version", "[VersionNumber] > 0");
            t.HasCheckConstraint("CK_InventoryRecipe_Activation",
                "([Status] = 1 AND [ActivatedAtUtc] IS NULL AND [ActivatedByUserId] IS NULL) OR " +
                "([Status] IN (2,3) AND [ActivatedAtUtc] IS NOT NULL AND [ActivatedByUserId] IS NOT NULL)");
        });
        b.HasKey(x => new { x.OrganizationId, x.RestaurantId, x.InventoryRecipeId });
        b.HasAlternateKey(x => new { x.OrganizationId, x.InventoryRecipeId });
        b.Property(x => x.Name).HasMaxLength(160);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.ActivatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Restaurant>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.RestaurantId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ActivatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.VersionNumber }).IsUnique();
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.ProductId }).IsUnique().HasFilter("[Status] = 2");
    }

    public void Configure(EntityTypeBuilder<InventoryRecipeLine> b)
    {
        b.ToTable("InventoryRecipeLine", t =>
        {
            t.HasCheckConstraint("CK_InventoryRecipeLine_Quantity", "[Quantity] > 0");
            t.HasCheckConstraint("CK_InventoryRecipeLine_Order", "[DisplayOrder] >= 0");
        });
        b.HasKey(x => new { x.OrganizationId, x.InventoryRecipeId, x.InventoryRecipeLineId });
        b.Property(x => x.Quantity).HasPrecision(19, 6);
        b.HasOne<InventoryRecipe>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryRecipeId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.InventoryRecipeId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitOfMeasureId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.InventoryRecipeId, x.InventoryItemId, x.UnitOfMeasureId }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<InventoryBalance> b)
    {
        b.ToTable("InventoryBalance", t =>
        {
            t.HasCheckConstraint("CK_InventoryBalance_Quantity", "[OnHandBaseQuantity] >= 0");
            t.HasCheckConstraint("CK_InventoryBalance_ReservedBaseQuantity",
                "[ReservedBaseQuantity] >= 0 AND [ReservedBaseQuantity] <= [OnHandBaseQuantity]");
        });
        b.HasKey(x => new { x.OrganizationId, x.BranchId, x.InventoryItemId });
        b.Property(x => x.OnHandBaseQuantity).HasPrecision(19, 6).HasDefaultValue(0m);
        b.Property(x => x.ReservedBaseQuantity).HasPrecision(19, 6).HasDefaultValue(0m);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<InventoryMovement> b)
    {
        b.ToTable("InventoryMovement", t =>
        {
            t.HasCheckConstraint("CK_InventoryMovement_Type", "[MovementType] BETWEEN 1 AND 11");
            t.HasCheckConstraint("CK_InventoryMovement_Direction", "[Direction] IN (1,2)");
            t.HasCheckConstraint("CK_InventoryMovement_Quantity", "[EnteredQuantity] > 0 AND [BaseQuantity] > 0");
            t.HasCheckConstraint("CK_InventoryMovement_Reason", """
                [ReasonCode] COLLATE Latin1_General_100_BIN2 IN
                ('INITIAL_STOCK','PURCHASE_RECEIPT','SALE_CONSUMPTION','PRODUCTION_CONSUMPTION',
                 'TRANSFER_IN','TRANSFER_OUT','WASTE_SPOILAGE','DAMAGE','COUNT_CORRECTION','SUPPLIER_RETURN','OTHER')
                AND ([ReasonCode] NOT IN ('OTHER','COUNT_CORRECTION','WASTE_SPOILAGE','DAMAGE','SUPPLIER_RETURN')
                     OR TRIM(COALESCE([ReasonText],'')) <> '')
                """);
            t.HasCheckConstraint("CK_InventoryMovement_Correction",
                "([OrderDeliveryCorrectionId] IS NULL AND [CorrectionMovementPurpose] IS NULL) OR " +
                "([OrderDeliveryCorrectionId] IS NOT NULL AND [CorrectionMovementPurpose] IS NOT NULL " +
                "AND [CorrectionMovementPurpose] IN (1,2))");
        });
        b.HasKey(x => new { x.OrganizationId, x.InventoryMovementId });
        b.Property(x => x.EnteredQuantity).HasPrecision(19, 6);
        b.Property(x => x.BaseQuantity).HasPrecision(19, 6);
        b.Property(x => x.ReasonCode).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.EnteredUnitOfMeasureId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryTransferLine>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryTransferLineId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.InventoryTransferLineId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderDeliveryCorrection>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.OrderDeliveryCorrectionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.OrderDeliveryCorrectionId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.InventoryItemId, x.OccurredAtUtc })
            .IsDescending(false, false, false, true);
        b.HasIndex(x => new { x.OrganizationId, x.OccurredAtUtc }).IsDescending(false, true);
        b.HasIndex(x => new { x.OrganizationId, x.OrderDeliveryCorrectionId })
            .HasFilter("[OrderDeliveryCorrectionId] IS NOT NULL");
    }
}
