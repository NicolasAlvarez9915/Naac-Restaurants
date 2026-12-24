using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;
using Naac.Persistence.Seed;

namespace Naac.Persistence.Configurations;

internal sealed class RoleTemplateConfiguration : IEntityTypeConfiguration<RoleTemplate>
{
    public void Configure(EntityTypeBuilder<RoleTemplate> builder)
    {
        builder.ToTable("RoleTemplate", table =>
        {
            table.HasCheckConstraint(
                "CK_RoleTemplate_AllowedScopeMask",
                "[AllowedScopeMask] BETWEEN 1 AND 15");
            table.HasCheckConstraint(
                "CK_RoleTemplate_IsReadOnly",
                "[IsReadOnly] = 1");
        });

        builder.HasKey(template => template.RoleTemplateId)
            .HasName("PK_RoleTemplate");

        builder.Property(template => template.RoleTemplateId)
            .HasColumnType("uniqueidentifier");
        builder.Property(template => template.Code)
            .HasColumnType("varchar(80)")
            .HasMaxLength(80)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(template => template.Name)
            .HasColumnType("nvarchar(120)")
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(template => template.Description)
            .HasColumnType("nvarchar(300)")
            .HasMaxLength(300);
        builder.Property(template => template.AllowedScopeMask)
            .HasColumnType("tinyint")
            .IsRequired();
        builder.Property(template => template.IsReadOnly)
            .HasColumnType("bit")
            .HasDefaultValue(true)
            .IsRequired();
        builder.Property(template => template.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(template => template.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasIndex(template => template.Code)
            .IsUnique()
            .HasDatabaseName("UQ_RoleTemplate_Code");

        builder.HasData(RbacCatalogSeeds.RoleTemplates);
    }
}
