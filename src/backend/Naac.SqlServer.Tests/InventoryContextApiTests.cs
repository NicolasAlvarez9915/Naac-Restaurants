using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;
using static System.Net.HttpStatusCode;

namespace Naac.SqlServer.Tests;

public sealed partial class InventoryApiTests
{
    private string ContextUrl => $"{Root}/inventory/context";

    private MembershipRoleAssignment InventoryAssignment(MembershipRoleScopeType scopeType, Guid? restaurantId = null,
        Guid? branchId = null, Guid? roleId = null) => new()
    {
        OrganizationId = B.OrganizationId,
        MembershipId = B.OtherMembershipId,
        RoleId = roleId ?? B.RoleId,
        ScopeType = scopeType,
        RestaurantId = restaurantId,
        BranchId = branchId
    };

    private async Task<HttpClient> GrantBranchInventoryAsync(
        MembershipRoleScopeType scopeType, string permission, Guid? restaurantId = null, Guid? branchId = null)
    {
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.OrganizationRolePermissions
            .Where(p => p.RoleId == B.RoleId &&
                (p.PermissionKey == "inventory.read" || p.PermissionKey == "inventory.record_movement" ||
                 p.PermissionKey == "recipes.manage"))
            .ExecuteDeleteAsync();
        scope.Db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = permission });
        scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(scopeType, restaurantId, branchId));
        await scope.Db.SaveChangesAsync();
        return await _factory.LoginAsync(_fixture.MemberOfB);
    }

    private async Task AddScopedPermissionRoleAsync(
        string permission, MembershipRoleScopeType scopeType, Guid? restaurantId = null, Guid? branchId = null)
    {
        await using var scope = _fixture.CreateScope(B);
        var roleId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        scope.Db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId, OrganizationId = B.OrganizationId, Code = $"context-{Guid.NewGuid():N}",
            Name = "Context test", AllowedScopeMask = 14, CreatedAtUtc = now, UpdatedAtUtc = now,
            Permissions = { new() { PermissionKey = permission } }
        });
        scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(scopeType, restaurantId, branchId, roleId));
        await scope.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task ContextSeparatesReadAndWriteAndRechecksGrants()
    {
        var item = await CreateItem();
        await Success(_client.PostAsJsonAsync($"{Items}/{item}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000m }));
        await Success(_client.PutAsJsonAsync($"{Items}/{item}", Edit(false)));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        var grants = db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId);
        await grants.Where(p => p.PermissionKey != "inventory.read").ExecuteDeleteAsync();
        var read = await Success(_client.GetAsync(ContextUrl));
        Assert.True(read.GetProperty("canReadItems").GetBoolean());
        Assert.False(read.GetProperty("canManageItems").GetBoolean());
        Assert.Empty(read.GetProperty("units").EnumerateArray());
        Assert.All(read.GetProperty("branches").EnumerateArray(),
            branch => Assert.Empty(branch.GetProperty("recordableItems").EnumerateArray()));
        Assert.All(read.GetProperty("branches").EnumerateArray(),
            branch => Assert.False(branch.GetProperty("canRecordMovements").GetBoolean()));
        Assert.Empty(read.GetProperty("restaurants").EnumerateArray());
        var row = Assert.Single(read.GetProperty("items").EnumerateArray());
        Assert.Equal(item, row.GetProperty("inventoryItemId").GetGuid());
        Assert.False(row.GetProperty("isActive").GetBoolean());
        Assert.Equal("G", row.GetProperty("baseUnit").GetProperty("code").GetString());
        Assert.Equal(1000m, Assert.Single(row.GetProperty("units").EnumerateArray()).GetProperty("baseQuantityPerUnit").GetDecimal());

        await grants.ExecuteDeleteAsync();
        await Expect(Forbidden, _client.GetAsync(ContextUrl));
        await db.UnitsOfMeasure.Where(u => u.Code == "L")
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, InventoryStatus.Inactive));
        db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "inventory.record_movement" });
        await db.SaveChangesAsync();
        var write = await Success(_client.GetAsync(ContextUrl));
        Assert.False(write.GetProperty("canReadItems").GetBoolean());
        Assert.True(write.GetProperty("canManageItems").GetBoolean());
        Assert.Empty(write.GetProperty("items").EnumerateArray());
        Assert.Empty(write.GetProperty("restaurants").EnumerateArray());
        var units = write.GetProperty("units").EnumerateArray().ToArray();
        Assert.Equal(_units.Keys.Where(c => c != "L").Order(), units.Select(u => u.GetProperty("code").GetString()));
        var gram = Assert.Single(units, u => u.GetProperty("unitOfMeasureId").GetGuid() == _units["G"]);
        Assert.Equal("Mass", gram.GetProperty("dimension").GetString());
    }

    [Fact]
    public async Task ContextRecipesAreRestrictedToRealActiveRestaurants()
    {
        var ingredient = await CreateItem();
        var direct = await CreateItem("EA", "FinishedGood");
        var weight = await CreateItem("G", "FinishedGood");
        var supply = await CreateItem("EA", "Supply");
        await Success(_client.PostAsJsonAsync($"{Items}/{ingredient}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000.123456789m }));
        var other = await NewBranch();
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        db.AddRange(
            new Category { OrganizationId = B.OrganizationId, RestaurantId = other.RestaurantId, CategoryId = categoryId, Name = "Other" },
            new Product { OrganizationId = B.OrganizationId, RestaurantId = other.RestaurantId, CategoryId = categoryId, ProductId = productId, Name = "Other" },
            new MembershipRoleAssignment
            {
                OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
                ScopeType = MembershipRoleScopeType.Restaurant, RestaurantId = B.RestaurantId
            });
        await db.SaveChangesAsync();
        await db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId && p.PermissionKey != "recipes.manage")
            .ExecuteDeleteAsync();
        await db.Products.Where(p => p.ProductId == B.SpareProductId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, CatalogStatus.Inactive));
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        var context = await Success(member.GetAsync(ContextUrl));
        Assert.Empty(context.GetProperty("items").EnumerateArray());
        Assert.Empty(context.GetProperty("units").EnumerateArray());
        Assert.False(context.GetProperty("canReadItems").GetBoolean());
        Assert.False(context.GetProperty("canManageItems").GetBoolean());
        Assert.Empty(context.GetProperty("branches").EnumerateArray());
        var restaurant = Assert.Single(context.GetProperty("restaurants").EnumerateArray());
        Assert.True(restaurant.GetProperty("canManageRecipes").GetBoolean());
        Assert.Equal(B.RestaurantId, restaurant.GetProperty("restaurantId").GetGuid());
        var products = restaurant.GetProperty("products").EnumerateArray()
            .ToDictionary(p => p.GetProperty("productId").GetGuid(), p => p.GetProperty("isActive").GetBoolean());
        Assert.Equal(2, products.Count);
        Assert.True(products[B.ProductId]);
        Assert.False(products[B.SpareProductId]);

        var options = restaurant.GetProperty("recipeItems").EnumerateArray()
            .ToDictionary(i => i.GetProperty("inventoryItemId").GetGuid());
        Assert.Equal(4, options.Count);
        Assert.True(options[direct].GetProperty("canUseForDirectStock").GetBoolean());
        foreach (var id in new[] { ingredient, supply, weight })
            Assert.False(options[id].GetProperty("canUseForDirectStock").GetBoolean());
        static void Fields(JsonElement value, params string[] expected) =>
            Assert.Equal(expected.Order(), value.EnumerateObject().Select(p => p.Name).Order());
        foreach (var option in options.Values)
        {
            Fields(option, "inventoryItemId", "name", "itemKind", "baseUnit", "units", "canUseForDirectStock");
            var basis = option.GetProperty("baseUnit");
            Fields(basis, "unitOfMeasureId", "code", "name", "symbol", "dimension");
            var units = option.GetProperty("units").EnumerateArray().ToArray();
            foreach (var unit in units)
                Fields(unit, "unitOfMeasureId", "code", "name", "symbol", "dimension", "baseQuantityPerUnit");
            Assert.Equal(basis.GetProperty("unitOfMeasureId").GetGuid(), units[0].GetProperty("unitOfMeasureId").GetGuid());
            Assert.Equal(1m, units[0].GetProperty("baseQuantityPerUnit").GetDecimal());
        }
        var kg = options[ingredient].GetProperty("units")[1];
        Assert.Equal(_units["KG"], kg.GetProperty("unitOfMeasureId").GetGuid());
        Assert.Equal(1000.123456789m, kg.GetProperty("baseQuantityPerUnit").GetDecimal());
        await Success(member.PutAsJsonAsync(Tracking, Mode("DirectStock", options[direct].GetProperty("inventoryItemId").GetGuid())));
        var draft = await Success(member.PostAsJsonAsync(Recipes, new { name = "Test" }));
        await Success(member.PutAsJsonAsync($"{Recipes}/{draft.GetProperty("inventoryRecipeId").GetGuid()}/lines", new
        {
            expectedVersion = Version(draft),
            lines = new[] { Line(ingredient, kg.GetProperty("code").GetString()!) }
        }));
        await Expect(Forbidden, member.GetAsync(Items));
        await Expect(Forbidden, member.PostAsJsonAsync(Items, Item()));
        await Expect(Forbidden, member.PutAsJsonAsync($"{Items}/{ingredient}", Edit()));
        await Expect(Forbidden, member.PostAsJsonAsync($"{Items}/{weight}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000m }));
        await Expect(Forbidden, member.GetAsync($"{Stock}/balances"));
        await Expect(Forbidden, member.GetAsync($"{Stock}/items/{ingredient}/movements"));
        await Expect(Forbidden, member.PostAsJsonAsync(Moves, Move(ingredient)));
        await Expect(Forbidden, member.GetAsync(Transfers));

        var inherited = (await Success(_client.GetAsync(ContextUrl))).GetProperty("restaurants");
        Assert.Equal(2, inherited.GetArrayLength());
        var sibling = Assert.Single(inherited.EnumerateArray(), r => r.GetProperty("restaurantId").GetGuid() == other.RestaurantId);
        Assert.Equal(restaurant.GetProperty("recipeItems").GetRawText(), sibling.GetProperty("recipeItems").GetRawText());
        Assert.Equal(productId, Assert.Single(sibling.GetProperty("products").EnumerateArray()).GetProperty("productId").GetGuid());
        await db.Restaurants.Where(r => r.RestaurantId == B.RestaurantId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        await Expect(Forbidden, member.GetAsync(ContextUrl));
        var active = (await Success(_client.GetAsync(ContextUrl))).GetProperty("restaurants");
        Assert.Equal(other.RestaurantId, Assert.Single(active.EnumerateArray()).GetProperty("restaurantId").GetGuid());
        await db.Restaurants.Where(r => r.RestaurantId == other.RestaurantId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        Assert.Empty((await Success(_client.GetAsync(ContextUrl))).GetProperty("restaurants").EnumerateArray());
    }

    [Fact]
    public async Task ContextRecipeOptionsExcludeInvalidConversionsInactiveItemsAndOtherTenants()
    {
        var mass = await CreateItem();
        var volume = await CreateItem("ML");
        var inactive = await CreateItem();
        await Success(_client.PutAsJsonAsync($"{Items}/{inactive}", Edit(false)));
        await CreateItem("L");
        await using (var foreign = _fixture.CreateScope(_fixture.A))
        {
            foreign.Db.InventoryItems.Add(new()
            {
                OrganizationId = _fixture.A.OrganizationId, InventoryItemId = Guid.NewGuid(), Name = "Foreign",
                BaseUnitOfMeasureId = _units["G"], Status = InventoryStatus.Active, ItemKind = InventoryItemKind.Ingredient,
                CreatedByUserId = _fixture.Administrator.Id, UpdatedByUserId = _fixture.Administrator.Id,
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await foreign.Db.SaveChangesAsync();
        }
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        void Conversion(Guid id, string code, bool active) => db.InventoryItemUnits.Add(new()
        {
            OrganizationId = B.OrganizationId, InventoryItemId = id, UnitOfMeasureId = _units[code],
            BaseQuantityPerUnit = 1000m, IsActive = active, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        Conversion(mass, "KG", false);
        Conversion(mass, "ML", true);
        Conversion(volume, "L", true);
        await db.SaveChangesAsync();
        await db.UnitsOfMeasure.Where(u => u.Code == "L")
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, InventoryStatus.Inactive));
        var context = await Success(_client.GetAsync(ContextUrl));
        var items = context.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(4, items.Length);
        Assert.Contains(items, i => i.GetProperty("inventoryItemId").GetGuid() == inactive);
        Assert.All(items, i => Assert.True(i.TryGetProperty("description", out _)));
        var options = Assert.Single(context.GetProperty("restaurants").EnumerateArray())
            .GetProperty("recipeItems").EnumerateArray().ToArray();
        Assert.Equal(new[] { mass, volume }.Order(), options.Select(i => i.GetProperty("inventoryItemId").GetGuid()).Order());
        Assert.All(options, i => Assert.Single(i.GetProperty("units").EnumerateArray()));
    }

    [Fact]
    public async Task ContextRejectsMissingSessionUnrelatedTenantBranchOnlyAndSuspendedMembership()
    {
        using var anonymous = _factory.CreateHttpsClient();
        await Expect(Unauthorized, anonymous.GetAsync(ContextUrl));
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        await Expect(Forbidden, member.GetAsync(ContextUrl));
        await Expect(Forbidden, member.GetAsync($"/api/organizations/{_fixture.A.OrganizationId}/inventory/context"));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        var assignment = new MembershipRoleAssignment
        {
            OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
            ScopeType = MembershipRoleScopeType.Branch, BranchId = B.BranchId
        };
        await db.OrganizationRolePermissions
            .Where(p => p.RoleId == B.RoleId &&
                (p.PermissionKey == "inventory.read" || p.PermissionKey == "inventory.record_movement" ||
                 p.PermissionKey == "recipes.manage"))
            .ExecuteDeleteAsync();
        db.MembershipRoleAssignments.Add(assignment);
        await db.SaveChangesAsync();
        await Expect(Forbidden, member.GetAsync(ContextUrl));
        assignment.ScopeType = MembershipRoleScopeType.Organization;
        assignment.BranchId = null;
        db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "inventory.read" });
        db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "recipes.manage" });
        await db.SaveChangesAsync();
        var context = await Success(member.GetAsync(ContextUrl));
        Assert.True(context.GetProperty("canReadItems").GetBoolean());
        Assert.Empty(context.GetProperty("items").EnumerateArray());
        Assert.Empty(Assert.Single(context.GetProperty("restaurants").EnumerateArray()).GetProperty("recipeItems").EnumerateArray());
        await db.OrganizationMemberships.Where(m => m.MembershipId == B.OtherMembershipId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, OrganizationMembershipStatus.Suspended));
        await Expect(Forbidden, member.GetAsync(ContextUrl));
    }

    private async Task AssertBranchPermissionScope(
        MembershipRoleScopeType scopeType, string permission, string capability, int expectedCount)
    {
        var sibling = await NewBranch(false);
        var otherRestaurant = await NewBranch();
        using var member = await GrantBranchInventoryAsync(scopeType, permission,
            scopeType == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null,
            scopeType == MembershipRoleScopeType.Branch ? B.BranchId : null);

        var context = await Success(member.GetAsync(ContextUrl));
        var branches = context.GetProperty("branches").EnumerateArray().ToArray();
        Assert.Equal(expectedCount, branches.Length);
        Assert.All(branches, row =>
        {
            Assert.Equal(permission == "inventory.read", row.GetProperty("canReadInventory").GetBoolean());
            Assert.Equal(permission == "inventory.record_movement", row.GetProperty("canRecordMovements").GetBoolean());
            Assert.True(row.GetProperty(capability).GetBoolean());
            Assert.True(row.GetProperty("branchName").GetString()?.Length > 0);
            Assert.True(row.GetProperty("restaurantName").GetString()?.Length > 0);
            Assert.True(row.GetProperty("branchId").GetGuid() != Guid.Empty);
            Assert.True(row.GetProperty("restaurantId").GetGuid() != Guid.Empty);
        });
        Assert.Equal(scopeType == MembershipRoleScopeType.Organization && permission == "inventory.read",
            context.GetProperty("canReadItems").GetBoolean());
        Assert.Equal(scopeType == MembershipRoleScopeType.Organization && permission == "inventory.record_movement",
            context.GetProperty("canManageItems").GetBoolean());
        Assert.Empty(context.GetProperty("items").EnumerateArray());
        if (scopeType == MembershipRoleScopeType.Organization && permission == "inventory.record_movement")
            Assert.NotEmpty(context.GetProperty("units").EnumerateArray());
        else
            Assert.Empty(context.GetProperty("units").EnumerateArray());
        Assert.Contains(branches, row => row.GetProperty("branchId").GetGuid() == B.BranchId);
        if (scopeType == MembershipRoleScopeType.Organization)
        {
            Assert.Contains(branches, row => row.GetProperty("branchId").GetGuid() == sibling.BranchId);
            Assert.Contains(branches, row => row.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        }
        else if (scopeType == MembershipRoleScopeType.Restaurant)
        {
            Assert.Contains(branches, row => row.GetProperty("branchId").GetGuid() == sibling.BranchId);
            Assert.DoesNotContain(branches, row => row.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        }
        else
        {
            Assert.DoesNotContain(branches, row => row.GetProperty("branchId").GetGuid() == sibling.BranchId);
            Assert.DoesNotContain(branches, row => row.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        }
    }

    [Theory]
    [InlineData(MembershipRoleScopeType.Organization, "inventory.read", "canReadInventory", 3)]
    [InlineData(MembershipRoleScopeType.Restaurant, "inventory.read", "canReadInventory", 2)]
    [InlineData(MembershipRoleScopeType.Branch, "inventory.read", "canReadInventory", 1)]
    [InlineData(MembershipRoleScopeType.Organization, "inventory.record_movement", "canRecordMovements", 3)]
    [InlineData(MembershipRoleScopeType.Restaurant, "inventory.record_movement", "canRecordMovements", 2)]
    [InlineData(MembershipRoleScopeType.Branch, "inventory.record_movement", "canRecordMovements", 1)]
    public async Task ContextProjectsInventoryPermissionByEffectiveScope(
        MembershipRoleScopeType scopeType, string permission, string capability, int expectedCount) =>
        await AssertBranchPermissionScope(scopeType, permission, capability, expectedCount);

    [Theory]
    [InlineData(MembershipRoleScopeType.Organization, 3)]
    [InlineData(MembershipRoleScopeType.Restaurant, 2)]
    [InlineData(MembershipRoleScopeType.Branch, 1)]
    public async Task ContextRecordableItemsFollowTheGrantedScope(MembershipRoleScopeType scopeType, int expectedCount)
    {
        var item = await CreateItem();
        var sibling = await NewBranch(false);
        var otherRestaurant = await NewBranch();
        using var member = await GrantBranchInventoryAsync(scopeType, "inventory.record_movement",
            scopeType == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null,
            scopeType == MembershipRoleScopeType.Branch ? B.BranchId : null);
        var context = await Success(member.GetAsync(ContextUrl));
        var branches = context.GetProperty("branches").EnumerateArray().ToArray();
        Assert.Equal(expectedCount, branches.Length);
        Assert.All(branches, branch =>
        {
            Assert.True(branch.GetProperty("canRecordMovements").GetBoolean());
            Assert.False(branch.GetProperty("canReadInventory").GetBoolean());
            var option = Assert.Single(branch.GetProperty("recordableItems").EnumerateArray());
            Assert.Equal(item, option.GetProperty("inventoryItemId").GetGuid());
            Assert.Equal(new[] { "baseUnit", "inventoryItemId", "itemKind", "name", "units" }.Order(),
                option.EnumerateObject().Select(property => property.Name).Order());
        });
        Assert.False(context.GetProperty("canReadItems").GetBoolean());
        Assert.Equal(scopeType == MembershipRoleScopeType.Organization,
            context.GetProperty("canManageItems").GetBoolean());
        if (scopeType == MembershipRoleScopeType.Organization)
        {
            Assert.Contains(branches, branch => branch.GetProperty("branchId").GetGuid() == sibling.BranchId);
            Assert.Contains(branches, branch => branch.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        }
        else if (scopeType == MembershipRoleScopeType.Restaurant)
            Assert.DoesNotContain(branches, branch => branch.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        else
        {
            Assert.DoesNotContain(branches, branch => branch.GetProperty("branchId").GetGuid() == sibling.BranchId);
            Assert.DoesNotContain(branches, branch => branch.GetProperty("branchId").GetGuid() == otherRestaurant.BranchId);
        }
        await Expect(Forbidden, member.GetAsync(Items));
        await Expect(Forbidden, member.GetAsync($"{Stock}/balances"));
        await Expect(Forbidden, member.GetAsync($"{Stock}/items/{item}/movements"));
    }

    [Fact]
    public async Task ContextRecordableItemsPermitMovementsButCountCorrectionNeedsBothGrants()
    {
        var item = await CreateItem();
        var destination = await NewBranch();
        await Success(_client.PostAsJsonAsync($"{Items}/{item}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000m }));
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Branch,
            "inventory.record_movement", branchId: B.BranchId);
        var context = await Success(member.GetAsync(ContextUrl));
        var branch = Assert.Single(context.GetProperty("branches").EnumerateArray());
        Assert.False(branch.GetProperty("canCorrectCounts").GetBoolean());
        var option = Assert.Single(branch.GetProperty("recordableItems").EnumerateArray());
        var baseUnit = option.GetProperty("baseUnit");
        Assert.Equal(_units["G"], baseUnit.GetProperty("unitOfMeasureId").GetGuid());
        var units = option.GetProperty("units").EnumerateArray().ToArray();
        Assert.Equal(_units["G"], units[0].GetProperty("unitOfMeasureId").GetGuid());
        Assert.Equal(1m, units[0].GetProperty("baseQuantityPerUnit").GetDecimal());
        Assert.Equal(_units["KG"], units[1].GetProperty("unitOfMeasureId").GetGuid());
        Assert.Equal(1000m, units[1].GetProperty("baseQuantityPerUnit").GetDecimal());

        var initial = Move(item, key: Guid.NewGuid());
        await Success(member.PostAsJsonAsync(Moves, initial));
        var transferList = await Success(member.GetAsync(Transfers));
        Assert.Empty(transferList.GetProperty("items").EnumerateArray());
        await Expect(Forbidden, member.PostAsJsonAsync(Transfers,
            Transfer(destination.BranchId, Requested(item, 1))));
        await Expect(Forbidden, member.PostAsJsonAsync(Moves,
            Move(item, 1, "CountCorrection", "Outbound", "COUNT_CORRECTION", "Count", key: Guid.NewGuid())));
        await AddScopedPermissionRoleAsync("inventory.adjust", MembershipRoleScopeType.Branch, branchId: B.BranchId);
        context = await Success(member.GetAsync(ContextUrl));
        branch = Assert.Single(context.GetProperty("branches").EnumerateArray());
        Assert.True(branch.GetProperty("canCorrectCounts").GetBoolean());
        await Success(member.PostAsJsonAsync(Moves,
            Move(item, 1, "CountCorrection", "Outbound", "COUNT_CORRECTION", "Count", key: Guid.NewGuid())));
    }

    [Fact]
    public async Task ContextAdjustWithoutMovementGrantNeverEnablesCorrections()
    {
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Branch,
            "inventory.read", branchId: B.BranchId);
        await AddScopedPermissionRoleAsync("inventory.adjust", MembershipRoleScopeType.Branch, branchId: B.BranchId);
        var context = await Success(member.GetAsync(ContextUrl));
        var branch = Assert.Single(context.GetProperty("branches").EnumerateArray());
        Assert.True(branch.GetProperty("canReadInventory").GetBoolean());
        Assert.False(branch.GetProperty("canRecordMovements").GetBoolean());
        Assert.False(branch.GetProperty("canCorrectCounts").GetBoolean());
        Assert.Empty(branch.GetProperty("recordableItems").EnumerateArray());
    }

    [Fact]
    public async Task ContextRecordableItemsExcludeInactiveItemsBasesAndConversions()
    {
        var active = await CreateItem();
        var inactive = await CreateItem();
        var inactiveBase = await CreateItem("L");
        await Success(_client.PutAsJsonAsync($"{Items}/{inactive}", Edit(false)));
        await Success(_client.PostAsJsonAsync($"{Items}/{active}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000.123456789m }));
        await Success(_client.PutAsJsonAsync($"{Items}/{active}/units/{_units["KG"]}",
            new { baseQuantityPerUnit = 1000.123456789m, isActive = false }));
        await using (var scope = _fixture.CreateScope(B))
        {
            scope.Db.InventoryItemUnits.AddRange(
                new InventoryItemUnit
                {
                    OrganizationId = B.OrganizationId, InventoryItemId = active, UnitOfMeasureId = _units["ML"],
                    BaseQuantityPerUnit = 1m, IsActive = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
                },
                new InventoryItemUnit
                {
                    OrganizationId = B.OrganizationId, InventoryItemId = active, UnitOfMeasureId = _units["L"],
                    BaseQuantityPerUnit = 1000m, IsActive = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
                });
            await scope.Db.SaveChangesAsync();
            await scope.Db.UnitsOfMeasure.Where(unit => unit.Code == "L")
                .ExecuteUpdateAsync(setters => setters.SetProperty(unit => unit.Status, InventoryStatus.Inactive));
        }
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Branch,
            "inventory.record_movement", branchId: B.BranchId);
        var context = await Success(member.GetAsync(ContextUrl));
        var branches = context.GetProperty("branches").EnumerateArray().ToArray();
        var branch = Assert.Single(branches);
        var options = branch.GetProperty("recordableItems").EnumerateArray().ToArray();
        Assert.Equal(active, Assert.Single(options).GetProperty("inventoryItemId").GetGuid());
        Assert.Equal(_units["G"], options[0].GetProperty("baseUnit").GetProperty("unitOfMeasureId").GetGuid());
        var units = options[0].GetProperty("units").EnumerateArray().ToArray();
        Assert.Single(units);
        Assert.Equal(_units["G"], units[0].GetProperty("unitOfMeasureId").GetGuid());
        Assert.DoesNotContain(options, option => option.GetProperty("inventoryItemId").GetGuid() == inactive);
        Assert.DoesNotContain(options, option => option.GetProperty("inventoryItemId").GetGuid() == inactiveBase);
    }

    [Fact]
    public async Task ContextCombinesBranchPermissionsWithoutInferringCapabilities()
    {
        var sibling = await NewBranch(false);
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Organization, "inventory.read");
        await using (var scope = _fixture.CreateScope(B))
        {
            var roleId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            scope.Db.OrganizationRoles.Add(new OrganizationRole
            {
                RoleId = roleId, OrganizationId = B.OrganizationId, Code = "branch-record",
                Name = "Branch record", AllowedScopeMask = 14, CreatedAtUtc = now, UpdatedAtUtc = now,
                Permissions = { new() { PermissionKey = "inventory.record_movement" } }
            });
            scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(MembershipRoleScopeType.Branch,
                branchId: B.BranchId, roleId: roleId));
            await scope.Db.SaveChangesAsync();
        }

        var context = await Success(member.GetAsync(ContextUrl));
        var branches = context.GetProperty("branches").EnumerateArray().ToArray();
        var selected = Assert.Single(branches, row => row.GetProperty("branchId").GetGuid() == B.BranchId);
        Assert.True(selected.GetProperty("canReadInventory").GetBoolean());
        Assert.True(selected.GetProperty("canRecordMovements").GetBoolean());
        var other = Assert.Single(branches, row => row.GetProperty("branchId").GetGuid() == sibling.BranchId);
        Assert.True(other.GetProperty("canReadInventory").GetBoolean());
        Assert.False(other.GetProperty("canRecordMovements").GetBoolean());
        Assert.False(context.GetProperty("canManageItems").GetBoolean());
        Assert.Empty(context.GetProperty("units").EnumerateArray());
    }

    [Fact]
    public async Task ContextRecipePermissionDoesNotExposeBranches()
    {
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.OrganizationRolePermissions
            .Where(p => p.RoleId == B.RoleId &&
                (p.PermissionKey == "inventory.read" || p.PermissionKey == "inventory.record_movement"))
            .ExecuteDeleteAsync();
        scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(MembershipRoleScopeType.Restaurant, B.RestaurantId));
        await scope.Db.SaveChangesAsync();
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        var context = await Success(member.GetAsync(ContextUrl));
        Assert.NotEmpty(context.GetProperty("restaurants").EnumerateArray());
        Assert.Empty(context.GetProperty("branches").EnumerateArray());
    }

    [Fact]
    public async Task ContextBranchGrantAllowsEmptyActiveScopeButNoGrantOrSuspendedMembershipIsDenied()
    {
        var sibling = await NewBranch(false);
        using var ungranted = await _factory.LoginAsync(_fixture.MemberOfB);
        await Expect(Forbidden, ungranted.GetAsync(ContextUrl));
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Branch,
            "inventory.read", branchId: B.BranchId);
        await Expect(Forbidden, member.GetAsync($"/api/organizations/{_fixture.A.OrganizationId}/inventory/context"));
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.Branches.Where(b => b.BranchId == B.BranchId || b.BranchId == sibling.BranchId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Inactive));
        var empty = await Success(member.GetAsync(ContextUrl));
        Assert.Empty(empty.GetProperty("branches").EnumerateArray());
        Assert.False(empty.GetProperty("canReadItems").GetBoolean());
        await scope.Db.OrganizationMemberships.Where(m => m.MembershipId == B.OtherMembershipId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, OrganizationMembershipStatus.Suspended));
        await Expect(Forbidden, member.GetAsync(ContextUrl));
    }

    [Fact]
    public async Task ContextExcludesInactiveParentsAndForeignTenantBranches()
    {
        var destination = await NewBranch();
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Organization, "inventory.read");
        Branch foreignBranch;
        await using (var foreignScope = _fixture.CreateScope(_fixture.A))
        {
            var foreignRestaurant = new Restaurant { OrganizationId = _fixture.A.OrganizationId, Name = "Foreign" };
            foreignScope.Db.Restaurants.Add(foreignRestaurant);
            await foreignScope.Db.SaveChangesAsync();
            foreignBranch = new Branch
            {
                OrganizationId = _fixture.A.OrganizationId, RestaurantId = foreignRestaurant.RestaurantId,
                Name = "Foreign branch", Address = "Test", CityId = _fixture.CityId
            };
            foreignScope.Db.Branches.Add(foreignBranch);
            await foreignScope.Db.SaveChangesAsync();
        }
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.Restaurants.Where(r => r.RestaurantId == destination.RestaurantId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        var context = await Success(member.GetAsync(ContextUrl));
        var branches = context.GetProperty("branches").EnumerateArray().ToArray();
        Assert.DoesNotContain(branches, b => b.GetProperty("branchId").GetGuid() == destination.BranchId);
        Assert.DoesNotContain(branches, b => b.GetProperty("branchId").GetGuid() == foreignBranch.BranchId);
    }

    [Fact]
    public async Task ContextWithAllCapabilitiesDoesNotPersistChanges()
    {
        await CreateItem();
        await NewBranch();
        var observer = new ContextSaveObserver();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<NaacDbContext>(options => options.AddInterceptors(observer))));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await SqlServerApiFactory.SignInAsync(client, _fixture.Administrator);
        observer.SavedRows.Clear();
        var context = await Success(client.GetAsync(ContextUrl));
        Assert.Single(context.GetProperty("items").EnumerateArray());
        Assert.NotEmpty(context.GetProperty("units").EnumerateArray());
        Assert.NotEmpty(context.GetProperty("branches").EnumerateArray());
        Assert.All(context.GetProperty("branches").EnumerateArray(),
            branch => Assert.NotEmpty(branch.GetProperty("recordableItems").EnumerateArray()));
        Assert.All(context.GetProperty("restaurants").EnumerateArray(), r => Assert.Single(r.GetProperty("recipeItems").EnumerateArray()));
        Assert.Contains(context.GetProperty("restaurants").EnumerateArray(), r => r.GetProperty("products").GetArrayLength() == 0);
        Assert.Equal([0], observer.SavedRows);
    }

    private sealed class ContextSaveObserver : SaveChangesInterceptor
    {
        public List<int> SavedRows { get; } = [];

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            SavedRows.Add(result);
            return ValueTask.FromResult(result);
        }
    }
}
