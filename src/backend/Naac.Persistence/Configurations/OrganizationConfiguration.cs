using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("Organization", table =>
            table.HasCheckConstraint("CK_Organization_Status", "[Status] IN (0, 1, 2, 3)"));

        builder.HasKey(organization => organization.OrganizationId).HasName("PK_Organization");

        builder.Property(organization => organization.OrganizationId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(organization => organization.LegalName)
            .HasMaxLength(200)
            .IsRequired();
        builder.Property(organization => organization.CommercialName)
            .HasMaxLength(200);
        builder.Property(organization => organization.TaxIdentifier)
            .HasMaxLength(32);
        builder.Property(organization => organization.TimeZoneId)
            .HasColumnType("varchar(64)")
            .HasMaxLength(64)
            .IsUnicode(false)
            .HasDefaultValue("America/Bogota")
            .IsRequired();
        builder.Property(organization => organization.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(OrganizationStatus.PendingSetup);
        builder.Property(organization => organization.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(organization => organization.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
    }
}
