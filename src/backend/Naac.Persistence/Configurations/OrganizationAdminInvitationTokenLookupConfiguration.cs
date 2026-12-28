using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationAdminInvitationTokenLookupConfiguration
    : IEntityTypeConfiguration<OrganizationAdminInvitationTokenLookup>
{
    public void Configure(EntityTypeBuilder<OrganizationAdminInvitationTokenLookup> builder)
    {
        builder.ToTable("OrganizationAdminInvitationTokenLookup");
        builder.HasKey(lookup => lookup.TokenHash)
            .HasName("PK_OrganizationAdminInvitationTokenLookup");

        builder.Property(lookup => lookup.TokenHash)
            .HasColumnType("binary(32)")
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(lookup => lookup.OrganizationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(lookup => lookup.OrganizationAdminInvitationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();

        builder.HasOne<OrganizationAdminInvitation>()
            .WithMany()
            .HasForeignKey(lookup => new
            {
                lookup.OrganizationId,
                lookup.OrganizationAdminInvitationId
            })
            .HasPrincipalKey(invitation => new
            {
                invitation.OrganizationId,
                invitation.OrganizationAdminInvitationId
            })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName(
                "FK_OrganizationAdminInvitationTokenLookup_OrganizationAdminInvitation");
    }
}
