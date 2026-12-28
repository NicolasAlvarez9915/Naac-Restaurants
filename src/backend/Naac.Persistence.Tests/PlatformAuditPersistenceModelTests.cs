using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class PlatformAuditPersistenceModelTests
{
    private readonly IModel _model;

    public PlatformAuditPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacPlatformAuditModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void PlatformAuditEventMatchesTheGlobalPhysicalSchema()
    {
        var audit = _model.FindEntityType(typeof(PlatformAuditEvent))!;

        Assert.Equal("PlatformAuditEvent", audit.GetTableName());
        Assert.Equal(
            nameof(PlatformAuditEvent.AuditEventId),
            Assert.Single(audit.FindPrimaryKey()!.Properties).Name);
        AssertColumn(audit, nameof(PlatformAuditEvent.AuditEventId), "uniqueidentifier", nullable: false);
        AssertColumn(audit, nameof(PlatformAuditEvent.ActorUserId), "uniqueidentifier", nullable: true);
        AssertColumn(audit, nameof(PlatformAuditEvent.ActionCode), "varchar(100)", nullable: false, maxLength: 100);
        AssertColumn(audit, nameof(PlatformAuditEvent.SubjectType), "varchar(60)", nullable: false, maxLength: 60);
        AssertColumn(audit, nameof(PlatformAuditEvent.SubjectId), "uniqueidentifier", nullable: false);
        AssertColumn(audit, nameof(PlatformAuditEvent.OccurredAtUtc), "datetime2(3)", nullable: false);
        AssertColumn(audit, nameof(PlatformAuditEvent.DetailsJson), "nvarchar(max)", nullable: true);
        Assert.Null(audit.FindProperty("OrganizationId"));
        Assert.Equal(
            "NEWSEQUENTIALID()",
            audit.FindProperty(nameof(PlatformAuditEvent.AuditEventId))!.GetDefaultValueSql());
        Assert.Equal(
            "SYSUTCDATETIME()",
            audit.FindProperty(nameof(PlatformAuditEvent.OccurredAtUtc))!.GetDefaultValueSql());
        Assert.Contains(audit.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_PlatformAuditEvent_DetailsJson"
            && constraint.Sql == "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1");

        var chronologicalIndex = Assert.Single(audit.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_PlatformAuditEvent_OccurredAtUtc_AuditEventId");
        Assert.Equal(
            new[]
            {
                nameof(PlatformAuditEvent.OccurredAtUtc),
                nameof(PlatformAuditEvent.AuditEventId)
            },
            chronologicalIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { true, false }, chronologicalIndex.IsDescending);

        var subjectIndex = Assert.Single(audit.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_PlatformAuditEvent_SubjectType_SubjectId_OccurredAtUtc");
        Assert.Equal(
            new[]
            {
                nameof(PlatformAuditEvent.SubjectType),
                nameof(PlatformAuditEvent.SubjectId),
                nameof(PlatformAuditEvent.OccurredAtUtc)
            },
            subjectIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, false, true }, subjectIndex.IsDescending);

        var actor = Assert.Single(audit.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(NaacUser));
        Assert.Equal(nameof(PlatformAuditEvent.ActorUserId), Assert.Single(actor.Properties).Name);
        Assert.False(actor.IsRequired);
        Assert.Equal(DeleteBehavior.NoAction, actor.DeleteBehavior);
        Assert.Equal(
            "FK_PlatformAuditEvent_AspNetUsers_ActorUserId",
            actor.GetConstraintName());
    }

    private static void AssertColumn(
        IEntityType entity,
        string propertyName,
        string columnType,
        bool nullable,
        int? maxLength = null)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal(columnType, property.GetColumnType());
        Assert.Equal(nullable, property.IsNullable);
        if (maxLength is not null)
        {
            Assert.Equal(maxLength, property.GetMaxLength());
        }
    }
}
