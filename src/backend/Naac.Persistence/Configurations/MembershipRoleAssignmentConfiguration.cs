using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class MembershipRoleAssignmentConfiguration
    : IEntityTypeConfiguration<MembershipRoleAssignment>
{
    public void Configure(EntityTypeBuilder<MembershipRoleAssignment> builder)
    {
        builder.ToTable("MembershipRoleAssignment", table =>
        {
            table.HasCheckConstraint(
                "CK_MembershipRoleAssignment_ScopeType",
                "[ScopeType] IN (2, 4, 8)");
            table.HasCheckConstraint(
                "CK_MembershipRoleAssignment_ScopeShape",
                "([ScopeType] = 2 AND [RestaurantId] IS NULL AND [BranchId] IS NULL) OR "
                + "([ScopeType] = 4 AND [RestaurantId] IS NOT NULL AND [BranchId] IS NULL) OR "
                + "([ScopeType] = 8 AND [RestaurantId] IS NULL AND [BranchId] IS NOT NULL)");
        });

        builder.HasKey(assignment => assignment.AssignmentId)
            .HasName("PK_MembershipRoleAssignment");

        builder.Property(assignment => assignment.AssignmentId)
            .HasColumnType("uniqueidentifier")
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(assignment => assignment.MembershipId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.OrganizationId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.RoleId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.ScopeType)
            .HasColumnType("tinyint")
            .IsRequired();
        builder.Property(assignment => assignment.RestaurantId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.BranchId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.AssignedByUserId)
            .HasColumnType("uniqueidentifier");
        builder.Property(assignment => assignment.AssignedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(assignment => assignment.Membership)
            .WithMany(membership => membership.RoleAssignments)
            .HasForeignKey(assignment => new { assignment.MembershipId, assignment.OrganizationId })
            .HasPrincipalKey(membership => new { membership.MembershipId, membership.OrganizationId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_MembershipRoleAssignment_OrganizationMembership_Membership_Organization");
        builder.HasOne(assignment => assignment.Role)
            .WithMany()
            .HasForeignKey(assignment => new { assignment.RoleId, assignment.OrganizationId })
            .HasPrincipalKey(role => new { role.RoleId, role.OrganizationId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_MembershipRoleAssignment_OrganizationRole_Role_Organization");
        builder.HasOne<Restaurant>()
            .WithMany()
            .HasForeignKey(assignment => new { assignment.OrganizationId, assignment.RestaurantId })
            .HasPrincipalKey(restaurant => new { restaurant.OrganizationId, restaurant.RestaurantId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_MembershipRoleAssignment_Restaurant_Organization_Restaurant");
        builder.HasOne<Branch>()
            .WithMany()
            .HasForeignKey(assignment => new { assignment.OrganizationId, assignment.BranchId })
            .HasPrincipalKey(branch => new { branch.OrganizationId, branch.BranchId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_MembershipRoleAssignment_Branch_Organization_Branch");
        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(assignment => assignment.AssignedByUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_MembershipRoleAssignment_AspNetUsers_AssignedByUserId");

        builder.HasIndex(assignment => new
            {
                assignment.MembershipId,
                assignment.RoleId,
                assignment.OrganizationId
            })
            .IsUnique()
            .HasFilter("[ScopeType] = 2")
            .HasDatabaseName("UQ_MembershipRoleAssignment_OrganizationScope");
        builder.HasIndex(assignment => new
            {
                assignment.MembershipId,
                assignment.RoleId,
                assignment.OrganizationId,
                assignment.RestaurantId
            })
            .IsUnique()
            .HasFilter("[ScopeType] = 4")
            .HasDatabaseName("UQ_MembershipRoleAssignment_RestaurantScope");
        builder.HasIndex(assignment => new
            {
                assignment.MembershipId,
                assignment.RoleId,
                assignment.OrganizationId,
                assignment.BranchId
            })
            .IsUnique()
            .HasFilter("[ScopeType] = 8")
            .HasDatabaseName("UQ_MembershipRoleAssignment_BranchScope");
        builder.HasIndex(assignment => new { assignment.OrganizationId, assignment.ScopeType })
            .HasDatabaseName("IX_MembershipRoleAssignment_Organization_ScopeType");
        builder.HasIndex(assignment => new { assignment.MembershipId, assignment.ScopeType })
            .HasDatabaseName("IX_MembershipRoleAssignment_Membership_ScopeType");
    }
}
