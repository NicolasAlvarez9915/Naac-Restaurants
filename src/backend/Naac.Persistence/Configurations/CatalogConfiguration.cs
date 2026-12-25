using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class CatalogConfiguration :
    IEntityTypeConfiguration<Category>,
    IEntityTypeConfiguration<Product>,
    IEntityTypeConfiguration<ProductVariant>,
    IEntityTypeConfiguration<ModifierGroup>,
    IEntityTypeConfiguration<ModifierOption>,
    IEntityTypeConfiguration<ProductModifierGroup>,
    IEntityTypeConfiguration<BranchProduct>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        ConfigureNamed(builder, 120);
        builder.HasKey(x => x.CategoryId).HasName("PK_Category");
        builder.Property(x => x.CategoryId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(x => x.Description).HasMaxLength(300);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId })
            .HasName("UQ_Category_Organization_Restaurant_Category");
        builder.HasOne<Restaurant>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_Category_Restaurant");
        builder.HasIndex(x => new { x.RestaurantId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_Category_Restaurant_Name");
    }

    public void Configure(EntityTypeBuilder<Product> builder)
    {
        ConfigureNamed(builder, 160);
        builder.HasKey(x => x.ProductId).HasName("PK_Product");
        builder.Property(x => x.ProductId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasName("UQ_Product_Organization_Restaurant_Product");
        builder.HasOne<Category>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_Product_Category");
        builder.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.CategoryId, x.Status, x.DisplayOrder })
            .HasDatabaseName("IX_Product_Organization_Restaurant_Category_Status_DisplayOrder");
    }

    public void Configure(EntityTypeBuilder<ProductVariant> builder)
    {
        ConfigureNamed(builder, 100);
        builder.HasKey(x => x.ProductVariantId).HasName("PK_ProductVariant");
        builder.Property(x => x.ProductVariantId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId })
            .HasName("UQ_ProductVariant_Organization_Restaurant_Product_Variant");
        builder.HasOne<Product>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_ProductVariant_Product");
        builder.HasIndex(x => new { x.ProductId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_ProductVariant_Product_Name");
    }

    public void Configure(EntityTypeBuilder<ModifierGroup> builder)
    {
        ConfigureNamed(builder, 120);
        builder.HasKey(x => x.ModifierGroupId).HasName("PK_ModifierGroup");
        builder.Property(x => x.ModifierGroupId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(x => x.Description).HasMaxLength(300);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId })
            .HasName("UQ_ModifierGroup_Organization_Restaurant_Group");
        builder.HasOne<Restaurant>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_ModifierGroup_Restaurant");
        builder.HasIndex(x => new { x.RestaurantId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_ModifierGroup_Restaurant_Name");
    }

    public void Configure(EntityTypeBuilder<ModifierOption> builder)
    {
        ConfigureNamed(builder, 120);
        builder.HasKey(x => x.ModifierOptionId).HasName("PK_ModifierOption");
        builder.Property(x => x.ModifierOptionId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId })
            .HasName("UQ_ModifierOption_Organization_Restaurant_Group_Option");
        builder.HasOne<ModifierGroup>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_ModifierOption_ModifierGroup");
        builder.HasIndex(x => new { x.ModifierGroupId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_ModifierOption_Group_Name");
    }

    public void Configure(EntityTypeBuilder<ProductModifierGroup> builder)
    {
        builder.ToTable("ProductModifierGroup", table =>
        {
            table.HasCheckConstraint("CK_ProductModifierGroup_MinimumSelections", "[MinimumSelections] >= 0");
            table.HasCheckConstraint("CK_ProductModifierGroup_MaximumSelections", "[MaximumSelections] BETWEEN 1 AND 100");
            table.HasCheckConstraint("CK_ProductModifierGroup_SelectionRange", "[MinimumSelections] <= [MaximumSelections]");
        });
        builder.HasKey(x => new { x.ProductId, x.ModifierGroupId }).HasName("PK_ProductModifierGroup");
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId })
            .HasName("UQ_ProductModifierGroup_Organization_Restaurant_Product_Group");
        builder.Property(x => x.MinimumSelections).HasDefaultValue((short)0);
        builder.Property(x => x.MaximumSelections).HasDefaultValue((short)1).HasSentinel((short)1);
        builder.Property(x => x.DisplayOrder).HasDefaultValue(0);
        builder.HasOne<Product>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_ProductModifierGroup_Product");
        builder.HasOne<ModifierGroup>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_ProductModifierGroup_ModifierGroup");
    }

    public void Configure(EntityTypeBuilder<BranchProduct> builder)
    {
        builder.ToTable("BranchProduct", table =>
            table.HasCheckConstraint("CK_BranchProduct_AvailabilityStatus", "[AvailabilityStatus] IN (1, 2)"));
        builder.HasKey(x => x.BranchProductId).HasName("PK_BranchProduct");
        builder.Property(x => x.BranchProductId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(x => x.IsEnabled).HasDefaultValue(false);
        builder.Property(x => x.AvailabilityStatus).HasColumnType("tinyint")
            .HasDefaultValue(AvailabilityStatus.Available).HasSentinel(AvailabilityStatus.Available);
        builder.Property(x => x.UpdatedAtUtc).HasColumnType("datetime2(3)");
        builder.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ProductId })
            .HasName("UQ_BranchProduct_Organization_Restaurant_Branch_Product");
        builder.HasIndex(x => new { x.BranchId, x.ProductId }).IsUnique()
            .HasDatabaseName("UQ_BranchProduct_Branch_Product");
        builder.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_BranchProduct_Branch");
        builder.HasOne<Product>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_BranchProduct_Product");
    }

    private static void ConfigureNamed<T>(EntityTypeBuilder<T> builder, int length)
        where T : class, INamedCatalogEntry
    {
        var name = typeof(T).Name;
        builder.ToTable(name, table =>
        {
            table.HasCheckConstraint($"CK_{name}_Status", "[Status] IN (1, 2)");
            if (typeof(T) == typeof(Category) || typeof(T) == typeof(Product) || typeof(T) == typeof(ProductVariant))
            {
                table.HasCheckConstraint($"CK_{name}_DisplayOrder", "[DisplayOrder] >= 0");
            }
        });
        builder.Property(x => x.Name).HasMaxLength(length).IsRequired();
        builder.Property(x => x.DisplayOrder).HasDefaultValue(0);
        var status = builder.Property(x => x.Status).HasColumnType("tinyint");
        if (typeof(T) != typeof(ProductVariant))
        {
            status.HasDefaultValue(CatalogStatus.Active).HasSentinel(CatalogStatus.Active);
        }

        var created = builder.Property(x => x.CreatedAtUtc).HasColumnType("datetime2(3)");
        var updated = builder.Property(x => x.UpdatedAtUtc).HasColumnType("datetime2(3)");
        if (typeof(T) != typeof(ModifierGroup) && typeof(T) != typeof(ModifierOption))
        {
            created.HasDefaultValueSql("SYSUTCDATETIME()");
            updated.HasDefaultValueSql("SYSUTCDATETIME()");
        }
    }
}
