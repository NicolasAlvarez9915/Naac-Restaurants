using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationRolePermissionConfiguration
    : IEntityTypeConfiguration<OrganizationRolePermission>
{
    public void Configure(EntityTypeBuilder<OrganizationRolePermission> builder)
    {
        builder.ToTable("OrganizationRolePermission");

        builder.HasKey(grant => new { grant.RoleId, grant.PermissionKey })
            .HasName("PK_OrganizationRolePermission");

        builder.Property(grant => grant.RoleId)
            .HasColumnType("uniqueidentifier");
        builder.Property(grant => grant.PermissionKey)
            .HasColumnType("varchar(100)")
            .HasMaxLength(100)
            .IsUnicode(false)
            .IsRequired();

        builder.HasOne(grant => grant.Role)
            .WithMany(role => role.Permissions)
            .HasForeignKey(grant => grant.RoleId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationRolePermission_OrganizationRole_RoleId");
        builder.HasOne(grant => grant.Permission)
            .WithMany()
            .HasForeignKey(grant => grant.PermissionKey)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationRolePermission_Permission_PermissionKey");
    }
}
