using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class BranchCityHistoryConfiguration : IEntityTypeConfiguration<BranchCityHistory>
{
    public void Configure(EntityTypeBuilder<BranchCityHistory> builder)
    {
        builder.ToTable("BranchCityHistory", table =>
            table.HasCheckConstraint(
                "CK_BranchCityHistory_ValidToUtc",
                "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]"));

        builder.HasKey(history => history.BranchCityHistoryId)
            .HasName("PK_BranchCityHistory");

        builder.Property(history => history.BranchCityHistoryId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(history => history.ValidFromUtc)
            .HasColumnType("datetime2(3)");
        builder.Property(history => history.ValidToUtc)
            .HasColumnType("datetime2(3)");
        builder.Property(history => history.ChangedByUserId);
        builder.Property(history => history.Reason)
            .HasMaxLength(500)
            .IsRequired();
        builder.Property(history => history.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(history => history.Branch)
            .WithMany(branch => branch.CityHistory)
            .HasForeignKey(history => new { history.OrganizationId, history.BranchId })
            .HasPrincipalKey(branch => new { branch.OrganizationId, branch.BranchId })
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_BranchCityHistory_Branch_Organization");
        builder.HasOne(history => history.City)
            .WithMany(city => city.BranchCityHistory)
            .HasForeignKey(history => history.CityId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_BranchCityHistory_PlatformCity");
        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(history => history.ChangedByUserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_BranchCityHistory_AspNetUsers_ChangedByUserId");

        builder.HasIndex(history => new
            {
                history.OrganizationId,
                history.BranchId,
                history.ValidFromUtc
            })
            .IsUnique()
            .HasDatabaseName("UQ_BranchCityHistory_Organization_Branch_ValidFrom");
        builder.HasIndex(history => new { history.OrganizationId, history.BranchId })
            .IsUnique()
            .HasFilter("[ValidToUtc] IS NULL")
            .HasDatabaseName("UQ_BranchCityHistory_Current");
    }
}
