using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class NaacUserConfiguration : IEntityTypeConfiguration<NaacUser>
{
    public void Configure(EntityTypeBuilder<NaacUser> builder)
    {
        builder.ToTable("AspNetUsers", table =>
            table.HasCheckConstraint("CK_AspNetUsers_Status", "[Status] IN (1, 2, 3)"));

        builder.Property(user => user.UserName)
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(user => user.NormalizedUserName)
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(user => user.Email)
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(user => user.NormalizedEmail)
            .HasMaxLength(256)
            .IsRequired();
        builder.Property(user => user.DisplayName)
            .HasMaxLength(120)
            .IsRequired();
        builder.Property(user => user.Status)
            .HasColumnType("tinyint")
            .HasDefaultValue(NaacUserStatus.Active);
        builder.Property(user => user.CreatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(user => user.UpdatedAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasIndex(user => user.NormalizedEmail)
            .IsUnique()
            .HasDatabaseName("EmailIndex");
    }
}
