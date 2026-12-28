using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationStaffInvitationConfiguration
    : IEntityTypeConfiguration<OrganizationStaffInvitation>
{
    public void Configure(EntityTypeBuilder<OrganizationStaffInvitation> builder)
    {
        builder.ToTable("OrganizationStaffInvitation", table =>
        {
            table.HasCheckConstraint(
                "CK_OrganizationStaffInvitation_ExpiresAfterCreated",
                "[ExpiresAtUtc] > [CreatedAtUtc]");
            table.HasCheckConstraint(
                "CK_OrganizationStaffInvitation_AcceptancePair",
                "([AcceptedAtUtc] IS NULL AND [AcceptedByUserId] IS NULL) "
                + "OR ([AcceptedAtUtc] IS NOT NULL AND [AcceptedByUserId] IS NOT NULL)");
            table.HasCheckConstraint(
                "CK_OrganizationStaffInvitation_NotAcceptedAndRevoked",
                "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");
        });

        builder.HasKey(invitation => new
            {
                invitation.OrganizationId,
                invitation.OrganizationStaffInvitationId
            })
            .HasName("PK_OrganizationStaffInvitation");

        builder.Property(invitation => invitation.OrganizationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(invitation => invitation.OrganizationStaffInvitationId)
            .HasColumnType("uniqueidentifier")
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(invitation => invitation.Email)
            .HasColumnType("nvarchar(256)")
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(invitation => invitation.NormalizedEmail)
            .HasColumnType("nvarchar(256)")
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(invitation => invitation.DisplayName)
            .HasColumnType("nvarchar(120)")
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(invitation => invitation.TokenHash)
            .HasColumnType("binary(32)")
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(invitation => invitation.CreatedByUserId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(invitation => invitation.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(invitation => invitation.ExpiresAtUtc)
            .HasColumnType("datetime2(3)")
            .IsRequired();
        builder.Property(invitation => invitation.AcceptedAtUtc)
            .HasColumnType("datetime2(3)");
        builder.Property(invitation => invitation.AcceptedByUserId)
            .HasColumnType("uniqueidentifier");
        builder.Property(invitation => invitation.RevokedAtUtc)
            .HasColumnType("datetime2(3)");

        builder.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(invitation => invitation.OrganizationId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationStaffInvitation_Organization_OrganizationId");
        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(invitation => invitation.CreatedByUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationStaffInvitation_AspNetUsers_CreatedByUserId");
        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(invitation => invitation.AcceptedByUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationStaffInvitation_AspNetUsers_AcceptedByUserId");

        builder.HasIndex(invitation => new
            {
                invitation.OrganizationId,
                invitation.TokenHash
            })
            .IsUnique()
            .HasDatabaseName("UQ_OrganizationStaffInvitation_Organization_TokenHash");
        builder.HasIndex(invitation => new
            {
                invitation.OrganizationId,
                invitation.NormalizedEmail
            })
            .IsUnique()
            .HasFilter("[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL")
            .HasDatabaseName("UQ_OrganizationStaffInvitation_Organization_NormalizedEmail_Unresolved");
        builder.HasIndex(invitation => new
            {
                invitation.OrganizationId,
                invitation.AcceptedAtUtc,
                invitation.RevokedAtUtc,
                invitation.ExpiresAtUtc
            })
            .IsDescending(false, false, false, true)
            .HasDatabaseName("IX_OrganizationStaffInvitation_State_ExpiresAtUtc");
    }
}
