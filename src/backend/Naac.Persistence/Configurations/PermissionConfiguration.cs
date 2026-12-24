using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;
using Naac.Persistence.Seed;

namespace Naac.Persistence.Configurations;

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("Permission");

        builder.HasKey(permission => permission.PermissionKey)
            .HasName("PK_Permission");

        builder.Property(permission => permission.PermissionKey)
            .HasColumnType("varchar(100)")
            .HasMaxLength(100)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(permission => permission.ModuleCode)
            .HasColumnType("varchar(40)")
            .HasMaxLength(40)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(permission => permission.Description)
            .HasColumnType("nvarchar(300)")
            .HasMaxLength(300)
            .IsRequired();
        builder.Property(permission => permission.IsP1)
            .HasColumnType("bit")
            .HasDefaultValue(false)
            .IsRequired();

        builder.HasData(RbacCatalogSeeds.Permissions);
    }
}
