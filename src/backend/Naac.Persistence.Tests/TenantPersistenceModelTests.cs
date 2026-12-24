using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class TenantPersistenceModelTests
{
    private readonly IModel _model;

    public TenantPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void BranchRestaurantRelationshipUsesOrganizationAndRestaurantKeys()
    {
        var branch = _model.FindEntityType(typeof(Branch))!;
        var restaurantForeignKey = Assert.Single(branch.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Restaurant));

        Assert.Equal(
            new[] { nameof(Branch.OrganizationId), nameof(Branch.RestaurantId) },
            restaurantForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { nameof(Restaurant.OrganizationId), nameof(Restaurant.RestaurantId) },
            restaurantForeignKey.PrincipalKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, restaurantForeignKey.DeleteBehavior);
    }

    [Fact]
    public void BranchCityHistoryRelationshipUsesOrganizationAndBranchKeys()
    {
        var history = _model.FindEntityType(typeof(BranchCityHistory))!;
        var branchForeignKey = Assert.Single(history.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Branch));

        Assert.Equal(
            new[] { nameof(BranchCityHistory.OrganizationId), nameof(BranchCityHistory.BranchId) },
            branchForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { nameof(Branch.OrganizationId), nameof(Branch.BranchId) },
            branchForeignKey.PrincipalKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, branchForeignKey.DeleteBehavior);
    }

    [Fact]
    public void BranchCityHistoryActorIsOptionalAndReferencesIdentityWithoutCascade()
    {
        var history = _model.FindEntityType(typeof(BranchCityHistory))!;
        var changedByUserId = history.FindProperty(nameof(BranchCityHistory.ChangedByUserId))!;
        Assert.True(changedByUserId.IsNullable);
        Assert.Equal("uniqueidentifier", changedByUserId.GetColumnType());
        var actor = Assert.Single(changedByUserId.GetContainingForeignKeys());
        Assert.Same(changedByUserId, Assert.Single(actor.Properties));
        Assert.False(actor.IsRequired);
        Assert.Equal(typeof(NaacUser), actor.PrincipalEntityType.ClrType);
        Assert.Equal("AspNetUsers", actor.PrincipalEntityType.GetTableName());
        Assert.Same(actor.PrincipalEntityType.FindPrimaryKey(), actor.PrincipalKey);
        Assert.Equal(nameof(NaacUser.Id), Assert.Single(actor.PrincipalKey.Properties).Name);
        Assert.Equal("FK_BranchCityHistory_AspNetUsers_ChangedByUserId", actor.GetConstraintName());
        Assert.Equal(DeleteBehavior.NoAction, actor.DeleteBehavior);
        Assert.Empty(changedByUserId.GetContainingIndexes());
    }

    [Fact]
    public void BranchCityHistoryAllowsOnlyOneCurrentCityPerBranch()
    {
        var history = _model.FindEntityType(typeof(BranchCityHistory))!;
        var currentCityIndex = Assert.Single(history.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_BranchCityHistory_Current");

        Assert.True(currentCityIndex.IsUnique);
        Assert.Equal("[ValidToUtc] IS NULL", currentCityIndex.GetFilter());
    }

    [Fact]
    public void RequiredEntityTablesAreMapped()
    {
        Assert.Equal("PlatformCity", _model.FindEntityType(typeof(PlatformCity))!.GetTableName());
        Assert.Equal("Organization", _model.FindEntityType(typeof(Organization))!.GetTableName());
        Assert.Equal("Restaurant", _model.FindEntityType(typeof(Restaurant))!.GetTableName());
        Assert.Equal("Branch", _model.FindEntityType(typeof(Branch))!.GetTableName());
        Assert.Equal("BranchCityHistory", _model.FindEntityType(typeof(BranchCityHistory))!.GetTableName());
    }

    [Fact]
    public void PlatformCityOfficialCodeIsUniqueWithinCountry()
    {
        var city = _model.FindEntityType(typeof(PlatformCity))!;
        var officialCodeIndex = Assert.Single(city.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_PlatformCity_Country_OfficialCode");

        Assert.True(officialCodeIndex.IsUnique);
        Assert.Equal(
            new[] { nameof(PlatformCity.CountryCode), nameof(PlatformCity.OfficialCode) },
            officialCodeIndex.Properties.Select(property => property.Name));
        Assert.Equal("[OfficialCode] IS NOT NULL", officialCodeIndex.GetFilter());
        Assert.DoesNotContain(city.GetIndexes(), index =>
            index.IsUnique
            && index.Properties.Count == 1
            && index.Properties[0].Name == nameof(PlatformCity.OfficialCode));
    }

    [Fact]
    public void IdentityUserMapsStandardFieldsAndDoesNotCreateRoleTables()
    {
        var user = _model.FindEntityType(typeof(NaacUser))!;

        Assert.Equal("AspNetUsers", user.GetTableName());
        Assert.Equal(typeof(Guid), user.FindProperty(nameof(NaacUser.Id))!.ClrType);
        Assert.Equal(nameof(NaacUser.Id), Assert.Single(user.FindPrimaryKey()!.Properties).Name);
        Assert.False(user.FindProperty(nameof(NaacUser.UserName))!.IsNullable);
        Assert.False(user.FindProperty(nameof(NaacUser.NormalizedUserName))!.IsNullable);
        Assert.False(user.FindProperty(nameof(NaacUser.Email))!.IsNullable);
        Assert.False(user.FindProperty(nameof(NaacUser.NormalizedEmail))!.IsNullable);
        foreach (var propertyName in new[]
                 {
                     nameof(NaacUser.UserName),
                     nameof(NaacUser.NormalizedUserName),
                     nameof(NaacUser.Email),
                     nameof(NaacUser.NormalizedEmail)
                 })
        {
            Assert.Equal(256, user.FindProperty(propertyName)!.GetMaxLength());
        }
        Assert.Equal("nvarchar(120)", user.FindProperty(nameof(NaacUser.DisplayName))!.GetColumnType());
        var userStatus = user.FindProperty(nameof(NaacUser.Status))!;
        Assert.Equal("tinyint", userStatus.GetColumnType());
        Assert.Equal(NaacUserStatus.Active, userStatus.GetDefaultValue());
        var userCreatedAt = user.FindProperty(nameof(NaacUser.CreatedAtUtc))!;
        Assert.Equal("datetime2(3)", userCreatedAt.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", userCreatedAt.GetDefaultValueSql());
        var userUpdatedAt = user.FindProperty(nameof(NaacUser.UpdatedAtUtc))!;
        Assert.Equal("datetime2(3)", userUpdatedAt.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", userUpdatedAt.GetDefaultValueSql());

        var normalizedUserNameIndex = Assert.Single(user.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { nameof(NaacUser.NormalizedUserName) }));
        Assert.True(normalizedUserNameIndex.IsUnique);

        var normalizedEmailIndex = Assert.Single(user.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { nameof(NaacUser.NormalizedEmail) }));
        Assert.True(normalizedEmailIndex.IsUnique);

        Assert.DoesNotContain(_model.GetEntityTypes(), entity =>
            entity.GetTableName() is "AspNetRoles" or "AspNetUserRoles");
        Assert.Contains(_model.GetEntityTypes(), entity => entity.GetTableName() == "AspNetUserClaims");
        Assert.Contains(_model.GetEntityTypes(), entity => entity.GetTableName() == "AspNetUserLogins");
        Assert.Contains(_model.GetEntityTypes(), entity => entity.GetTableName() == "AspNetUserTokens");

        var statusCheck = Assert.Single(user.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_AspNetUsers_Status");
        Assert.Equal("[Status] IN (1, 2, 3)", statusCheck.Sql);
    }

    [Fact]
    public void OrganizationMembershipHasRequiredKeysIndexesAndChecks()
    {
        var membership = _model.FindEntityType(typeof(OrganizationMembership))!;
        Assert.Equal(
            nameof(OrganizationMembership.MembershipId),
            Assert.Single(membership.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            membership.FindProperty(nameof(OrganizationMembership.MembershipId))!.GetDefaultValueSql());
        var uniqueMembershipIndex = Assert.Single(membership.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_OrganizationMembership_User_Organization");

        Assert.True(uniqueMembershipIndex.IsUnique);
        Assert.Equal(
            new[] { nameof(OrganizationMembership.UserId), nameof(OrganizationMembership.OrganizationId) },
            uniqueMembershipIndex.Properties.Select(property => property.Name));

        Assert.Contains(membership.GetIndexes(), index =>
            !index.IsUnique
            && index.GetDatabaseName() == "IX_OrganizationMembership_Organization_Status"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { nameof(OrganizationMembership.OrganizationId), nameof(OrganizationMembership.Status) }));
        Assert.Contains(membership.GetIndexes(), index =>
            !index.IsUnique
            && index.GetDatabaseName() == "IX_OrganizationMembership_User_Status"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { nameof(OrganizationMembership.UserId), nameof(OrganizationMembership.Status) }));

        var userForeignKey = Assert.Single(membership.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(NaacUser));
        Assert.Equal(
            new[] { nameof(OrganizationMembership.UserId) },
            userForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, userForeignKey.DeleteBehavior);
        var organizationForeignKey = Assert.Single(membership.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Organization));
        Assert.Equal(
            new[] { nameof(OrganizationMembership.OrganizationId) },
            organizationForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.NoAction, organizationForeignKey.DeleteBehavior);

        var status = membership.FindProperty(nameof(OrganizationMembership.Status))!;
        Assert.Equal("tinyint", status.GetColumnType());
        Assert.Equal(OrganizationMembershipStatus.Active, status.GetDefaultValue());
        var createdAt = membership.FindProperty(nameof(OrganizationMembership.CreatedAtUtc))!;
        Assert.Equal("datetime2(3)", createdAt.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", createdAt.GetDefaultValueSql());
        var updatedAt = membership.FindProperty(nameof(OrganizationMembership.UpdatedAtUtc))!;
        Assert.Equal("datetime2(3)", updatedAt.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", updatedAt.GetDefaultValueSql());
        var revokedAt = membership.FindProperty(nameof(OrganizationMembership.RevokedAtUtc))!;
        Assert.True(revokedAt.IsNullable);
        Assert.Equal("datetime2(3)", revokedAt.GetColumnType());

        Assert.Contains(membership.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationMembership_Status"
            && constraint.Sql == "[Status] IN (1, 2, 3)");
        Assert.Contains(membership.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationMembership_RevokedAtUtc"
            && constraint.Sql
                == "([Status] = 3 AND [RevokedAtUtc] IS NOT NULL) OR ([Status] IN (1, 2) AND [RevokedAtUtc] IS NULL)");
    }
}
