using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class OrganizationStaffInvitationPersistenceModelTests
{
    private readonly IModel _model;

    public OrganizationStaffInvitationPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacOrganizationStaffInvitationModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void OrganizationStaffInvitationMatchesApprovedTenantSchema()
    {
        var invitation = _model.FindEntityType(typeof(OrganizationStaffInvitation))!;
        Assert.Equal("OrganizationStaffInvitation", invitation.GetTableName());
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitation.OrganizationId),
                nameof(OrganizationStaffInvitation.OrganizationStaffInvitationId)
            },
            invitation.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitation.AcceptedAtUtc),
                nameof(OrganizationStaffInvitation.AcceptedByUserId),
                nameof(OrganizationStaffInvitation.CreatedAtUtc),
                nameof(OrganizationStaffInvitation.CreatedByUserId),
                nameof(OrganizationStaffInvitation.DisplayName),
                nameof(OrganizationStaffInvitation.Email),
                nameof(OrganizationStaffInvitation.ExpiresAtUtc),
                nameof(OrganizationStaffInvitation.NormalizedEmail),
                nameof(OrganizationStaffInvitation.OrganizationId),
                nameof(OrganizationStaffInvitation.OrganizationStaffInvitationId),
                nameof(OrganizationStaffInvitation.RevokedAtUtc),
                nameof(OrganizationStaffInvitation.TokenHash)
            }.Order(),
            invitation.GetProperties().Select(property => property.Name).Order());

        AssertColumn(invitation, nameof(OrganizationStaffInvitation.OrganizationId), "uniqueidentifier", false);
        AssertColumn(
            invitation,
            nameof(OrganizationStaffInvitation.OrganizationStaffInvitationId),
            "uniqueidentifier",
            false);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.Email), "nvarchar(256)", false, 256);
        AssertColumn(
            invitation,
            nameof(OrganizationStaffInvitation.NormalizedEmail),
            "nvarchar(256)",
            false,
            256);
        AssertColumn(
            invitation,
            nameof(OrganizationStaffInvitation.DisplayName),
            "nvarchar(120)",
            false,
            120);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.TokenHash), "binary(32)", false, 32);
        AssertColumn(
            invitation,
            nameof(OrganizationStaffInvitation.CreatedByUserId),
            "uniqueidentifier",
            false);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.CreatedAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.ExpiresAtUtc), "datetime2(3)", false);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.AcceptedAtUtc), "datetime2(3)", true);
        AssertColumn(
            invitation,
            nameof(OrganizationStaffInvitation.AcceptedByUserId),
            "uniqueidentifier",
            true);
        AssertColumn(invitation, nameof(OrganizationStaffInvitation.RevokedAtUtc), "datetime2(3)", true);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            invitation.FindProperty(
                nameof(OrganizationStaffInvitation.OrganizationStaffInvitationId))!
                .GetDefaultValueSql());
        Assert.Equal(
            "SYSUTCDATETIME()",
            invitation.FindProperty(nameof(OrganizationStaffInvitation.CreatedAtUtc))!
                .GetDefaultValueSql());

        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationStaffInvitation_ExpiresAfterCreated"
            && constraint.Sql == "[ExpiresAtUtc] > [CreatedAtUtc]");
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationStaffInvitation_AcceptancePair"
            && constraint.Sql == "([AcceptedAtUtc] IS NULL AND [AcceptedByUserId] IS NULL) "
                + "OR ([AcceptedAtUtc] IS NOT NULL AND [AcceptedByUserId] IS NOT NULL)");
        Assert.Contains(invitation.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationStaffInvitation_NotAcceptedAndRevoked"
            && constraint.Sql == "[AcceptedAtUtc] IS NULL OR [RevokedAtUtc] IS NULL");

        AssertUniqueIndex(
            invitation,
            "UQ_OrganizationStaffInvitation_Organization_TokenHash",
            null,
            nameof(OrganizationStaffInvitation.OrganizationId),
            nameof(OrganizationStaffInvitation.TokenHash));
        AssertUniqueIndex(
            invitation,
            "UQ_OrganizationStaffInvitation_Organization_NormalizedEmail_Unresolved",
            "[AcceptedAtUtc] IS NULL AND [RevokedAtUtc] IS NULL",
            nameof(OrganizationStaffInvitation.OrganizationId),
            nameof(OrganizationStaffInvitation.NormalizedEmail));

        var stateIndex = Assert.Single(invitation.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_OrganizationStaffInvitation_State_ExpiresAtUtc");
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitation.OrganizationId),
                nameof(OrganizationStaffInvitation.AcceptedAtUtc),
                nameof(OrganizationStaffInvitation.RevokedAtUtc),
                nameof(OrganizationStaffInvitation.ExpiresAtUtc)
            },
            stateIndex.Properties.Select(property => property.Name));
        Assert.Equal(new[] { false, false, false, true }, stateIndex.IsDescending);

        AssertSingleColumnForeignKey(
            invitation,
            typeof(Organization),
            nameof(OrganizationStaffInvitation.OrganizationId),
            "FK_OrganizationStaffInvitation_Organization_OrganizationId",
            required: true);
        AssertSingleColumnForeignKey(
            invitation,
            typeof(NaacUser),
            nameof(OrganizationStaffInvitation.CreatedByUserId),
            "FK_OrganizationStaffInvitation_AspNetUsers_CreatedByUserId",
            required: true);
        AssertSingleColumnForeignKey(
            invitation,
            typeof(NaacUser),
            nameof(OrganizationStaffInvitation.AcceptedByUserId),
            "FK_OrganizationStaffInvitation_AspNetUsers_AcceptedByUserId",
            required: false);
        Assert.Equal(3, invitation.GetForeignKeys().Count());

        Assert.DoesNotContain(invitation.GetProperties(), property =>
            property.Name is "UserId" or "Status" or "Password" or "TenantId"
                or "PlainToken" or "IpAddress");
    }

    [Fact]
    public void TokenLookupUsesOnlyTheHashAndCompositeInvitationForeignKey()
    {
        var lookup = _model.FindEntityType(typeof(OrganizationStaffInvitationTokenLookup))!;
        Assert.Equal("OrganizationStaffInvitationTokenLookup", lookup.GetTableName());
        Assert.Equal(
            nameof(OrganizationStaffInvitationTokenLookup.TokenHash),
            Assert.Single(lookup.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitationTokenLookup.TokenHash),
                nameof(OrganizationStaffInvitationTokenLookup.OrganizationId),
                nameof(OrganizationStaffInvitationTokenLookup.OrganizationStaffInvitationId)
            }.Order(),
            lookup.GetProperties().Select(property => property.Name).Order());
        AssertColumn(lookup, nameof(OrganizationStaffInvitationTokenLookup.TokenHash), "binary(32)", false, 32);
        AssertColumn(
            lookup,
            nameof(OrganizationStaffInvitationTokenLookup.OrganizationId),
            "uniqueidentifier",
            false);
        AssertColumn(
            lookup,
            nameof(OrganizationStaffInvitationTokenLookup.OrganizationStaffInvitationId),
            "uniqueidentifier",
            false);

        var invitationForeignKey = Assert.Single(lookup.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrganizationStaffInvitation));
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitationTokenLookup.OrganizationId),
                nameof(OrganizationStaffInvitationTokenLookup.OrganizationStaffInvitationId)
            },
            invitationForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            new[]
            {
                nameof(OrganizationStaffInvitation.OrganizationId),
                nameof(OrganizationStaffInvitation.OrganizationStaffInvitationId)
            },
            invitationForeignKey.PrincipalKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, invitationForeignKey.DeleteBehavior);
        Assert.Equal(
            "FK_OrganizationStaffInvitationTokenLookup_OrganizationStaffInvitation",
            invitationForeignKey.GetConstraintName());
        Assert.Collection(
            invitationForeignKey.PrincipalEntityType.GetReferencingForeignKeys(),
            reference => Assert.Equal(
                typeof(OrganizationStaffInvitationTokenLookup),
                reference.DeclaringEntityType.ClrType));

        foreach (var existingType in new[]
                 {
                     typeof(Organization),
                     typeof(NaacUser),
                     typeof(OrganizationMembership),
                     typeof(MembershipRoleAssignment)
                 })
        {
            var existingEntity = _model.FindEntityType(existingType)!;
            Assert.DoesNotContain(existingEntity.GetProperties(), property =>
                property.Name.Contains("StaffInvitation", StringComparison.Ordinal));
        }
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
