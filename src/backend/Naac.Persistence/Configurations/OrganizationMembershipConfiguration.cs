using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationMembershipConfiguration : IEntityTypeConfiguration<OrganizationMembership>
{
    public void Configure(EntityTypeBuilder<OrganizationMembership> builder)
    {
        builder.ToTable("OrganizationMembership", table =>
        {
            table.HasCheckConstraint(
                "CK_OrganizationMembership_Status",
                "[Status] IN (1, 2, 3)");
            table.HasCheckConstraint(
                "CK_OrganizationMembership_RevokedAtUtc",
                "([Status] = 3 AND [RevokedAtUtc] IS NOT NULL) OR ([Status] IN (1, 2) AND [RevokedAtUtc] IS NULL)");
        });

        builder.HasKey(membership => membership.MembershipId)
            .HasName("PK_OrganizationMembership");
        builder.HasAlternateKey(membership => new { membership.MembershipId, membership.OrganizationId })
            .HasName("UQ_OrganizationMembership_Membership_Organization");

        builder.Property(membership => membership.MembershipId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(membership => membership.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(OrganizationMembershipStatus.Active);
        builder.Property(membership => membership.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(membership => membership.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(membership => membership.RevokedAtUtc)
            .HasColumnType("datetime2(3)");

        builder.HasOne(membership => membership.User)
            .WithMany()
            .HasForeignKey(membership => membership.UserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationMembership_AspNetUsers_UserId");
        builder.HasOne(membership => membership.Organization)
            .WithMany()
            .HasForeignKey(membership => membership.OrganizationId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationMembership_Organization_OrganizationId");

        builder.HasIndex(membership => new { membership.UserId, membership.OrganizationId })
            .IsUnique()
            .HasDatabaseName("UQ_OrganizationMembership_User_Organization");
        builder.HasIndex(membership => new { membership.OrganizationId, membership.Status })
            .HasDatabaseName("IX_OrganizationMembership_Organization_Status");
        builder.HasIndex(membership => new { membership.UserId, membership.Status })
            .HasDatabaseName("IX_OrganizationMembership_User_Status");
    }
}
