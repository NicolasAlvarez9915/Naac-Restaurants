using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;
using Naac.Persistence.Seed;

namespace Naac.Persistence.Configurations;

internal sealed class RoleTemplatePermissionConfiguration
    : IEntityTypeConfiguration<RoleTemplatePermission>
{
    public void Configure(EntityTypeBuilder<RoleTemplatePermission> builder)
    {
        builder.ToTable("RoleTemplatePermission");

        builder.HasKey(grant => new { grant.RoleTemplateId, grant.PermissionKey })
            .HasName("PK_RoleTemplatePermission");

        builder.Property(grant => grant.RoleTemplateId)
            .HasColumnType("uniqueidentifier");
        builder.Property(grant => grant.PermissionKey)
            .HasColumnType("varchar(100)")
            .HasMaxLength(100)
            .IsUnicode(false);

        builder.HasOne(grant => grant.RoleTemplate)
            .WithMany(template => template.RoleTemplatePermissions)
            .HasForeignKey(grant => grant.RoleTemplateId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_RoleTemplatePermission_RoleTemplate_RoleTemplateId");
        builder.HasOne(grant => grant.Permission)
            .WithMany(permission => permission.RoleTemplatePermissions)
            .HasForeignKey(grant => grant.PermissionKey)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_RoleTemplatePermission_Permission_PermissionKey");

        builder.HasData(RbacCatalogSeeds.RoleTemplatePermissions);
    }
}
