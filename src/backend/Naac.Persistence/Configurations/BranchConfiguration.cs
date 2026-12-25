using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> builder)
    {
        builder.ToTable("Branch", table =>
            table.HasCheckConstraint("CK_Branch_Status", "[Status] IN (1, 2)"));

        builder.HasKey(branch => branch.BranchId).HasName("PK_Branch");
        builder.HasAlternateKey(branch => new { branch.OrganizationId, branch.BranchId })
            .HasName("UQ_Branch_Organization_Branch");
        builder.HasAlternateKey(branch => new { branch.OrganizationId, branch.RestaurantId, branch.BranchId })
            .HasName("UQ_Branch_Organization_Restaurant_Branch");

        builder.Property(branch => branch.BranchId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(branch => branch.Name)
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(branch => branch.Address)
            .HasMaxLength(300)
            .IsRequired();
        builder.Property(branch => branch.TimeZoneId)
            .HasColumnType("varchar(64)")
            .HasMaxLength(64)
            .IsUnicode(false);
        builder.Property(branch => branch.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(BranchStatus.Active);
        builder.Property(branch => branch.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(branch => branch.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(branch => branch.Restaurant)
            .WithMany(restaurant => restaurant.Branches)
            .HasForeignKey(branch => new { branch.OrganizationId, branch.RestaurantId })
            .HasPrincipalKey(restaurant => new { restaurant.OrganizationId, restaurant.RestaurantId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_Branch_Restaurant_Organization");
        builder.HasOne(branch => branch.City)
            .WithMany(city => city.Branches)
            .HasForeignKey(branch => branch.CityId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_Branch_PlatformCity");

        builder.HasIndex(branch => new { branch.OrganizationId, branch.RestaurantId, branch.Name })
            .IsUnique()
            .HasDatabaseName("UQ_Branch_Organization_Restaurant_Name");
    }
}
