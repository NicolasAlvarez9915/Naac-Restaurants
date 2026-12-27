using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;
using static System.Net.HttpStatusCode;

namespace Naac.SqlServer.Tests;

public sealed class KitchenRoutingApiTests : IAsyncLifetime
{
    private readonly TenantFixture _fixture = new();
    private SqlServerApiFactory _factory = null!;
    private HttpClient _client = null!;
    private SeededTenant B => _fixture.B;
    private string BranchUrl(Guid restaurantId, Guid branchId) =>
        $"/api/organizations/{B.OrganizationId}/restaurants/{restaurantId}/branches/{branchId}/kitchen";
    private string Kitchen => BranchUrl(B.RestaurantId, B.BranchId);
    private string Context => $"{Kitchen}/routing-context";
    private string BranchContext => $"/api/organizations/{B.OrganizationId}/kitchen/context";
    private string Stations => $"{Kitchen}/stations";
    private string Routes => $"{Kitchen}/routes";

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _factory = new SqlServerApiFactory(_fixture.ConnectionString);
        await using var scope = _fixture.CreateScope(B);
        scope.Db.OrganizationRolePermissions.Add(new()
        {
            RoleId = B.RoleId,
            PermissionKey = "kitchen.routing.manage"
        });
        await scope.Db.SaveChangesAsync();
        _client = await _factory.LoginAsync(_fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task ContextChecksPermissionScopeTenantAndActiveResources()
    {
        var initial = await Success(_client.GetAsync(Context));
        Assert.Empty(initial.GetProperty("stations").EnumerateArray());
        Assert.Empty(initial.GetProperty("routes").EnumerateArray());
        Assert.Contains(initial.GetProperty("categories").EnumerateArray(),
            c => c.GetProperty("categoryId").GetGuid() == B.CategoryId
                && c.GetProperty("name").GetString() == "Lunch"
                && c.GetProperty("status").GetString() == "Active");
        Assert.Contains(initial.GetProperty("products").EnumerateArray(),
            p => p.GetProperty("productId").GetGuid() == B.ProductId
                && p.GetProperty("name").GetString() == "Soup"
                && p.GetProperty("status").GetString() == "Active");
        var accessible = await Success(_client.GetAsync(BranchContext));
        Assert.Contains(accessible.EnumerateArray(), r =>
            r.GetProperty("restaurantId").GetGuid() == B.RestaurantId
            && r.GetProperty("branches").EnumerateArray().Any(b =>
                b.GetProperty("branchId").GetGuid() == B.BranchId));

        var sibling = new Branch
        {
            OrganizationId = B.OrganizationId,
            RestaurantId = B.RestaurantId,
            CityId = _fixture.CityId,
            Name = "Sibling branch",
            Address = "Test address"
        };
        await using (var scope = _fixture.CreateScope(B))
        {
            scope.Db.Branches.Add(sibling);
            await scope.Db.MembershipRoleAssignments.AddAsync(new()
            {
                OrganizationId = B.OrganizationId,
                MembershipId = B.OtherMembershipId,
                RoleId = B.RoleId,
                ScopeType = MembershipRoleScopeType.Branch,
                BranchId = B.BranchId
            });
            await scope.Db.SaveChangesAsync();
        }

        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        await Success(member.GetAsync(Context));
        var branchScoped = await Success(member.GetAsync(BranchContext));
        Assert.Equal(B.BranchId, Assert.Single(branchScoped.EnumerateArray())
            .GetProperty("branches")[0].GetProperty("branchId").GetGuid());
        await Expect(Forbidden, member.GetAsync(BranchUrl(B.RestaurantId, sibling.BranchId) + "/routing-context"));
        await using (var scope = _fixture.CreateScope(B))
        {
            var assignment = await scope.Db.MembershipRoleAssignments.SingleAsync(a =>
                a.MembershipId == B.OtherMembershipId && a.RoleId == B.RoleId);
            assignment.ScopeType = MembershipRoleScopeType.Restaurant;
            assignment.BranchId = null;
            assignment.RestaurantId = B.RestaurantId;
            await scope.Db.SaveChangesAsync();
        }
        await Success(member.GetAsync(BranchUrl(B.RestaurantId, sibling.BranchId) + "/routing-context"));
        var restaurantScoped = await Success(member.GetAsync(BranchContext));
        Assert.Contains(restaurantScoped.EnumerateArray(), r =>
            r.GetProperty("branches").EnumerateArray().Any(b =>
                b.GetProperty("branchId").GetGuid() == sibling.BranchId));
        await Expect(Forbidden, member.GetAsync(
            $"/api/organizations/{_fixture.A.OrganizationId}/restaurants/{_fixture.A.RestaurantId}" +
            $"/branches/{_fixture.A.BranchId}/kitchen/routing-context"));
        await Expect(Forbidden, member.GetAsync(
            $"/api/organizations/{_fixture.A.OrganizationId}/kitchen/context"));

        await using (var scope = _fixture.CreateScope(B))
        {
            await scope.Db.Branches.Where(b => b.BranchId == B.BranchId)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Inactive));
        }
        await Expect(Conflict, _client.GetAsync(Context));
        await using (var scope = _fixture.CreateScope(B))
        {
            await scope.Db.Branches.Where(b => b.BranchId == B.BranchId)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Active));
            await scope.Db.Restaurants.Where(r => r.RestaurantId == B.RestaurantId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RestaurantStatus.Inactive));
        }
        await Expect(Conflict, _client.GetAsync(Context));

        await using (var scope = _fixture.CreateScope(B))
        {
            await scope.Db.OrganizationRolePermissions
                .Where(p => p.RoleId == B.RoleId && p.PermissionKey == "kitchen.routing.manage")
                .ExecuteDeleteAsync();
        }
        await Expect(Forbidden, _client.GetAsync(Context));
        await Expect(Forbidden, _client.GetAsync(BranchContext));
        await Expect(Forbidden, _client.PostAsJsonAsync(Stations, new
        {
            code = "HOT", name = "Hot line", displayOrder = 0
        }));
    }

    [Fact]
    public async Task StationWritesKeepOneActiveDefaultAndEnforceVersionAndUniqueCode()
    {
        var first = await Success(_client.PostAsJsonAsync(Stations, new
        {
            code = "hot",
            name = "Hot line",
            displayOrder = 0
        }));
        Assert.True(first.GetProperty("isDefault").GetBoolean());
        var firstId = first.GetProperty("stationId").GetGuid();
        var staleVersion = Version(first);

        var second = await Success(_client.PostAsJsonAsync(Stations, new
        {
            code = "cold",
            name = "Cold line",
            displayOrder = 1,
            isDefault = true
        }));
        var secondId = second.GetProperty("stationId").GetGuid();
        Assert.True(second.GetProperty("isDefault").GetBoolean());
        var context = await Success(_client.GetAsync(Context));
        Assert.Single(context.GetProperty("stations").EnumerateArray(),
            s => s.GetProperty("isActive").GetBoolean() && s.GetProperty("isDefault").GetBoolean());
        await Expect(Conflict, _client.PostAsJsonAsync(Stations, new
        {
            code = "HOT",
            name = "Duplicate",
            displayOrder = 2
        }));

        var firstInContext = context.GetProperty("stations").EnumerateArray()
            .Single(s => s.GetProperty("stationId").GetGuid() == firstId);
        var firstDefault = await Success(_client.PutAsJsonAsync($"{Stations}/{firstId}", UpdateStation(
            "hot", "Hot line", 0, true, true, Version(firstInContext))));
        Assert.True(firstDefault.GetProperty("isDefault").GetBoolean());
        await Expect(Conflict, _client.PutAsJsonAsync($"{Stations}/{firstId}", UpdateStation(
            "changed", "Hot line", 0, true, true, staleVersion)));

        context = await Success(_client.GetAsync(Context));
        var firstCurrent = context.GetProperty("stations").EnumerateArray()
            .Single(s => s.GetProperty("stationId").GetGuid() == firstId);
        await Success(_client.PutAsJsonAsync($"{Stations}/{firstId}", UpdateStation(
            "hot", "Hot line", 0, false, false, Version(firstCurrent))));
        context = await Success(_client.GetAsync(Context));
        var activeDefault = Assert.Single(context.GetProperty("stations").EnumerateArray(),
            s => s.GetProperty("isActive").GetBoolean() && s.GetProperty("isDefault").GetBoolean());
        Assert.Equal(secondId, activeDefault.GetProperty("stationId").GetGuid());

        var secondCurrent = context.GetProperty("stations").EnumerateArray()
            .Single(s => s.GetProperty("stationId").GetGuid() == secondId);
        await Expect(Conflict, _client.PutAsJsonAsync($"{Stations}/{secondId}", UpdateStation(
            "cold", "Cold line", 1, true, false, Version(secondCurrent))));
        await Expect(BadRequest, _client.PutAsJsonAsync($"{Stations}/{secondId}", UpdateStation(
            "cold", "Cold line", 1, false, true, Version(secondCurrent))));

        await Success(_client.PutAsJsonAsync($"{Stations}/{secondId}", UpdateStation(
            "cold", "Cold line", 1, false, false, Version(secondCurrent))));
        context = await Success(_client.GetAsync(Context));
        Assert.DoesNotContain(context.GetProperty("stations").EnumerateArray(),
            s => s.GetProperty("isActive").GetBoolean() && s.GetProperty("isDefault").GetBoolean());
        var secondInactive = context.GetProperty("stations").EnumerateArray()
            .Single(s => s.GetProperty("stationId").GetGuid() == secondId);
        var reactivated = await Success(_client.PutAsJsonAsync($"{Stations}/{secondId}", UpdateStation(
            "cold", "Cold line", 1, true, false, Version(secondInactive))));
        Assert.True(reactivated.GetProperty("isDefault").GetBoolean());

        await using var scope = _fixture.CreateScope(B);
        Assert.True(await scope.Db.OrganizationAuditEvents.AnyAsync(e =>
            e.OrganizationId == B.OrganizationId && e.ActionCode == "kitchen.station.created"));
        Assert.True(await scope.Db.OrganizationAuditEvents.AnyAsync(e =>
            e.OrganizationId == B.OrganizationId && e.ActionCode == "kitchen.station.deactivated"));
        Assert.Equal(_fixture.Administrator.Id, (await scope.Db.KitchenStations
            .SingleAsync(s => s.KitchenStationId == secondId)).UpdatedByUserId);
    }

    [Fact]
    public async Task RoutesValidateTargetsVersionsAndAuditChanges()
    {
        var station = await Success(_client.PostAsJsonAsync(Stations, new
        {
            code = "main",
            name = "Main",
            displayOrder = 0
        }));
        var stationId = station.GetProperty("stationId").GetGuid();
        var productRoute = await Success(_client.PostAsJsonAsync(Routes, new
        {
            stationId,
            productId = B.ProductId
        }));
        var productRouteId = productRoute.GetProperty("routeId").GetGuid();
        var categoryRoute = await Success(_client.PostAsJsonAsync(Routes, new
        {
            stationId,
            categoryId = B.CategoryId
        }));
        await Expect(Conflict, _client.PostAsJsonAsync(Routes, new
        {
            stationId,
            productId = B.ProductId
        }));
        await Expect(BadRequest, _client.PostAsJsonAsync(Routes, new
        {
            stationId,
            productId = B.ProductId,
            categoryId = B.CategoryId
        }));
        await Expect(BadRequest, _client.PostAsJsonAsync(Routes, new { stationId }));
        await Expect(NotFound, _client.PostAsJsonAsync(Routes, new
        {
            stationId,
            productId = _fixture.A.ProductId
        }));

        var siblingRestaurantId = Guid.NewGuid();
        var siblingCategoryId = Guid.NewGuid();
        var siblingRestaurant = new Restaurant
        {
            OrganizationId = B.OrganizationId,
            RestaurantId = siblingRestaurantId,
            Name = "Sibling restaurant"
        };
        var siblingCategory = new Category
        {
            CategoryId = siblingCategoryId,
            OrganizationId = B.OrganizationId,
            RestaurantId = siblingRestaurantId,
            Name = "Sibling category"
        };
        var siblingProduct = new Product
        {
            OrganizationId = B.OrganizationId,
            RestaurantId = siblingRestaurantId,
            CategoryId = siblingCategoryId,
            Name = "Sibling product"
        };
        await using (var scope = _fixture.CreateScope(B))
        {
            scope.Db.AddRange(siblingRestaurant, siblingCategory, siblingProduct);
            await scope.Db.SaveChangesAsync();
        }
        await Expect(NotFound, _client.PostAsJsonAsync(Routes, new
        {
            stationId,
            productId = siblingProduct.ProductId
        }));
        await Expect(NotFound, _client.PostAsJsonAsync(Routes, new
        {
            stationId,
            categoryId = siblingCategoryId
        }));

        var inactiveStation = await Success(_client.PostAsJsonAsync(Stations, new
        {
            code = "inactive",
            name = "Inactive station",
            displayOrder = 1
        }));
        await Success(_client.PutAsJsonAsync(
            $"{Stations}/{inactiveStation.GetProperty("stationId").GetGuid()}",
            UpdateStation("inactive", "Inactive station", 1, false, false, Version(inactiveStation))));
        await Expect(Conflict, _client.PostAsJsonAsync(Routes, new
        {
            stationId = inactiveStation.GetProperty("stationId").GetGuid(),
            productId = B.SpareProductId
        }));
        var stationContext = await Success(_client.GetAsync(Context));
        Assert.Contains(stationContext.GetProperty("stations").EnumerateArray(),
            s => s.GetProperty("stationId").GetGuid() == inactiveStation.GetProperty("stationId").GetGuid()
                && !s.GetProperty("isActive").GetBoolean());

        var foreignBranch = new Branch
        {
            OrganizationId = B.OrganizationId,
            RestaurantId = B.RestaurantId,
            CityId = _fixture.CityId,
            Name = "Other branch",
            Address = "Test address"
        };
        await using (var scope = _fixture.CreateScope(B))
        {
            scope.Db.Branches.Add(foreignBranch);
            await scope.Db.SaveChangesAsync();
        }
        var foreignStation = await Success(_client.PostAsJsonAsync(
            $"{BranchUrl(B.RestaurantId, foreignBranch.BranchId)}/stations", new
            {
                code = "other",
                name = "Other",
                displayOrder = 0
            }));
        await Expect(NotFound, _client.PostAsJsonAsync(Routes, new
        {
            stationId = foreignStation.GetProperty("stationId").GetGuid(),
            productId = B.ProductId
        }));

        var updated = await Success(_client.PutAsJsonAsync($"{Routes}/{productRouteId}", new
        {
            stationId,
            productId = B.SpareProductId,
            expectedVersion = Version(productRoute)
        }));
        Assert.Equal(B.SpareProductId, updated.GetProperty("productId").GetGuid());
        await Expect(Conflict, _client.PutAsJsonAsync($"{Routes}/{productRouteId}", new
        {
            stationId,
            productId = B.ProductId,
            expectedVersion = Version(productRoute)
        }));
        await Expect(NoContent, _client.DeleteAsync($"{Routes}/{productRouteId}"));

        var context = await Success(_client.GetAsync(Context));
        Assert.Equal(1, context.GetProperty("routes").GetArrayLength());
        Assert.Equal(categoryRoute.GetProperty("routeId").GetGuid(),
            context.GetProperty("routes")[0].GetProperty("routeId").GetGuid());
        await using var auditScope = _fixture.CreateScope(B);
        Assert.True(await auditScope.Db.OrganizationAuditEvents.AnyAsync(e =>
            e.ActionCode == "kitchen.route.created" && e.SubjectId == categoryRoute.GetProperty("routeId").GetGuid()));
        Assert.True(await auditScope.Db.OrganizationAuditEvents.AnyAsync(e =>
            e.ActionCode == "kitchen.route.updated" && e.SubjectId == productRouteId));
        Assert.True(await auditScope.Db.OrganizationAuditEvents.AnyAsync(e =>
            e.ActionCode == "kitchen.route.deleted" && e.SubjectId == productRouteId));
    }

    private static object UpdateStation(
        string code, string name, int order, bool active, bool isDefault, string expectedVersion) =>
        new { code, name, displayOrder = order, isActive = active, isDefault, expectedVersion };

    private static string Version(JsonElement value) => value.GetProperty("version").GetString()!;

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
}
