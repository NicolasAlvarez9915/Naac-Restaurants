using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationRoleConfiguration : IEntityTypeConfiguration<OrganizationRole>
{
    public void Configure(EntityTypeBuilder<OrganizationRole> builder)
    {
        builder.ToTable("OrganizationRole", table =>
            table.HasCheckConstraint(
                "CK_OrganizationRole_AllowedScopeMask",
                "[AllowedScopeMask] IN (2, 4, 6, 8, 10, 12, 14)"));

        builder.HasKey(role => role.RoleId)
            .HasName("PK_OrganizationRole");
        builder.HasAlternateKey(role => new { role.RoleId, role.OrganizationId })
            .HasName("UQ_OrganizationRole_Role_Organization");

        builder.Property(role => role.RoleId)
            .HasColumnType("uniqueidentifier")
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(role => role.OrganizationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(role => role.Code)
            .HasColumnType("varchar(80)")
            .HasMaxLength(80)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(role => role.Name)
            .HasColumnType("nvarchar(120)")
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(role => role.Description)
            .HasColumnType("nvarchar(300)")
            .HasMaxLength(300);
        builder.Property(role => role.ClonedFromTemplateId)
            .HasColumnType("uniqueidentifier");
        builder.Property(role => role.AllowedScopeMask)
            .HasColumnType("tinyint")
            .IsRequired();
        builder.Property(role => role.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(role => role.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(role => role.Organization)
            .WithMany()
            .HasForeignKey(role => role.OrganizationId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationRole_Organization_OrganizationId");
        builder.HasOne(role => role.ClonedFromTemplate)
            .WithMany()
            .HasForeignKey(role => role.ClonedFromTemplateId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationRole_RoleTemplate_ClonedFromTemplateId");

        builder.HasIndex(role => new { role.OrganizationId, role.Code })
            .IsUnique()
            .HasDatabaseName("UQ_OrganizationRole_Organization_Code");
    }
}
