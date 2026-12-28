using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class PlatformAdminInvitationPersistenceModelTests
{
    private readonly IModel _model;

    public PlatformAdminInvitationPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacPlatformAdminInvitationModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void PlatformAdminInvitationMatchesTheGlobalPhysicalSchema()
    {
        var invitation = _model.FindEntityType(typeof(PlatformAdminInvitation))!;

        Assert.Equal("PlatformAdminInvitation", invitation.GetTableName());
        Assert.Equal(
            nameof(PlatformAdminInvitation.PlatformAdminInvitationId),
            Assert.Single(invitation.FindPrimaryKey()!.Properties).Name);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.PlatformAdminInvitationId), "uniqueidentifier", false);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.Email), "nvarchar(256)", false, 256);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.NormalizedEmail), "nvarchar(256)", false, 256);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.DisplayName), "nvarchar(120)", false, 120);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.TokenHash), "binary(32)", false, 32);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.CreatedByUserId), "uniqueidentifier", false);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.CreatedAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.ExpiresAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.AcceptedAtUtc), "datetime2(3)", true);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.AcceptedByUserId), "uniqueidentifier", true);
        AssertColumn(invitation, nameof(PlatformAdminInvitation.RevokedAtUtc), "datetime2(3)", true);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            invitation.FindProperty(nameof(PlatformAdminInvitation.PlatformAdminInvitationId))!
                .GetDefaultValueSql());
        Assert.Equal(
            "SYSUTCDATETIME()",
            invitation.FindProperty(nameof(PlatformAdminInvitation.CreatedAtUtc))!.GetDefaultValueSql());
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_PlatformAdminInvitation_ExpiresAfterCreated"
            && constraint.Sql == "[ExpiresAtUtc] > [CreatedAtUtc]");
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_PlatformAdminInvitation_NotAcceptedAndRevoked"
            && constraint.Sql == "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");

        AssertUniqueIndex(
            invitation,
            "UQ_PlatformAdminInvitation_TokenHash",
            null,
            nameof(PlatformAdminInvitation.TokenHash));
        AssertUniqueIndex(
            invitation,
            "UQ_PlatformAdminInvitation_NormalizedEmail_Unresolved",
            "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL",
            nameof(PlatformAdminInvitation.NormalizedEmail));

        var stateIndex = Assert.Single(invitation.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_PlatformAdminInvitation_State_ExpiresAtUtc");
        Assert.Equal(
            new[]
            {
                nameof(PlatformAdminInvitation.AcceptedAtUtc),
                nameof(PlatformAdminInvitation.RevokedAtUtc),
                nameof(PlatformAdminInvitation.ExpiresAtUtc)
            },
            stateIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, false, true }, stateIndex.IsDescending);

        AssertForeignKey(
            invitation,
            nameof(PlatformAdminInvitation.CreatedByUserId),
            "FK_PlatformAdminInvitation_AspNetUsers_CreatedByUserId",
            required: true);
        AssertForeignKey(
            invitation,
            nameof(PlatformAdminInvitation.AcceptedByUserId),
            "FK_PlatformAdminInvitation_AspNetUsers_AcceptedByUserId",
            required: false);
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

    private static void AssertUniqueIndex(
        IEntityType entity,
        string name,
        string? filter,
        string propertyName)
    {
        var index = Assert.Single(entity.GetIndexes(), item => item.GetDatabaseName() == name);
        Assert.True(index.IsUnique);
        Assert.Equal(filter, index.GetFilter());
        Assert.Equal(propertyName, Assert.Single(index.Properties).Name);
    }

    private static void AssertForeignKey(
        IEntityType entity,
        string propertyName,
        string constraintName,
        bool required)
    {
        var foreignKey = Assert.Single(entity.GetForeignKeys(), item =>
            item.Properties.Select(property => property.Name).SequenceEqual(new[] { propertyName }));
        Assert.Equal(typeof(NaacUser), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(required, foreignKey.IsRequired);
        Assert.Equal(DeleteBehavior.NoAction, foreignKey.DeleteBehavior);
        Assert.Equal(constraintName, foreignKey.GetConstraintName());
    }
}
