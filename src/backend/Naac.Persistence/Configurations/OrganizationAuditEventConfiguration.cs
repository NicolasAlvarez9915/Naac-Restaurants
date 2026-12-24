using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrganizationAuditEventConfiguration
    : IEntityTypeConfiguration<OrganizationAuditEvent>
{
    public void Configure(EntityTypeBuilder<OrganizationAuditEvent> builder)
    {
        builder.ToTable("OrganizationAuditEvent", table =>
            table.HasCheckConstraint(
                "CK_OrganizationAuditEvent_DetailsJson",
                "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1"));

        builder.HasKey(auditEvent => auditEvent.AuditEventId)
            .HasName("PK_OrganizationAuditEvent");

        builder.Property(auditEvent => auditEvent.AuditEventId)
            .HasColumnType("uniqueidentifier")
            .HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(auditEvent => auditEvent.OrganizationId)
            .HasColumnType("uniqueidentifier")
            .IsRequired();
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

        builder.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(auditEvent => auditEvent.OrganizationId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationAuditEvent_Organization_OrganizationId");
        builder.HasOne<NaacUser>()
            .WithMany()
            .HasForeignKey(auditEvent => auditEvent.ActorUserId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_OrganizationAuditEvent_AspNetUsers_ActorUserId");

        builder.HasIndex(auditEvent => new
            {
                auditEvent.OrganizationId,
                auditEvent.OccurredAtUtc,
                auditEvent.AuditEventId
            })
            .IsDescending(false, true, false)
            .HasDatabaseName("IX_OrganizationAuditEvent_Organization_OccurredAtUtc_AuditEventId");
        builder.HasIndex(auditEvent => new
            {
                auditEvent.OrganizationId,
                auditEvent.SubjectType,
                auditEvent.SubjectId,
                auditEvent.OccurredAtUtc
            })
            .IsDescending(false, false, false, true)
            .HasDatabaseName("IX_OrganizationAuditEvent_Organization_Subject_OccurredAtUtc");

    }
}
