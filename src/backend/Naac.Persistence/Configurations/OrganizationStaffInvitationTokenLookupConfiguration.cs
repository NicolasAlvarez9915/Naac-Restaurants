using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationStaffInvitationTokenLookupConfiguration
    : IEntityTypeConfiguration<OrganizationStaffInvitationTokenLookup>
{
    public void Configure(EntityTypeBuilder<OrganizationStaffInvitationTokenLookup> builder)
    {
        builder.ToTable("OrganizationStaffInvitationTokenLookup");
        builder.HasKey(lookup => lookup.TokenHash)
            .HasName("PK_OrganizationStaffInvitationTokenLookup");

        builder.Property(lookup => lookup.TokenHash)
            .HasColumnType("binary(32)")
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(lookup => lookup.OrganizationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(lookup => lookup.OrganizationStaffInvitationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();

        builder.HasOne<OrganizationStaffInvitation>()
            .WithMany()
            .HasForeignKey(lookup => new
            {
                lookup.OrganizationId,
                lookup.OrganizationStaffInvitationId
            })
            .HasPrincipalKey(invitation => new
            {
                invitation.OrganizationId,
                invitation.OrganizationStaffInvitationId
            })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName(
                "FK_OrganizationStaffInvitationTokenLookup_OrganizationStaffInvitation");
    }
}
