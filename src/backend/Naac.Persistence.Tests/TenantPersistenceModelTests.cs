using Microsoft.EntityFrameworkCore;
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
        _model = context.Model;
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

        var changedByUserId = history.FindProperty(nameof(BranchCityHistory.ChangedByUserId))!;
        Assert.True(changedByUserId.IsNullable);
        Assert.DoesNotContain(history.GetForeignKeys(), foreignKey =>
            foreignKey.Properties.Contains(changedByUserId));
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
}
