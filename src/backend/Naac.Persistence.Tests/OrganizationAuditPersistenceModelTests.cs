using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class OrganizationAuditPersistenceModelTests
{
    private readonly IModel _model;

    public OrganizationAuditPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacAuditModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void OrganizationAuditEventMatchesPhysicalSchema()
    {
        var audit = _model.FindEntityType(typeof(OrganizationAuditEvent))!;

        Assert.Equal("OrganizationAuditEvent", audit.GetTableName());
        Assert.Equal(
            nameof(OrganizationAuditEvent.AuditEventId),
            Assert.Single(audit.FindPrimaryKey()!.Properties).Name);
        AssertColumn(audit, nameof(OrganizationAuditEvent.AuditEventId), "uniqueidentifier", nullable: false);
        AssertColumn(audit, nameof(OrganizationAuditEvent.OrganizationId), "uniqueidentifier", nullable: false);
        AssertColumn(audit, nameof(OrganizationAuditEvent.ActorUserId), "uniqueidentifier", nullable: true);
        AssertColumn(audit, nameof(OrganizationAuditEvent.ActionCode), "varchar(100)", nullable: false, maxLength: 100);
        AssertColumn(audit, nameof(OrganizationAuditEvent.SubjectType), "varchar(60)", nullable: false, maxLength: 60);
        AssertColumn(audit, nameof(OrganizationAuditEvent.SubjectId), "uniqueidentifier", nullable: false);
        AssertColumn(audit, nameof(OrganizationAuditEvent.OccurredAtUtc), "datetime2(3)", nullable: false);
        AssertColumn(audit, nameof(OrganizationAuditEvent.DetailsJson), "nvarchar(max)", nullable: true);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            audit.FindProperty(nameof(OrganizationAuditEvent.AuditEventId))!.GetDefaultValueSql());
        Assert.Equal(
            "SYSUTCDATETIME()",
            audit.FindProperty(nameof(OrganizationAuditEvent.OccurredAtUtc))!.GetDefaultValueSql());
        Assert.Contains(audit.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationAuditEvent_DetailsJson"
            && constraint.Sql == "[DetailsJson] IS NULL OR ISJSON([DetailsJson]) = 1");
        var chronologicalIndex = Assert.Single(audit.GetIndexes(), index =>
            index.GetDatabaseName()
                == "IX_OrganizationAuditEvent_Organization_OccurredAtUtc_AuditEventId");
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAuditEvent.OrganizationId),
                nameof(OrganizationAuditEvent.OccurredAtUtc),
                nameof(OrganizationAuditEvent.AuditEventId)
            },
            chronologicalIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, true, false }, chronologicalIndex.IsDescending);

        var subjectIndex = Assert.Single(audit.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_OrganizationAuditEvent_Organization_Subject_OccurredAtUtc");
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAuditEvent.OrganizationId),
                nameof(OrganizationAuditEvent.SubjectType),
                nameof(OrganizationAuditEvent.SubjectId),
                nameof(OrganizationAuditEvent.OccurredAtUtc)
            },
            subjectIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, false, false, true }, subjectIndex.IsDescending);

        AssertForeignKey(
            audit,
            typeof(Organization),
            "FK_OrganizationAuditEvent_Organization_OrganizationId",
            nameof(OrganizationAuditEvent.OrganizationId));
        AssertForeignKey(
            audit,
            typeof(NaacUser),
            "FK_OrganizationAuditEvent_AspNetUsers_ActorUserId",
            nameof(OrganizationAuditEvent.ActorUserId));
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

    private static void AssertForeignKey(
        IEntityType entity,
        Type principalType,
        string name,
        params string[] foreignKeyProperties)
    {
        var foreignKey = Assert.Single(entity.GetForeignKeys(), item =>
            item.PrincipalEntityType.ClrType == principalType
            && item.GetConstraintName() == name);
        Assert.Equal(foreignKeyProperties, foreignKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, foreignKey.DeleteBehavior);
    }
}
