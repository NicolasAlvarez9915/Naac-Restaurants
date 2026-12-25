using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class CatalogPriceConfiguration :
    IEntityTypeConfiguration<BranchPrice>, IEntityTypeConfiguration<BranchModifierOptionPrice>
{
    public void Configure(EntityTypeBuilder<BranchPrice> builder)
    {
        ConfigurePrice(builder);
        builder.HasKey(x => x.BranchPriceId).HasName("PK_BranchPrice");
        builder.Property(x => x.BranchPriceId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.HasOne<ProductVariant>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_BranchPrice_ProductVariant");
        builder.HasIndex(x => new { x.BranchId, x.ProductId }).IsUnique()
            .HasFilter("[ProductVariantId] IS NULL AND [ValidToUtc] IS NULL")
            .HasDatabaseName("UQ_BranchPrice_CurrentBase");
        builder.HasIndex(x => new { x.BranchId, x.ProductId, x.ProductVariantId }).IsUnique()
            .HasFilter("[ProductVariantId] IS NOT NULL AND [ValidToUtc] IS NULL")
            .HasDatabaseName("UQ_BranchPrice_CurrentVariant");
        builder.HasIndex(x => new { x.BranchId, x.ProductId, x.ValidFromUtc })
            .HasDatabaseName("IX_BranchPrice_History");
    }

    public void Configure(EntityTypeBuilder<BranchModifierOptionPrice> builder)
    {
        ConfigurePrice(builder);
        builder.HasKey(x => x.BranchModifierOptionPriceId).HasName("PK_BranchModifierOptionPrice");
        builder.Property(x => x.BranchModifierOptionPriceId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.HasOne<ProductModifierGroup>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_BranchModifierOptionPrice_ProductModifierGroup");
        builder.HasOne<ModifierOption>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_BranchModifierOptionPrice_ModifierOption");
        builder.HasIndex(x => new { x.BranchId, x.ProductId, x.ModifierOptionId }).IsUnique()
            .HasFilter("[ValidToUtc] IS NULL").HasDatabaseName("UQ_BranchModifierOptionPrice_Current");
        builder.HasIndex(x => new { x.BranchId, x.ProductId, x.ModifierOptionId, x.ValidFromUtc })
            .HasDatabaseName("IX_BranchModifierOptionPrice_History");
    }

    private static void ConfigurePrice<T>(EntityTypeBuilder<T> builder) where T : class, ICatalogPrice
    {
        var name = typeof(T).Name;
        builder.ToTable(name, table =>
        {
            table.HasCheckConstraint($"CK_{name}_Amount", "[Amount] >= 0");
            table.HasCheckConstraint($"CK_{name}_ValidToUtc", "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]");
        });
        builder.Property(x => x.Amount).HasColumnType("decimal(19,2)");
        builder.Property(x => x.ValidFromUtc).HasColumnType("datetime2(3)");
        builder.Property(x => x.ValidToUtc).HasColumnType("datetime2(3)");
        builder.Property(x => x.CreatedAtUtc).HasColumnType("datetime2(3)").HasDefaultValueSql("SYSUTCDATETIME()");
        builder.HasOne<BranchProduct>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName($"FK_{name}_BranchProduct");
        builder.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.ChangedByUserId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName($"FK_{name}_AspNetUsers_ChangedByUserId");
    }
}
