using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class UserPlatformRoleTemplateAssignmentConfiguration
    : IEntityTypeConfiguration<UserPlatformRoleTemplateAssignment>
{
    public void Configure(EntityTypeBuilder<UserPlatformRoleTemplateAssignment> builder)
    {
        builder.ToTable("UserPlatformRoleTemplateAssignment");

        builder.HasKey(assignment => new { assignment.UserId, assignment.RoleTemplateId })
            .HasName("PK_UserPlatformRoleTemplateAssignment");

        builder.Property(assignment => assignment.UserId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.RoleTemplateId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.AssignedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(assignment => assignment.AssignedByUserId)
            .HasColumnType("uniqueidentifier");

        builder.HasOne(assignment => assignment.User)
            .WithMany()
            .HasForeignKey(assignment => assignment.UserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_UserPlatformRoleTemplateAssignment_AspNetUsers_UserId");
        builder.HasOne(assignment => assignment.RoleTemplate)
            .WithMany()
            .HasForeignKey(assignment => assignment.RoleTemplateId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_UserPlatformRoleTemplateAssignment_RoleTemplate_RoleTemplateId");
        builder.HasOne(assignment => assignment.AssignedByUser)
            .WithMany()
            .HasForeignKey(assignment => assignment.AssignedByUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_UserPlatformRoleTemplateAssignment_AspNetUsers_AssignedByUserId");
    }
}
