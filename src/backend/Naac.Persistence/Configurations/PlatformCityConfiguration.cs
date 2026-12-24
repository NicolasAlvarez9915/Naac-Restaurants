using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class PlatformCityConfiguration : IEntityTypeConfiguration<PlatformCity>
{
    public void Configure(EntityTypeBuilder<PlatformCity> builder)
    {
        builder.ToTable("PlatformCity", table =>
            table.HasCheckConstraint("CK_PlatformCity_Status", "[Status] IN (1, 2)"));

        builder.HasKey(city => city.CityId).HasName("PK_PlatformCity");

        builder.Property(city => city.CityId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(city => city.CountryCode)
            .HasColumnType("char(2)")
            .HasDefaultValue("CO")
            .IsFixedLength();
        builder.Property(city => city.DepartmentName)
            .HasMaxLength(100)
            .IsRequired();
        builder.Property(city => city.Name)
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(city => city.OfficialCode)
            .HasColumnType("varchar(12)")
            .HasMaxLength(12)
            .IsUnicode(false);
        builder.Property(city => city.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(PlatformCityStatus.Active);
        builder.Property(city => city.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(city => city.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasIndex(city => new { city.CountryCode, city.DepartmentName, city.Name })
            .IsUnique()
            .HasDatabaseName("UQ_PlatformCity_Country_Department_Name");
        builder.HasIndex(city => new { city.CountryCode, city.OfficialCode })
            .IsUnique()
            .HasFilter("[OfficialCode] IS NOT NULL")
            .HasDatabaseName("UQ_PlatformCity_Country_OfficialCode");
    }
}
