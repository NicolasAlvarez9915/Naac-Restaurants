using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class OrganizationAdminInvitationPersistenceModelTests
{
    private readonly IModel _model;

    public OrganizationAdminInvitationPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacOrganizationAdminInvitationModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void OrganizationAdminInvitationMatchesTenantPhysicalSchema()
    {
        var invitation = _model.FindEntityType(typeof(OrganizationAdminInvitation))!;
        Assert.Equal("OrganizationAdminInvitation", invitation.GetTableName());
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAdminInvitation.OrganizationId),
                nameof(OrganizationAdminInvitation.OrganizationAdminInvitationId)
            },
            invitation.FindPrimaryKey()!.Properties.Select(property => property.Name));
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.OrganizationId), "uniqueidentifier", false);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.OrganizationAdminInvitationId), "uniqueidentifier", false);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.Email), "nvarchar(256)", false, 256);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.NormalizedEmail), "nvarchar(256)", false, 256);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.DisplayName), "nvarchar(120)", false, 120);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.TokenHash), "binary(32)", false, 32);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.CreatedByUserId), "uniqueidentifier", false);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.CreatedAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.ExpiresAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.AcceptedAtUtc), "datetime2(3)", true);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.AcceptedByUserId), "uniqueidentifier", true);
        AssertColumn(invitation, nameof(OrganizationAdminInvitation.RevokedAtUtc), "datetime2(3)", true);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            invitation.FindProperty(
                nameof(OrganizationAdminInvitation.OrganizationAdminInvitationId))!
                .GetDefaultValueSql());
        Assert.Equal(
            "SYSUTCDATETIME()",
            invitation.FindProperty(nameof(OrganizationAdminInvitation.CreatedAtUtc))!
                .GetDefaultValueSql());
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationAdminInvitation_ExpiresAfterCreated"
            && constraint.Sql == "[ExpiresAtUtc] > [CreatedAtUtc]");
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationAdminInvitation_NotAcceptedAndRevoked"
            && constraint.Sql == "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");

        AssertUniqueIndex(
            invitation,
            "UQ_OrganizationAdminInvitation_Organization_TokenHash",
            null,
            nameof(OrganizationAdminInvitation.OrganizationId),
            nameof(OrganizationAdminInvitation.TokenHash));
        AssertUniqueIndex(
            invitation,
            "UQ_OrganizationAdminInvitation_Organization_Unresolved",
            "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL",
            nameof(OrganizationAdminInvitation.OrganizationId));
        var stateIndex = Assert.Single(invitation.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_OrganizationAdminInvitation_State_ExpiresAtUtc");
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAdminInvitation.OrganizationId),
                nameof(OrganizationAdminInvitation.AcceptedAtUtc),
                nameof(OrganizationAdminInvitation.RevokedAtUtc),
                nameof(OrganizationAdminInvitation.ExpiresAtUtc)
            },
            stateIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, false, false, true }, stateIndex.IsDescending);

        AssertSingleColumnForeignKey(
            invitation,
            typeof(Organization),
            nameof(OrganizationAdminInvitation.OrganizationId),
            "FK_OrganizationAdminInvitation_Organization_OrganizationId",
            required: true);
        AssertSingleColumnForeignKey(
            invitation,
            typeof(NaacUser),
            nameof(OrganizationAdminInvitation.CreatedByUserId),
            "FK_OrganizationAdminInvitation_AspNetUsers_CreatedByUserId",
            required: true);
        AssertSingleColumnForeignKey(
            invitation,
            typeof(NaacUser),
            nameof(OrganizationAdminInvitation.AcceptedByUserId),
            "FK_OrganizationAdminInvitation_AspNetUsers_AcceptedByUserId",
            required: false);
    }

    [Fact]
    public void OpaqueLookupUsesHashKeyAndCompositeInvitationForeignKey()
    {
        var lookup = _model.FindEntityType(typeof(OrganizationAdminInvitationTokenLookup))!;
        Assert.Equal("OrganizationAdminInvitationTokenLookup", lookup.GetTableName());
        Assert.Equal(
            nameof(OrganizationAdminInvitationTokenLookup.TokenHash),
            Assert.Single(lookup.FindPrimaryKey()!.Properties).Name);
        AssertColumn(lookup, nameof(OrganizationAdminInvitationTokenLookup.TokenHash), "binary(32)", false, 32);
        AssertColumn(lookup, nameof(OrganizationAdminInvitationTokenLookup.OrganizationId), "uniqueidentifier", false);
        AssertColumn(
            lookup,
            nameof(OrganizationAdminInvitationTokenLookup.OrganizationAdminInvitationId),
            "uniqueidentifier",
            false);

        var invitationForeignKey = Assert.Single(lookup.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrganizationAdminInvitation));
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAdminInvitationTokenLookup.OrganizationId),
                nameof(OrganizationAdminInvitationTokenLookup.OrganizationAdminInvitationId)
            },
            invitationForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            new[]
            {
                nameof(OrganizationAdminInvitation.OrganizationId),
                nameof(OrganizationAdminInvitation.OrganizationAdminInvitationId)
            },
            invitationForeignKey.PrincipalKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, invitationForeignKey.DeleteBehavior);
        Assert.Equal(
            "FK_OrganizationAdminInvitationTokenLookup_OrganizationAdminInvitation",
            invitationForeignKey.GetConstraintName());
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
        params string[] properties)
    {
        var index = Assert.Single(entity.GetIndexes(), item => item.GetDatabaseName() == name);
        Assert.True(index.IsUnique);
        Assert.Equal(filter, index.GetFilter());
        Assert.Equal(properties, index.Properties.Select(property => property.Name));
    }

    private static void AssertSingleColumnForeignKey(
        IEntityType entity,
        Type principalType,
        string propertyName,
        string constraintName,
        bool required)
    {
        var foreignKey = Assert.Single(entity.GetForeignKeys(), item =>
            item.PrincipalEntityType.ClrType == principalType
            && item.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { propertyName }));
        Assert.Equal(required, foreignKey.IsRequired);
        Assert.Equal(DeleteBehavior.NoAction, foreignKey.DeleteBehavior);
        Assert.Equal(constraintName, foreignKey.GetConstraintName());
    }
}
