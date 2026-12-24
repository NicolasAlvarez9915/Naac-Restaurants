using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class RestaurantConfiguration : IEntityTypeConfiguration<Restaurant>
{
    public void Configure(EntityTypeBuilder<Restaurant> builder)
    {
        builder.ToTable("Restaurant", table =>
            table.HasCheckConstraint("CK_Restaurant_Status", "[Status] IN (1, 2)"));

        builder.HasKey(restaurant => restaurant.RestaurantId).HasName("PK_Restaurant");
        builder.HasAlternateKey(restaurant => new { restaurant.OrganizationId, restaurant.RestaurantId })
            .HasName("UQ_Restaurant_Organization_Restaurant");

        builder.Property(restaurant => restaurant.RestaurantId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(restaurant => restaurant.Name)
            .HasMaxLength(160)
            .IsRequired();
        builder.Property(restaurant => restaurant.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(RestaurantStatus.Active);
        builder.Property(restaurant => restaurant.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(restaurant => restaurant.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(restaurant => restaurant.Organization)
            .WithMany(organization => organization.Restaurants)
            .HasForeignKey(restaurant => restaurant.OrganizationId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_Restaurant_Organization");

        builder.HasIndex(restaurant => new { restaurant.OrganizationId, restaurant.Name })
            .IsUnique()
            .HasDatabaseName("UQ_Restaurant_Organization_Name");
    }
}
