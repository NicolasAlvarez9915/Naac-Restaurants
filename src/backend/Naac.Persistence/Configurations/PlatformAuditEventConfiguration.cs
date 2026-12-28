using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class PlatformAuditEventConfiguration : IEntityTypeConfiguration<PlatformAuditEvent>
{
    public void Configure(EntityTypeBuilder<PlatformAuditEvent> builder)
    {
        builder.ToTable("PlatformAuditEvent", table =>
            table.HasCheckConstraint(
                "CK_PlatformAuditEvent_DetailsJson",
                "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1"));

        builder.HasKey(auditEvent => auditEvent.AuditEventId)
            .HasName("PK_PlatformAuditEvent");

        builder.Property(auditEvent => auditEvent.AuditEventId)
            .HasColumnType("uniqueidentifier")
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(auditEvent => auditEvent.ActorUserId)
            .HasColumnType("uniqueidentifier");
        builder.Property(auditEvent => auditEvent.ActionCode)
            .HasColumnType("varchar(100)")
            .HasMaxLength(100)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(auditEvent => auditEvent.SubjectType)
            .HasColumnType("varchar(60)")
            .HasMaxLength(60)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(auditEvent => auditEvent.SubjectId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
        builder.Property(auditEvent => auditEvent.OccurredAtUtc)
            .HasColumnType("datetime2(3)")
            .HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(auditEvent => auditEvent.DetailsJson)
            .HasColumnType("nvarchar(max)");

        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(auditEvent => auditEvent.ActorUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_PlatformAuditEvent_AspNetUsers_ActorUserId");

        builder.HasIndex(auditEvent => new
            {
                auditEvent.OccurredAtUtc,
                auditEvent.AuditEventId
            })
            .IsDescending(true, false)
            .HasDatabaseName("IX_PlatformAuditEvent_OccurredAtUtc_AuditEventId");
        builder.HasIndex(auditEvent => new
            {
                auditEvent.SubjectType,
                auditEvent.SubjectId,
                auditEvent.OccurredAtUtc
            })
            .IsDescending(false, false, true)
            .HasDatabaseName("IX_PlatformAuditEvent_SubjectType_SubjectId_OccurredAtUtc");
    }
}
