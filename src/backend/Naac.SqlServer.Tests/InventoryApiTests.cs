using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;
using static System.Net.HttpStatusCode;

namespace Naac.SqlServer.Tests;

public sealed partial class InventoryApiTests : IAsyncLifetime
{
    private readonly TenantFixture _fixture = new();
    private SqlServerApiFactory _factory = null!;
    private HttpClient _client = null!;
    private Dictionary<string, Guid> _units = null!;
    private SeededTenant B => _fixture.B;
    private string Root => $"/api/organizations/{B.OrganizationId}";
    private string Items => $"{Root}/inventory/items";
    private string Product => $"{Root}/restaurants/{B.RestaurantId}/inventory/products/{B.ProductId}";
    private string Tracking => $"{Product}/tracking";
    private string Recipes => $"{Product}/recipes";

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _factory = new SqlServerApiFactory(_fixture.ConnectionString);
        await using var scope = _fixture.CreateScope(B);
        _units = await scope.Db.UnitsOfMeasure.ToDictionaryAsync(x => x.Code, x => x.UnitOfMeasureId);
        foreach (var key in new[] { "inventory.read", "inventory.record_movement", "recipes.manage" })
            scope.Db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = key });
        await scope.Db.SaveChangesAsync();
        _client = await _factory.LoginAsync(_fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        await _fixture.DisposeAsync();
    }

    private static async Task<JsonElement> Success(Task<HttpResponseMessage> operation)
    {
        using var response = await operation;
        Assert.Equal(OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task Expect(HttpStatusCode code, Task<HttpResponseMessage> operation)
    {
        using var response = await operation;
        Assert.Equal(code, response.StatusCode);
    }

    private object Item(string unit = "G", string kind = "Ingredient") =>
        new { name = " Item ", description = " Test ", itemKind = kind, baseUnitOfMeasureId = _units[unit] };

    private object Edit(bool active = true, string unit = "G", string kind = "Ingredient") =>
        new { name = "Edited", itemKind = kind, baseUnitOfMeasureId = _units[unit], isActive = active };

    private async Task<Guid> CreateItem(string unit = "G", string kind = "Ingredient") =>
        (await Success(_client.PostAsJsonAsync(Items, Item(unit, kind)))).GetProperty("inventoryItemId").GetGuid();

    private static object Mode(string trackingMode, Guid? directInventoryItemId = null, string? expectedVersion = null) =>
        new { trackingMode, directInventoryItemId, expectedVersion };

    private object Line(Guid inventoryItemId, string unit = "G", decimal quantity = 1) =>
        new { inventoryItemId, unitOfMeasureId = _units[unit], quantity, displayOrder = 0 };

    private static string Version(JsonElement value) => value.GetProperty("version").GetString()!;

    private async Task<(string Url, string Version)> Draft()
    {
        var draft = await Success(_client.PostAsJsonAsync(Recipes, new { name = " Version " }));
        return ($"{Recipes}/{draft.GetProperty("inventoryRecipeId").GetGuid()}", Version(draft));
    }

    private Task<HttpResponseMessage> Replace(string url, string expectedVersion, params object[] lines) =>
        _client.PutAsJsonAsync($"{url}/lines", new { expectedVersion, lines });

    private Task<HttpResponseMessage> Activate(string url, string expectedVersion) =>
        _client.PostAsJsonAsync($"{url}/activate", new { expectedVersion });

    [Theory]
    [InlineData(MembershipRoleScopeType.Organization, OK, OK)]
    [InlineData(MembershipRoleScopeType.Restaurant, Forbidden, OK)]
    [InlineData(MembershipRoleScopeType.Branch, Forbidden, Forbidden)]
    public async Task EachOperationUsesItsRealScope(MembershipRoleScopeType kind, HttpStatusCode items, HttpStatusCode recipes)
    {
        using var anonymous = _factory.CreateHttpsClient();
        await Expect(Unauthorized, anonymous.GetAsync(Items));
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        await Expect(Forbidden, member.GetAsync(Tracking));
        await Expect(Forbidden, member.GetAsync(Items));
        await using var scope = _fixture.CreateScope(B);
        var other = new Restaurant { OrganizationId = B.OrganizationId, Name = "Sibling" };
        scope.Db.AddRange(other, new MembershipRoleAssignment
        {
            OrganizationId = B.OrganizationId, RoleId = B.RoleId, MembershipId = B.OtherMembershipId,
            ScopeType = kind, RestaurantId = kind == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null,
            BranchId = kind == MembershipRoleScopeType.Branch ? B.BranchId : null
        });
        await scope.Db.SaveChangesAsync();
        await Expect(items, member.GetAsync(Items));
        await Expect(items, member.PostAsJsonAsync(Items, Item()));
        await Expect(recipes, member.GetAsync(Tracking));
        await Expect(recipes, member.PutAsJsonAsync(Tracking, Mode("NotTracked")));
        await Expect(recipes, member.PostAsJsonAsync(Recipes, new { name = "Test" }));
        var sibling = Tracking.Replace(B.RestaurantId.ToString(), other.RestaurantId.ToString());
        await Expect(kind == MembershipRoleScopeType.Organization ? NotFound : Forbidden, member.GetAsync(sibling));
        await Expect(NotFound, member.GetAsync(Recipes.Replace(B.RestaurantId.ToString(), _fixture.A.RestaurantId.ToString())));
        using var suspended = await _factory.LoginAsync(_fixture.SuspendedInA);
        await Expect(Forbidden, suspended.GetAsync(Items.Replace(B.OrganizationId.ToString(), _fixture.A.OrganizationId.ToString())));
        await scope.Db.Restaurants.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        await Expect(Conflict, _client.GetAsync(Tracking));
    }

    [Fact]
    public async Task ReadWriteAndRecipesAreIndependentAndRechecked()
    {
        await using var scope = _fixture.CreateScope(B);
        var grants = scope.Db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId);
        await grants.Where(p => p.PermissionKey == "inventory.read").ExecuteDeleteAsync();
        await Expect(Forbidden, _client.GetAsync(Items));
        var id = await CreateItem();
        await grants.Where(p => p.PermissionKey == "inventory.record_movement" || p.PermissionKey == "recipes.manage")
            .ExecuteDeleteAsync();
        scope.Db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "inventory.read" });
        await scope.Db.SaveChangesAsync();
        await Success(_client.GetAsync(Items));
        await Expect(Forbidden, _client.PutAsJsonAsync($"{Items}/{id}", Edit()));
        await Expect(Forbidden, _client.PostAsJsonAsync($"{Items}/{id}/units", new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1 }));
        await Expect(Forbidden, _client.GetAsync(Recipes));
    }

    [Fact]
    public async Task CanonicalUnitsAreExactAndDoNotExposeRestaurantUsage()
    {
        var id = await CreateItem();
        var url = $"{Items}/{id}/units";
        Task<HttpResponseMessage> Add(string unit, decimal factor) => _client.PostAsJsonAsync(url,
            new { unitOfMeasureId = _units[unit], baseQuantityPerUnit = factor });
        await Expect(Conflict, Add("G", 1));
        await Expect(BadRequest, Add("ML", 1));
        foreach (var factor in new[] { 0m, -1m, 0.0000000001m, 10000000000m })
            await Expect(BadRequest, Add("KG", factor));
        await Success(Add("KG", 1000.000000001m));
        await Expect(Conflict, Add("KG", 1));
        var row = Assert.Single((await Success(_client.GetAsync(Items))).EnumerateArray());
        Assert.Equal("Item", row.GetProperty("name").GetString());
        Assert.Equal("Test", row.GetProperty("description").GetString());
        Assert.Equal(1, row.GetProperty("baseUnit").GetProperty("baseQuantityPerUnit").GetDecimal());
        var alt = Assert.Single(row.GetProperty("units").EnumerateArray());
        Assert.Equal("Mass", alt.GetProperty("dimension").GetString());
        Assert.Equal(1000.000000001m, alt.GetProperty("baseQuantityPerUnit").GetDecimal());
        Assert.DoesNotContain("restaurant", row.GetRawText(), StringComparison.OrdinalIgnoreCase);
        await Success(_client.PutAsJsonAsync($"{url}/{_units["KG"]}", new { baseQuantityPerUnit = 1000, isActive = false }));
        await Success(_client.PutAsJsonAsync($"{Items}/{id}", Edit(false)));
        var inactive = Assert.Single((await Success(_client.GetAsync(Items))).EnumerateArray());
        Assert.False(inactive.GetProperty("isActive").GetBoolean());
        Assert.False(inactive.GetProperty("units")[0].GetProperty("isActive").GetBoolean());
        await using var scope = _fixture.CreateScope(B);
        Assert.Empty(scope.Db.InventoryBalances);
        Assert.Empty(scope.Db.InventoryMovements);
        Assert.Equal(_fixture.Administrator.Id, (await scope.Db.InventoryItems.SingleAsync()).UpdatedByUserId);
        Assert.Equal(4, await scope.Db.OrganizationAuditEvents.CountAsync(e =>
            e.ActionCode.StartsWith("inventory.") && e.ActorUserId == _fixture.Administrator.Id && e.OrganizationId == B.OrganizationId));
    }

    [Fact]
    public async Task ForeignIdentifiersAndForgedFieldsNeverModifyData()
    {
        var id = await CreateItem();
        var (url, version) = await Draft();
        var foreign = Guid.NewGuid();
        await using (var scope = _fixture.CreateScope(_fixture.A))
        {
            scope.Db.InventoryItems.Add(new InventoryItem
            {
                OrganizationId = _fixture.A.OrganizationId, InventoryItemId = foreign, Name = "Foreign",
                ItemKind = InventoryItemKind.FinishedGood, BaseUnitOfMeasureId = _units["EA"], Status = InventoryStatus.Active,
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
                CreatedByUserId = _fixture.Administrator.Id, UpdatedByUserId = _fixture.Administrator.Id
            });
            await scope.Db.SaveChangesAsync();
        }
        Assert.Single((await Success(_client.GetAsync(Items))).EnumerateArray());
        await Expect(NotFound, _client.PutAsJsonAsync($"{Items}/{foreign}", Edit()));
        await Expect(NotFound, _client.PutAsJsonAsync(Tracking, Mode("DirectStock", foreign)));
        await Expect(NotFound, Replace(url, version, Line(foreign)));
        await Expect(NotFound, _client.GetAsync(Tracking.Replace(B.ProductId.ToString(), _fixture.A.ProductId.ToString())));
        var wrong = url.Replace(B.ProductId.ToString(), B.SpareProductId.ToString());
        await Expect(NotFound, _client.GetAsync(wrong));
        await Expect(NotFound, Activate(wrong, version));
        await Expect(BadRequest, _client.PostAsJsonAsync(Items, new
        {
            name = "X", itemKind = "Ingredient", baseUnitOfMeasureId = _units["G"], organizationId = _fixture.A.OrganizationId
        }));
        await Expect(BadRequest, _client.PostAsJsonAsync(Recipes, new { name = "X", createdByUserId = Guid.NewGuid() }));
        await Expect(BadRequest, Replace(url, version, new
        {
            inventoryItemId = id, unitOfMeasureId = _units["G"], quantity = 1, displayOrder = 0, recipeId = Guid.NewGuid()
        }));
        Assert.Empty((await Success(_client.GetAsync(url))).GetProperty("lines").EnumerateArray());
    }

    [Fact]
    public async Task TrackingIsProductWideAndRequiresCurrentVersionAndFinishedCountItem()
    {
        var initial = await Success(_client.GetAsync(Tracking));
        Assert.Equal("NotTracked", initial.GetProperty("trackingMode").GetString());
        Assert.Null(initial.GetProperty("version").GetString());
        var ingredient = await CreateItem("EA");
        var mass = await CreateItem("G", "FinishedGood");
        var good = await CreateItem("EA", "FinishedGood");
        await Expect(Conflict, _client.PutAsJsonAsync(Tracking, Mode("DirectStock", ingredient)));
        await Expect(Conflict, _client.PutAsJsonAsync(Tracking, Mode("DirectStock", mass)));
        await Expect(BadRequest, _client.PutAsJsonAsync(Tracking, Mode("NotTracked", good)));
        await Expect(BadRequest, _client.PutAsJsonAsync(Tracking, Mode("DirectStock")));
        await Expect(Conflict, _client.PutAsJsonAsync(Tracking, Mode("RecipeTracked")));
        var explicitMode = await Success(_client.PutAsJsonAsync(Tracking, Mode("NotTracked")));
        await Expect(Conflict, _client.PutAsJsonAsync(Tracking, Mode("DirectStock", good)));
        var direct = await Success(_client.PutAsJsonAsync(Tracking, Mode("DirectStock", good, Version(explicitMode))));
        Assert.Equal(good, direct.GetProperty("directInventoryItemId").GetGuid());
        Assert.NotEqual(Version(explicitMode), Version(direct));
        await Expect(Conflict, _client.PutAsJsonAsync(Tracking, Mode("NotTracked", null, Version(explicitMode))));
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{good}", Edit(false, "EA", "FinishedGood")));
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{good}", Edit()));
        await Expect(BadRequest, _client.PutAsJsonAsync(Tracking, new
        {
            trackingMode = "NotTracked", directInventoryItemId = (Guid?)null, expectedVersion = Version(direct), productVariantId = B.VariantId
        }));
        await using var scope = _fixture.CreateScope(B);
        Assert.Equal(B.ProductId, (await scope.Db.ProductInventoryTrackings.SingleAsync()).ProductId);
    }

    [Fact]
    public async Task OnlyValidatedDraftsCanActivateAndOldVersionsRemainImmutable()
    {
        var id = await CreateItem();
        var (url, version) = await Draft();
        await Expect(Conflict, Activate(url, version));
        await Expect(Conflict, Replace(url, version, Line(id, "KG")));
        await Expect(Conflict, Replace(url, version, Line(id, "ML")));
        await Expect(Conflict, Replace(url, version, Line(id), Line(id)));
        await Expect(BadRequest, Replace(url, version, Line(id, quantity: 0.0000001m)));
        var units = $"{Items}/{id}/units";
        await Success(_client.PostAsJsonAsync(units, new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000 }));
        var saved = await Success(Replace(url, version, Line(id, "KG", 0.000001m)));
        Assert.NotEqual(version, Version(saved));
        await Expect(Conflict, Replace(url, version, Line(id)));
        await Expect(Conflict, Activate(url, version));
        Task<HttpResponseMessage> Unit(decimal factor, bool active) => _client.PutAsJsonAsync($"{units}/{_units["KG"]}",
            new { baseQuantityPerUnit = factor, isActive = active });
        await Expect(Conflict, Unit(5, true));
        await Success(Unit(1000, false));
        await Expect(Conflict, Activate(url, Version(saved)));
        await Success(Unit(1000, true));
        var first = await Success(Activate(url, Version(saved)));
        Assert.Equal("Active", first.GetProperty("status").GetString());
        await Expect(Conflict, Unit(1000, false));
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{id}", Edit(false)));
        await Expect(Conflict, Replace(url, Version(first), Line(id)));
        await Expect(Conflict, Activate(url, Version(first)));
        var tracking = await Success(_client.GetAsync(Tracking));
        Assert.Equal("RecipeTracked", tracking.GetProperty("trackingMode").GetString());
        var next = await Draft();
        var updated = await Success(Replace(next.Url, next.Version, Line(id)));
        await Success(Activate(next.Url, Version(updated)));
        var list = await Success(_client.GetAsync(Recipes));
        Assert.Equal(2, list[0].GetProperty("versionNumber").GetInt32());
        Assert.True(list[0].GetProperty("isActive").GetBoolean());
        Assert.Equal("Inactive", list[1].GetProperty("status").GetString());
        var current = await Success(_client.GetAsync(Tracking));
        Assert.NotEqual(Version(tracking), Version(current));
        await Success(_client.PutAsJsonAsync(Tracking, Mode("NotTracked", null, Version(current))));
        Assert.All((await Success(_client.GetAsync(Recipes))).EnumerateArray(),
            r => Assert.Equal("Inactive", r.GetProperty("status").GetString()));
        var old = await Success(_client.GetAsync(url));
        Assert.Equal(0.000001m, old.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
        await Expect(Conflict, Unit(1, true));
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{id}", Edit(kind: "Supply")));
    }

    [Fact]
    public async Task BalanceAndTransferHistoryProtectItemAndEnteredConversion()
    {
        var id = await CreateItem();
        var second = await CreateItem();
        var units = $"{Items}/{id}/units";
        await Success(_client.PostAsJsonAsync(units, new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1000 }));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        var destination = new Branch
        {
            OrganizationId = B.OrganizationId, RestaurantId = B.RestaurantId,
            CityId = _fixture.CityId, Name = "Destination", Address = "Test"
        };
        db.Branches.Add(destination);
        await db.SaveChangesAsync();
        var transferId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var actor = _fixture.Administrator.Id;
        var now = DateTime.UtcNow;
        db.AddRange(new InventoryBalance
        {
            OrganizationId = B.OrganizationId, BranchId = B.BranchId, InventoryItemId = second, UpdatedAtUtc = now
        }, new InventoryTransfer
        {
            OrganizationId = B.OrganizationId, InventoryTransferId = transferId, SourceBranchId = B.BranchId,
            DestinationBranchId = destination.BranchId, Status = InventoryTransferStatus.InTransit,
            CreatedAtUtc = now, CreatedByUserId = actor, DispatchedAtUtc = now, DispatchedByUserId = actor,
            ReasonCode = "RESTOCK"
        }, new InventoryTransferLine
        {
            OrganizationId = B.OrganizationId, InventoryTransferId = transferId, InventoryTransferLineId = lineId,
            InventoryItemId = id, RequestedBaseQuantity = 1000m, DispatchedBaseQuantity = 1000m
        });
        await db.SaveChangesAsync();
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{second}", Edit(unit: "KG")));
        await Expect(Conflict, _client.PutAsJsonAsync($"{Items}/{id}", Edit(kind: "Supply")));
        db.InventoryMovements.Add(new InventoryMovement
        {
            OrganizationId = B.OrganizationId, InventoryMovementId = Guid.NewGuid(), BranchId = B.BranchId,
            InventoryItemId = id, InventoryTransferLineId = lineId, MovementType = InventoryMovementType.TransferOut,
            EnteredQuantity = 1m, EnteredUnitOfMeasureId = _units["KG"], BaseQuantity = 1000m,
            Direction = InventoryDirection.Outbound, ReasonCode = "TRANSFER_OUT", OccurredAtUtc = now,
            ActorUserId = actor, IdempotencyKey = Guid.NewGuid()
        });
        await db.SaveChangesAsync();
        await Expect(Conflict, _client.PutAsJsonAsync($"{units}/{_units["KG"]}",
            new { baseQuantityPerUnit = 10, isActive = true }));
        Assert.Equal(1000m, (await db.InventoryItemUnits.SingleAsync()).BaseQuantityPerUnit);
    }

    [Fact]
    public async Task ConcurrentTrackingChangesRequireANewVersion()
    {
        var item = await CreateItem("EA", "FinishedGood");
        var version = Version(await Success(_client.PutAsJsonAsync(Tracking, Mode("NotTracked"))));
        var results = await Task.WhenAll(
            _client.PutAsJsonAsync(Tracking, Mode("DirectStock", item, version)),
            _client.PutAsJsonAsync(Tracking, Mode("NotTracked", null, version)));
        Assert.Equal([OK, Conflict], results.Select(r => r.StatusCode).Order());
        var current = await Success(_client.GetAsync(Tracking));
        Assert.NotEqual(version, Version(current));
        await using var scope = _fixture.CreateScope(B);
        Assert.Equal(2, await scope.Db.OrganizationAuditEvents.CountAsync(e => e.ActionCode == "inventory.tracking.changed"));
    }

    [Fact]
    public async Task ConcurrentLineReplacementsHaveOneWinner()
    {
        var id = await CreateItem();
        var (url, version) = await Draft();
        var responses = await Task.WhenAll(Replace(url, version, Line(id)), Replace(url, version, Line(id, quantity: 2)));
        Assert.Equal([OK, Conflict], responses.Select(r => r.StatusCode).Order());
        var detail = await Success(_client.GetAsync(url));
        Assert.Single(detail.GetProperty("lines").EnumerateArray());
        Assert.NotEqual(version, Version(detail.GetProperty("recipe")));
        await using var scope = _fixture.CreateScope(B);
        Assert.Single(scope.Db.OrganizationAuditEvents.Where(e => e.ActionCode == "inventory.recipe.lines-replaced"));
    }

    [Fact]
    public async Task FailedActivationRestoresPreviousRecipeTrackingAndAudit()
    {
        var item = await CreateItem();
        var first = await Draft();
        await Success(Activate(first.Url, Version(await Success(Replace(first.Url, first.Version, Line(item))))));
        var second = await Draft();
        var version = Version(await Success(Replace(second.Url, second.Version, Line(item))));
        var before = Version(await Success(_client.GetAsync(Tracking)));
        var failure = new OrganizationManagementTests.FailAfterAudit();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<NaacDbContext>(options => options.AddInterceptors(failure))));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await SqlServerApiFactory.SignInAsync(client, _fixture.Administrator);
        await Expect(Conflict, client.PostAsJsonAsync($"{second.Url}/activate", new { expectedVersion = version }));
        Assert.True(failure.Triggered);
        Assert.Equal(before, Version(await Success(_client.GetAsync(Tracking))));
        var recipes = await Success(_client.GetAsync(Recipes));
        Assert.Equal("Draft", recipes[0].GetProperty("status").GetString());
        Assert.Equal("Active", recipes[1].GetProperty("status").GetString());
        await using var scope = _fixture.CreateScope(B);
        Assert.False(await scope.Db.OrganizationAuditEvents.AnyAsync(e => e.ActionCode == "inventory.recipe.inactivated"));
    }
}
