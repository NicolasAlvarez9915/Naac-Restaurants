using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class KitchenConfiguration :
    IEntityTypeConfiguration<KitchenStation>,
    IEntityTypeConfiguration<KitchenRoute>,
    IEntityTypeConfiguration<KitchenRound>,
    IEntityTypeConfiguration<KitchenTicket>,
    IEntityTypeConfiguration<KitchenTicketLine>,
    IEntityTypeConfiguration<OrderLineInventoryReservation>,
    IEntityTypeConfiguration<OrderLineInventoryReservationHistory>
{
    public void Configure(EntityTypeBuilder<KitchenStation> b)
    {
        b.ToTable("KitchenStation", t =>
        {
            t.HasCheckConstraint("CK_KitchenStation_Code",
                "TRIM([Code]) <> '' AND [Code] COLLATE Latin1_General_100_BIN2 = " +
                "UPPER(TRIM([Code])) COLLATE Latin1_General_100_BIN2");
            t.HasCheckConstraint("CK_KitchenStation_Name", "TRIM([Name]) <> ''");
            t.HasCheckConstraint("CK_KitchenStation_DisplayOrder", "[DisplayOrder] >= 0");
        });
        b.HasKey(x => x.KitchenStationId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.BranchId, x.KitchenStationId });
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId
        });
        b.Property(x => x.Code).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.Name).HasMaxLength(120);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.Property(x => x.IsDefault).HasDefaultValue(false);
        b.Property(x => x.DisplayOrder).HasDefaultValue(0);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.Code })
            .IsUnique().HasDatabaseName("UQ_KitchenStation_Branch_Code");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId })
            .IsUnique().HasFilter("[IsActive] = 1 AND [IsDefault] = 1")
            .HasDatabaseName("UQ_KitchenStation_ActiveDefault");
    }

    public void Configure(EntityTypeBuilder<KitchenRoute> b)
    {
        b.ToTable("KitchenRoute", t => t.HasCheckConstraint(
            "CK_KitchenRoute_Target",
            "([ProductId] IS NOT NULL AND [CategoryId] IS NULL) OR " +
            "([ProductId] IS NULL AND [CategoryId] IS NOT NULL)"));
        b.HasKey(x => x.KitchenRouteId);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<KitchenStation>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Category>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.ProductId })
            .IsUnique().HasFilter("[ProductId] IS NOT NULL")
            .HasDatabaseName("UQ_KitchenRoute_Branch_Product");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.CategoryId })
            .IsUnique().HasFilter("[CategoryId] IS NOT NULL")
            .HasDatabaseName("UQ_KitchenRoute_Branch_Category");
    }

    public void Configure(EntityTypeBuilder<KitchenRound> b)
    {
        b.ToTable("KitchenRound", t =>
            t.HasCheckConstraint("CK_KitchenRound_RoundNumber", "[RoundNumber] > 0"));
        b.HasKey(x => x.KitchenRoundId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenRoundId
        });
        b.Property(x => x.RequestHash).HasColumnType("binary(32)");
        b.Property(x => x.SentAtUtc).HasPrecision(3);
        b.Property(x => x.SentByUserId).IsRequired();
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.SentByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.RoundNumber })
            .IsUnique().HasDatabaseName("UQ_KitchenRound_Order_RoundNumber");
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.IdempotencyKey })
            .IsUnique().HasDatabaseName("UQ_KitchenRound_Order_IdempotencyKey");
    }

    public void Configure(EntityTypeBuilder<KitchenTicket> b)
    {
        b.ToTable("KitchenTicket");
        b.HasKey(x => x.KitchenTicketId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenTicketId
        });
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.HasOne<KitchenRound>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenRoundId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenRoundId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<KitchenStation>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.KitchenStationId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.KitchenRoundId, x.KitchenStationId })
            .IsUnique().HasDatabaseName("UQ_KitchenTicket_Round_Station");
    }

    public void Configure(EntityTypeBuilder<KitchenTicketLine> b)
    {
        b.ToTable("KitchenTicketLine");
        b.HasKey(x => x.KitchenTicketLineId);
        b.HasOne<KitchenTicket>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenTicketId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.KitchenTicketId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.OrderLineId })
            .IsUnique().HasDatabaseName("UQ_KitchenTicketLine_Order_OrderLine");
    }

    public void Configure(EntityTypeBuilder<OrderLineInventoryReservation> b)
    {
        b.ToTable("OrderLineInventoryReservation", t =>
        {
            t.HasCheckConstraint("CK_OrderLineInventoryReservation_BaseQuantity", "[BaseQuantity] > 0");
            t.HasCheckConstraint("CK_OrderLineInventoryReservation_Status", "[Status] IN (1,2,3)");
            t.HasCheckConstraint("CK_OrderLineInventoryReservation_Resolution",
                "([Status] = 1 AND [ResolvedAtUtc] IS NULL) OR " +
                "([Status] IN (2,3) AND [ResolvedAtUtc] IS NOT NULL)");
            t.HasCheckConstraint("CK_OrderLineInventoryReservation_Recipe",
                "([InventoryRecipeId] IS NULL AND [RecipeVersionNumber] IS NULL) OR " +
                "([InventoryRecipeId] IS NOT NULL AND [RecipeVersionNumber] IS NOT NULL)");
            t.HasCheckConstraint("CK_OrderLineInventoryReservation_RecipeVersion",
                "[RecipeVersionNumber] IS NULL OR [RecipeVersionNumber] > 0");
        });
        b.HasKey(x => x.OrderLineInventoryReservationId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.OrderLineInventoryReservationId });
        b.Property(x => x.BaseQuantity).HasPrecision(19, 6);
        b.Property(x => x.Status).HasColumnType("tinyint");
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.ResolvedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryBalance>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.BranchId, x.InventoryItemId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.OrderLineId, x.InventoryItemId })
            .IsUnique().HasDatabaseName("UQ_OrderLineInventoryReservation_Order_Line_Item");
    }

    public void Configure(EntityTypeBuilder<OrderLineInventoryReservationHistory> b)
    {
        b.ToTable("OrderLineInventoryReservationHistory", t => t.HasCheckConstraint(
            "CK_OrderLineInventoryReservationHistory_Transition",
            "([FromStatus] IS NULL AND [ToStatus] = 1) OR " +
            "([FromStatus] = 1 AND [ToStatus] IN (2,3))"));
        b.HasKey(x => x.OrderLineInventoryReservationHistoryId);
        b.Property(x => x.FromStatus).HasColumnType("tinyint");
        b.Property(x => x.ToStatus).HasColumnType("tinyint");
        b.Property(x => x.ChangedAtUtc).HasPrecision(3);
        b.Property(x => x.ReasonCode).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.HasOne<OrderLineInventoryReservation>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.OrderLineInventoryReservationId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.OrderLineInventoryReservationId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderLineInventoryReservationId, x.ChangedAtUtc });
    }
}
