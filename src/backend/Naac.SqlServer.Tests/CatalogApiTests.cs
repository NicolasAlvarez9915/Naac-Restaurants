using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class CatalogApiTests : IAsyncLifetime
{
    private readonly TenantFixture _fixture = new();
    private SqlServerApiFactory _factory = null!;
    private HttpClient _admin = null!;
    private SeededTenant B => _fixture.B;
    private string Context => $"/api/organizations/{B.OrganizationId}/catalog/context";
    private string Root => $"/api/organizations/{B.OrganizationId}/restaurants/{B.RestaurantId}";
    private string Admin => $"{Root}/catalog";
    private string Sale => $"{Root}/branches/{B.BranchId}/catalog";
    private string Publication => $"{Sale}/products/{B.ProductId}";
    private string VariantPrice => $"{Publication}/prices/variants/{B.VariantId}";
    private string OptionPrice => $"{Publication}/modifier-groups/{B.GroupId}/options/{B.OptionId}/price";
    private static readonly object Enabled = new { isEnabled = true, availabilityStatus = "Available" };
    private static readonly object Disabled = new { isEnabled = false, availabilityStatus = "Available" };

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _factory = new SqlServerApiFactory(_fixture.ConnectionString);
        await using var scope = _fixture.CreateScope(B);
        foreach (var key in new[] { "catalog.read", "catalog.products.manage", "catalog.availability.manage", "catalog.prices.manage" })
        {
            scope.Db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = key });
        }
        await scope.Db.SaveChangesAsync();
        _admin = await _factory.LoginAsync(_fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _admin?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        await _fixture.DisposeAsync();
    }

    private static object Price(decimal amount, Guid? expectedPriceId = null) => new { amount, expectedPriceId };
    private static object Item(string name, bool isActive = true) => new { name, isActive, displayOrder = 0 };
    private static object Product(Guid categoryId, bool isActive = true) =>
        new { categoryId, name = " Combo ", displayOrder = 1, isActive };

    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> response)
    {
        using var result = await response;
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task Expect(HttpStatusCode status, Task<HttpResponseMessage> response)
    {
        using var result = await response;
        Assert.Equal(status, result.StatusCode);
    }

    private async Task<JsonElement[]> History(string url) =>
        (await Ok(_admin.GetAsync(url))).GetProperty("history").EnumerateArray().ToArray();

    private async Task<JsonElement[]> Categories() =>
        (await Ok(_admin.GetAsync(Sale))).GetProperty("categories").EnumerateArray().ToArray();

    [Theory]
    [InlineData("catalog.read", MembershipRoleScopeType.Branch)]
    [InlineData("catalog.prices.manage", MembershipRoleScopeType.Branch)]
    [InlineData("catalog.prices.manage", MembershipRoleScopeType.Restaurant)]
    [InlineData("catalog.prices.manage", MembershipRoleScopeType.Organization)]
    [InlineData("catalog.products.manage", MembershipRoleScopeType.Restaurant)]
    [InlineData("catalog.products.manage", MembershipRoleScopeType.Organization)]
    [InlineData("catalog.availability.manage", MembershipRoleScopeType.Branch)]
    public async Task SelectionExposesOnlyEffectiveResourcesAndCapabilities(string key, MembershipRoleScopeType kind)
    {
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        await db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId && p.PermissionKey != key)
            .ExecuteDeleteAsync();
        var other = new Restaurant { OrganizationId = B.OrganizationId, Name = "Other" };
        db.Restaurants.Add(other);
        await db.SaveChangesAsync();
        Branch NewBranch(Guid restaurant, string name) => new()
        {
            OrganizationId = B.OrganizationId, RestaurantId = restaurant, CityId = _fixture.CityId,
            Name = name, Address = "Street"
        };
        var sibling = NewBranch(B.RestaurantId, "Sibling");
        var outside = NewBranch(other.RestaurantId, "Outside");
        var inactive = NewBranch(B.RestaurantId, "Inactive");
        inactive.Status = BranchStatus.Inactive;
        db.AddRange(sibling, outside, inactive, new MembershipRoleAssignment
        {
            OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
            ScopeType = kind, BranchId = kind == MembershipRoleScopeType.Branch ? B.BranchId : null,
            RestaurantId = kind == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null
        });
        await db.SaveChangesAsync();
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        var restaurants = (await Ok(member.GetAsync(Context))).EnumerateArray().ToArray();
        var all = kind == MembershipRoleScopeType.Organization;
        var products = key == "catalog.products.manage";
        var prices = key == "catalog.prices.manage";
        Assert.Equal(all ? 2 : 1, restaurants.Length);
        var parent = Assert.Single(restaurants, r => r.GetProperty("restaurantId").GetGuid() == B.RestaurantId);
        Assert.Equal(["branches", "canManageProducts", "name", "restaurantId"], parent.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(products, parent.GetProperty("canManageProducts").GetBoolean());
        var branches = restaurants.SelectMany(r => r.GetProperty("branches").EnumerateArray()).ToArray();
        var expected = new List<Guid>();
        if (!products)
        {
            expected.Add(B.BranchId);
            if (kind != MembershipRoleScopeType.Branch) expected.Add(sibling.BranchId);
            if (all) expected.Add(outside.BranchId);
        }
        Assert.Equal(expected.Order(), branches.Select(b => b.GetProperty("branchId").GetGuid()).Order());
        foreach (var b in branches)
        {
            Assert.Equal(["branchId", "canManageAvailability", "canManagePrices", "canRead", "name"],
                b.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(key == "catalog.read", b.GetProperty("canRead").GetBoolean());
            Assert.Equal(prices, b.GetProperty("canManagePrices").GetBoolean());
            Assert.Equal(key == "catalog.availability.manage", b.GetProperty("canManageAvailability").GetBoolean());
        }

        await Expect(prices ? HttpStatusCode.OK : HttpStatusCode.Forbidden, member.GetAsync($"{Sale}/price-products"));
        await Expect(products ? HttpStatusCode.OK : HttpStatusCode.Forbidden, member.GetAsync($"{Admin}/products"));
        await Expect(key == "catalog.read" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, member.GetAsync(Sale));
        await Expect(key == "catalog.availability.manage" ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            member.GetAsync($"{Sale}/products"));
        if (kind == MembershipRoleScopeType.Branch)
        {
            var siblingUrl = $"{Root}/branches/{sibling.BranchId}/catalog";
            await Expect(HttpStatusCode.Forbidden, member.GetAsync(siblingUrl));
            await Expect(HttpStatusCode.Forbidden, member.GetAsync($"{siblingUrl}/price-products"));
        }
        if (all)
        {
            other.Status = RestaurantStatus.Inactive;
            await db.SaveChangesAsync();
            var remaining = Assert.Single((await Ok(member.GetAsync(Context))).EnumerateArray());
            Assert.Equal(B.RestaurantId, remaining.GetProperty("restaurantId").GetGuid());
        }
        await db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId).ExecuteDeleteAsync();
        await Expect(HttpStatusCode.Forbidden, member.GetAsync(Context));
        await Expect(HttpStatusCode.Forbidden, member.GetAsync($"{Sale}/price-products"));
    }

    [Fact]
    public async Task PricingCanMaintainConfiguredProductsButCannotPublishOrConfigure()
    {
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        await db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId && p.PermissionKey != "catalog.prices.manage")
            .ExecuteDeleteAsync();
        var url = $"{Sale}/price-products";
        var spare = $"{Sale}/products/{B.SpareProductId}";
        var product = Assert.Single((await Ok(_admin.GetAsync(url))).EnumerateArray());
        Assert.Equal(["availabilityStatus", "categoryId", "categoryName", "isEnabled", "name", "productId"],
            product.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(B.ProductId, product.GetProperty("productId").GetGuid());
        Assert.False(product.GetProperty("isEnabled").GetBoolean());
        await Expect(HttpStatusCode.Forbidden, _admin.PostAsJsonAsync(spare, new { }));
        await Expect(HttpStatusCode.Forbidden, _admin.PutAsJsonAsync(Publication, Enabled));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{spare}/prices/base", Price(10)));
        var current = Assert.Single(await History($"{Publication}/prices")).GetProperty("priceId").GetGuid();
        await Ok(_admin.PutAsJsonAsync(VariantPrice, Price(450, current)));
        Assert.Equal(450m, (await History($"{Publication}/prices"))[0].GetProperty("amount").GetDecimal());
        db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "catalog.availability.manage" });
        await db.SaveChangesAsync();
        await Ok(_admin.PostAsJsonAsync(spare, new { }));
        await Ok(_admin.PutAsJsonAsync(Publication, Enabled));
        var rows = (await Ok(_admin.GetAsync(url))).EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Contains(rows, p => p.GetProperty("productId").GetGuid() == B.ProductId && p.GetProperty("isEnabled").GetBoolean());
        Assert.Contains(rows, p => p.GetProperty("productId").GetGuid() == B.SpareProductId && !p.GetProperty("isEnabled").GetBoolean());
    }

    [Fact]
    public async Task SelectionRequiresSessionMembershipAndMatchingHierarchy()
    {
        using var anonymous = _factory.CreateHttpsClient();
        using var suspended = await _factory.LoginAsync(_fixture.SuspendedInA);
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        foreach (var url in new[] { Context, $"{Sale}/price-products" })
        {
            await Expect(HttpStatusCode.Unauthorized, anonymous.GetAsync(url));
            var foreign = url.Replace(B.OrganizationId.ToString(), _fixture.A.OrganizationId.ToString());
            await Expect(HttpStatusCode.Forbidden, suspended.GetAsync(foreign));
            await Expect(HttpStatusCode.Forbidden, member.GetAsync(foreign));
        }
        await Expect(HttpStatusCode.NotFound, _admin.GetAsync($"{Root}/branches/{_fixture.A.BranchId}/catalog/price-products"));
        await Expect(HttpStatusCode.NotFound, _admin.GetAsync($"{Sale.Replace(B.RestaurantId.ToString(), _fixture.A.RestaurantId.ToString())}/price-products"));
    }

    [Theory]
    [InlineData(MembershipRoleScopeType.Organization)]
    [InlineData(MembershipRoleScopeType.Restaurant)]
    [InlineData(MembershipRoleScopeType.Branch)]
    public async Task ScopeIsResolvedAgainstRealRestaurantAndBranch(MembershipRoleScopeType kind)
    {
        using var anonymous = _factory.CreateHttpsClient();
        await Expect(HttpStatusCode.Unauthorized, anonymous.GetAsync(Sale));
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        await Expect(HttpStatusCode.Forbidden, member.GetAsync(Sale));
        await Expect(HttpStatusCode.Forbidden, member.GetAsync($"{Publication}/prices"));
        await Expect(HttpStatusCode.Forbidden, member.PutAsJsonAsync(Publication, Enabled));
        await Expect(HttpStatusCode.Forbidden, member.PostAsJsonAsync($"{Admin}/categories", Item("Test")));
        await using var scope = _fixture.CreateScope(B);
        var sibling = new Branch
        {
            OrganizationId = B.OrganizationId, RestaurantId = B.RestaurantId,
            Name = "Sibling", Address = "Street", CityId = _fixture.CityId
        };
        var restaurant = new Restaurant { OrganizationId = B.OrganizationId, Name = "Other" };
        scope.Db.AddRange(sibling, restaurant, new MembershipRoleAssignment
        {
            OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
            ScopeType = kind, BranchId = kind == MembershipRoleScopeType.Branch ? B.BranchId : null,
            RestaurantId = kind == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null
        });
        await scope.Db.SaveChangesAsync();
        await Ok(member.GetAsync(Sale));
        await Ok(member.GetAsync($"{Publication}/prices"));
        await Ok(member.PutAsJsonAsync(Publication, Enabled));
        var siblingUrl = $"{Root}/branches/{sibling.BranchId}/catalog";
        var brand = kind == MembershipRoleScopeType.Branch ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
        await Expect(brand, member.GetAsync($"{Admin}/products"));
        await Expect(brand, member.GetAsync(siblingUrl));
        await Expect(brand, member.GetAsync($"{siblingUrl}/products"));
        var other = Root.Replace(B.RestaurantId.ToString(), restaurant.RestaurantId.ToString());
        await Expect(kind == MembershipRoleScopeType.Organization ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            member.GetAsync($"{other}/catalog/products"));
        await Expect(HttpStatusCode.NotFound, member.GetAsync($"{other}/branches/{B.BranchId}/catalog"));
        await Expect(HttpStatusCode.NotFound, _admin.GetAsync($"{siblingUrl}/products/{B.ProductId}/prices"));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{other}/catalog/products/{B.ProductId}", Product(B.CategoryId)));
    }

    [Fact]
    public async Task SaleReadDoesNotGrantManagementAndInactiveParentsBlockOperations()
    {
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId && p.PermissionKey != "catalog.read")
            .ExecuteDeleteAsync();
        await Ok(_admin.GetAsync(Sale));
        foreach (var url in new[] { $"{Admin}/products", $"{Sale}/products", $"{Publication}/prices", $"{Publication}/option-prices" })
        {
            await Expect(HttpStatusCode.Forbidden, _admin.GetAsync(url));
        }
        await Expect(HttpStatusCode.Forbidden, _admin.PutAsJsonAsync(OptionPrice, Price(0)));
        await scope.Db.Branches.ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Inactive));
        await Expect(HttpStatusCode.Conflict, _admin.GetAsync(Sale));
        await scope.Db.Branches.ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Active));
        await scope.Db.Restaurants.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        await Expect(HttpStatusCode.Conflict, _admin.GetAsync(Sale));
    }

    [Fact]
    public async Task ForeignIdsAndUnknownFieldsAreRejectedWithoutLeakingHistory()
    {
        var a = _fixture.A;
        foreach (var url in new[]
        {
            $"{Root}/branches/{a.BranchId}/catalog", $"{Admin}/products?categoryId={a.CategoryId}",
            $"{Admin}/products/{a.ProductId}/variants", $"{Admin}/modifier-groups/{a.GroupId}/options",
            $"{Admin}/products/{a.ProductId}/modifier-groups", $"{Sale}/products/{a.ProductId}/prices",
            $"{Sale}/products/{a.ProductId}/option-prices", $"{Root.Replace(B.RestaurantId.ToString(), a.RestaurantId.ToString())}/catalog/products"
        })
        {
            await Expect(HttpStatusCode.NotFound, _admin.GetAsync(url));
        }

        await Expect(HttpStatusCode.NotFound, _admin.PostAsJsonAsync($"{Admin}/products", Product(a.CategoryId)));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{Admin}/categories/{a.CategoryId}", Item("X")));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{Admin}/products/{B.ProductId}/variants/{a.VariantId}", Item("X")));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{Admin}/modifier-groups/{B.GroupId}/options/{a.OptionId}", Item("X")));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{Publication}/prices/variants/{a.VariantId}", Price(0)));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync(OptionPrice.Replace(B.OptionId.ToString(), a.OptionId.ToString()), Price(0)));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync(OptionPrice.Replace(B.GroupId.ToString(), a.GroupId.ToString()), Price(0)));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync($"{Sale}/products/{a.ProductId}", Enabled));
        await Expect(HttpStatusCode.BadRequest, _admin.PostAsJsonAsync($"{Admin}/categories",
            new { name = "X", displayOrder = 0, isActive = true, organizationId = a.OrganizationId }));
        await Expect(HttpStatusCode.BadRequest, _admin.PutAsJsonAsync(VariantPrice,
            new { amount = 1, expectedPriceId = (Guid?)null, changedByUserId = _fixture.Administrator.Id }));
        await Expect(HttpStatusCode.BadRequest, _admin.PutAsJsonAsync(VariantPrice,
            new { amount = 1, expectedPriceId = (Guid?)null, validFromUtc = "2000-01-01" }));
        await Expect(HttpStatusCode.BadRequest, _admin.PutAsJsonAsync(Publication,
            new { isEnabled = true, availabilityStatus = "Available", paymentStatus = "Paid" }));
        Assert.Equal(B.VariantId, Assert.Single(await History($"{Publication}/prices")).GetProperty("productVariantId").GetGuid());
        Assert.Equal(B.OptionId, Assert.Single(await History($"{Publication}/option-prices")).GetProperty("modifierOptionId").GetGuid());
        await using var scope = _fixture.CreateScope(B);
        Assert.Single(scope.Db.OrganizationAuditEvents);
    }

    [Fact]
    public async Task ComboCanBeCreatedWithoutIngredientsAndPublishedOnlyWithAValidBasePrice()
    {
        var categories = $"{Admin}/categories";
        await Expect(HttpStatusCode.BadRequest, _admin.PostAsJsonAsync(categories, Item(" ")));
        await Expect(HttpStatusCode.BadRequest, _admin.PostAsJsonAsync(categories, Item(new string('x', 121))));
        var categoryId = (await Ok(_admin.PostAsJsonAsync(categories, Item(" Combos ")))).GetProperty("categoryId").GetGuid();
        await Expect(HttpStatusCode.Conflict, _admin.PostAsJsonAsync(categories, Item("Combos")));
        var products = $"{Admin}/products";
        var id = (await Ok(_admin.PostAsJsonAsync(products, Product(categoryId)))).GetProperty("productId").GetGuid();
        await Ok(_admin.PostAsJsonAsync(products, Product(categoryId, false)));
        var filtered = await Ok(_admin.GetAsync($"{products}?categoryId={categoryId}&isActive=true"));
        Assert.Equal("Combo", Assert.Single(filtered.EnumerateArray()).GetProperty("name").GetString());
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{categories}/{categoryId}", Item("Combos", false)));
        var publication = $"{Sale}/products/{id}";
        var price = $"{publication}/prices/base";
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync(price, Price(0)));
        Assert.False((await Ok(_admin.PostAsJsonAsync(publication, new { }))).GetProperty("isEnabled").GetBoolean());
        await Expect(HttpStatusCode.Conflict, _admin.PostAsJsonAsync(publication, new { }));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(publication, Enabled));
        await Ok(_admin.PutAsJsonAsync(price, Price(0)));
        await Ok(_admin.PutAsJsonAsync(publication, Enabled));
        var category = Assert.Single(await Categories());
        Assert.Equal("Combos", category.GetProperty("name").GetString());
        var sold = Assert.Single(category.GetProperty("products").EnumerateArray());
        Assert.Equal(0m, sold.GetProperty("baseAmount").GetDecimal());
        Assert.Empty(sold.GetProperty("variants").EnumerateArray());
        await Ok(_admin.PutAsJsonAsync(publication, Disabled));
        await Ok(_admin.PutAsJsonAsync($"{products}/{id}", Product(categoryId, false)));
        await Ok(_admin.PutAsJsonAsync($"{categories}/{categoryId}", Item("Combos", false)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(publication, Enabled));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{products}/{id}", Product(categoryId)));
        await Expect(HttpStatusCode.Conflict, _admin.PostAsJsonAsync(products, Product(categoryId)));
        Assert.Single(await History($"{publication}/prices"));
        Assert.Empty(await Categories());
    }

    [Fact]
    public async Task FirstVariantClosesBaseOnlyAfterEveryEnabledBranchHasItsPrice()
    {
        var id = B.SpareProductId;
        var url = $"{Admin}/products/{id}/variants";
        var product = $"{Sale}/products/{id}";
        await using var scope = _fixture.CreateScope(B);
        var sibling = new Branch
        {
            OrganizationId = B.OrganizationId, RestaurantId = B.RestaurantId, CityId = _fixture.CityId,
            Name = "Second", Address = "Street"
        };
        scope.Db.Branches.Add(sibling);
        await scope.Db.SaveChangesAsync();
        var second = $"{Root}/branches/{sibling.BranchId}/catalog/products/{id}";
        foreach (var location in new[] { product, second })
        {
            await Ok(_admin.PostAsJsonAsync(location, new { }));
            await Ok(_admin.PutAsJsonAsync($"{location}/prices/base", Price(500)));
            await Ok(_admin.PutAsJsonAsync(location, Enabled));
        }

        await Expect(HttpStatusCode.Conflict, _admin.PostAsJsonAsync(url, Item("Large")));
        var variant = (await Ok(_admin.PostAsJsonAsync(url, Item("Large", false)))).GetProperty("productVariantId").GetGuid();
        await Ok(_admin.PutAsJsonAsync($"{product}/prices/variants/{variant}", Price(1000)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{url}/{variant}", Item("Large")));
        Assert.Equal(2, await scope.Db.BranchPrices.CountAsync(p => p.ProductId == id && p.ProductVariantId == null && p.ValidToUtc == null));
        Assert.False(await scope.Db.OrganizationAuditEvents.AnyAsync(e => e.ActionCode == "catalog.price.base-closed"));
        await Ok(_admin.PutAsJsonAsync($"{second}/prices/variants/{variant}", Price(2000)));
        await Ok(_admin.PutAsJsonAsync($"{url}/{variant}", Item("Large")));
        Assert.Equal(2, await scope.Db.BranchPrices.CountAsync(p => p.ProductId == id && p.ValidToUtc != null));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{product}/prices/base", Price(1)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{url}/{variant}", Item("Large", false)));
        await Ok(_admin.PutAsJsonAsync(product, Disabled));
        await Ok(_admin.PutAsJsonAsync(second, Disabled));
        await Ok(_admin.PutAsJsonAsync($"{url}/{variant}", Item("Large", false)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(product, Enabled));
        await Ok(_admin.PutAsJsonAsync($"{product}/prices/base", Price(700)));
        await Ok(_admin.PutAsJsonAsync(product, Enabled));
    }

    [Fact]
    public async Task GroupsRequireSufficientOptionsAndCurrentExtrasBeforePublication()
    {
        var groups = $"{Admin}/modifier-groups";
        var group = (await Ok(_admin.PostAsJsonAsync(groups, Item("Sauces")))).GetProperty("modifierGroupId").GetGuid();
        var options = $"{groups}/{group}/options";
        var link = $"{Admin}/products/{B.ProductId}/modifier-groups/{group}";
        var required = new { minimumSelections = 1, maximumSelections = 2, displayOrder = 2 };
        await Expect(HttpStatusCode.BadRequest, _admin.PutAsJsonAsync(link,
            new { minimumSelections = 2, maximumSelections = 1, displayOrder = 0 }));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(link, required));
        var option = (await Ok(_admin.PostAsJsonAsync(options, Item("Hot")))).GetProperty("modifierOptionId").GetGuid();
        await Ok(_admin.PutAsJsonAsync(link, required));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync($"{options}/{option}", Item("Hot", false)));
        await Expect(HttpStatusCode.NotFound, _admin.PutAsJsonAsync(OptionPrice.Replace(B.OptionId.ToString(), option.ToString()), Price(1)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(Publication, Enabled));
        var extra = $"{Publication}/modifier-groups/{group}/options/{option}/price";
        var first = (await Ok(_admin.PutAsJsonAsync(extra, Price(10)))).GetProperty("priceId").GetGuid();
        await Ok(_admin.PutAsJsonAsync(extra, Price(0, first)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(extra, Price(30, first)));
        await Ok(_admin.PutAsJsonAsync(Publication, Enabled));
        await Expect(HttpStatusCode.Conflict, _admin.PostAsJsonAsync(options, Item("Unpriced")));
        var product = Assert.Single(Assert.Single(await Categories()).GetProperty("products").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, product.GetProperty("baseAmount").ValueKind);
        Assert.Equal(12000.50m, Assert.Single(product.GetProperty("variants").EnumerateArray()).GetProperty("amount").GetDecimal());
        var rules = product.GetProperty("modifierGroups").EnumerateArray().ToArray();
        Assert.Equal(2, rules.Length);
        Assert.Equal("Sauces", rules[1].GetProperty("name").GetString());
        Assert.Equal(1, rules[1].GetProperty("minimumSelections").GetInt32());
        Assert.Equal(0m, Assert.Single(rules[1].GetProperty("options").EnumerateArray()).GetProperty("amount").GetDecimal());
        Assert.DoesNotContain("validFromUtc", product.GetRawText());
        Assert.DoesNotContain("changedBy", product.GetRawText());
        await Ok(_admin.PutAsJsonAsync($"{groups}/{group}", Item("Sauces", false)));
        var remaining = Assert.Single(Assert.Single(await Categories()).GetProperty("products").EnumerateArray());
        Assert.Single(remaining.GetProperty("modifierGroups").EnumerateArray());
        await Ok(_admin.PutAsJsonAsync($"{Admin}/modifier-groups/{B.GroupId}/options/{B.OptionId}", Item("Bread", false)));
        var noOptions = Assert.Single(Assert.Single(await Categories()).GetProperty("products").EnumerateArray());
        Assert.Empty(noOptions.GetProperty("modifierGroups")[0].GetProperty("options").EnumerateArray());
        await Ok(_admin.PutAsJsonAsync(Publication, new { isEnabled = true, availabilityStatus = "Unavailable" }));
        Assert.Empty(await Categories());
        var statuses = await Ok(_admin.GetAsync($"{Sale}/products"));
        Assert.Contains(statuses.EnumerateArray(), p => p.GetProperty("availabilityStatus").GetString() == "Unavailable");
        Assert.Equal(3, (await History($"{Publication}/option-prices")).Length);
    }

    [Fact]
    public async Task FuturePriceCannotBeClosedOrSoldEvenWhenPublicationIsEnabled()
    {
        await Ok(_admin.PutAsJsonAsync(Publication, Enabled));
        Assert.Single(await Categories());
        await using var scope = _fixture.CreateScope(B);
        var future = DateTime.UtcNow.AddDays(1);
        await scope.Db.BranchPrices.ExecuteUpdateAsync(s => s.SetProperty(p => p.ValidFromUtc, future));
        var price = await scope.Db.BranchPrices.SingleAsync();
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(VariantPrice, Price(1, price.BranchPriceId)));
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(Publication, Enabled));
        Assert.Empty(await Categories());
        Assert.Null(Assert.Single(await History($"{Publication}/prices")).GetProperty("validToUtc").GetString());
        Assert.False(await scope.Db.OrganizationAuditEvents.AnyAsync(e => e.ActionCode == "catalog.price.changed"));
    }

    [Fact]
    public async Task ConcurrentPriceReplacementHasOneWinnerAndPreservesClosedHistory()
    {
        var url = $"{Publication}/prices";
        var old = Assert.Single(await History(url));
        var id = old.GetProperty("priceId").GetGuid();
        foreach (var invalid in new[] { -1m, 0.001m, 100000000000000000m })
        {
            await Expect(HttpStatusCode.BadRequest, _admin.PutAsJsonAsync(VariantPrice, Price(invalid, id)));
        }
        await Expect(HttpStatusCode.Conflict, _admin.PutAsJsonAsync(VariantPrice, Price(5)));
        var responses = await Task.WhenAll(_admin.PutAsJsonAsync(VariantPrice, Price(15, id)),
            _admin.PutAsJsonAsync(VariantPrice, Price(25, id)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var history = await History(url);
        Assert.Equal(2, history.Length);
        Assert.Equal(12000.50m, history[1].GetProperty("amount").GetDecimal());
        Assert.Equal(history[0].GetProperty("validFromUtc").GetDateTime(), history[1].GetProperty("validToUtc").GetDateTime());
        Assert.True(history[1].GetProperty("validFromUtc").GetDateTime() < history[1].GetProperty("validToUtc").GetDateTime());
        Assert.Equal(JsonValueKind.Null, history[0].GetProperty("validToUtc").ValueKind);
        await using var scope = _fixture.CreateScope(B);
        var audit = await scope.Db.OrganizationAuditEvents.SingleAsync(e => e.ActionCode == "catalog.price.changed");
        Assert.Equal(_fixture.Administrator.Id, audit.ActorUserId);
        Assert.Equal(_fixture.Administrator.Id, (await scope.Db.BranchPrices.SingleAsync(p => p.ValidToUtc == null)).ChangedByUserId);
    }

    [Fact]
    public async Task FailureAfterAuditRollsBackClosingAndReplacement()
    {
        var failure = new OrganizationManagementTests.FailAfterAudit();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<NaacDbContext>(options => options.AddInterceptors(failure))));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await SqlServerApiFactory.SignInAsync(client, _fixture.Administrator);
        var id = Assert.Single(await History($"{Publication}/prices")).GetProperty("priceId").GetGuid();
        await Expect(HttpStatusCode.Conflict, client.PutAsJsonAsync(VariantPrice, Price(42, id)));
        Assert.True(failure.Triggered);
        await using var scope = _fixture.CreateScope(B);
        var price = await scope.Db.BranchPrices.SingleAsync();
        Assert.Equal(id, price.BranchPriceId);
        Assert.Null(price.ValidToUtc);
        Assert.Equal("test.seeded", (await scope.Db.OrganizationAuditEvents.SingleAsync()).ActionCode);
    }
}
