using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrganizationManagementTests : IAsyncLifetime
{
    private readonly TenantFixture _fixture = new();
    private SqlServerApiFactory _factory = null!;
    private HttpClient _admin = null!;
    private readonly Guid _destination = Guid.NewGuid();
    private readonly Guid _inactive = Guid.NewGuid();
    private SeededTenant Tenant => _fixture.B;
    private string Root => $"/api/organizations/{Tenant.OrganizationId}";
    private string Restaurants => $"{Root}/restaurants";
    private string Branches => $"{Root}/branches";
    private BranchRequest Branch => new(" Norte ", " Calle 1 ", " ", _fixture.CityId, null, true);

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _factory = new SqlServerApiFactory(_fixture.ConnectionString);
        await using var scope = _fixture.CreateScope(Tenant);
        foreach (var key in new[] { "organization.settings.manage", "restaurants.manage", "branches.manage" })
        {
            scope.Db.OrganizationRolePermissions.Add(new() { RoleId = Tenant.RoleId, PermissionKey = key });
        }

        scope.Db.PlatformCities.AddRange(
            new() { CityId = _destination, Name = "Cali", DepartmentName = "Valle" },
            new() { CityId = _inactive, Name = "Calarcá", DepartmentName = "Quindío", Status = PlatformCityStatus.Inactive });
        await scope.Db.SaveChangesAsync();
        _admin = await _factory.LoginAsync(_fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _admin?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task SettingsRequireOrganizationGrantAndValidateIanaAndLengths()
    {
        var url = $"{Root}/settings";
        using var anonymous = _factory.CreateHttpsClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"{Branches}/city-options?q=Ca")).StatusCode);
        var data = new SettingsRequest(" Razón ", " ", " abc-2 ", " America/Bogota ");
        foreach (var invalid in new[]
        {
            data with { LegalName = " " }, data with { CommercialName = new string('a', 201) },
            data with { TaxIdentifier = new string('1', 33) }, data with { TimeZoneId = "Pacific Standard Time" },
            data with { TimeZoneId = "America/Invalid" }
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync(url, invalid)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync(url, data)).StatusCode);
        Assert.Equal(new SettingsRequest("Razón", null, "ABC-2", "America/Bogota"),
            await _admin.GetFromJsonAsync<SettingsRequest>(url));
        await using var scope = _fixture.CreateScope(Tenant);
        var org = await scope.Db.Organizations.SingleAsync(o => o.OrganizationId == Tenant.OrganizationId);
        Assert.Equal(OrganizationStatus.Active, org.Status);
        Assert.True(org.UpdatedAtUtc > org.CreatedAtUtc);
        var audit = await scope.Db.OrganizationAuditEvents.SingleAsync(a => a.ActionCode == "organization.settings.updated");
        Assert.Equal(_fixture.Administrator.Id, audit.ActorUserId);
        Assert.DoesNotContain("ABC-2", audit.DetailsJson);
    }

    [Fact]
    public async Task RejectsForeignResourcesAndBodyOverridesWithRlsEnabled()
    {
        var other = _fixture.A;
        var data = new RestaurantRequest("Falso", true);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.PutAsJsonAsync($"{Restaurants}/{other.RestaurantId}", data)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.PostAsJsonAsync($"{Restaurants}/{other.RestaurantId}/branches", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.PutAsJsonAsync($"{Branches}/{other.BranchId}", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _admin.PostAsJsonAsync(Restaurants, new { data.Name, data.IsActive, other.OrganizationId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _admin.PutAsJsonAsync($"{Branches}/{Tenant.BranchId}",
                new { Branch.Name, Branch.Address, Branch.IsActive, Branch.CityId, other.RestaurantId })).StatusCode);
        var list = await _admin.GetFromJsonAsync<JsonElement>(Restaurants);
        Assert.Equal(Tenant.RestaurantId, Assert.Single(list.EnumerateArray()).GetProperty("restaurantId").GetGuid());
        await using var scope = _fixture.CreateScope(other);
        Assert.Equal("Restaurant", (await scope.Db.Restaurants.SingleAsync()).Name);
        Assert.Equal(other.BranchId, (await scope.Db.Branches.SingleAsync()).BranchId);
        Assert.Single(scope.Db.OrganizationAuditEvents);
    }

    [Theory]
    [InlineData(MembershipRoleScopeType.Restaurant)]
    [InlineData(MembershipRoleScopeType.Branch)]
    public async Task ScopedMemberOnlySeesAndChangesCoveredResources(MembershipRoleScopeType kind)
    {
        var restaurant = kind == MembershipRoleScopeType.Restaurant;
        await using var scope = _fixture.CreateScope(Tenant);
        scope.Db.MembershipRoleAssignments.Add(new()
        {
            MembershipId = Tenant.OtherMembershipId, RoleId = Tenant.RoleId, OrganizationId = Tenant.OrganizationId,
            ScopeType = kind, RestaurantId = restaurant ? Tenant.RestaurantId : null, BranchId = restaurant ? null : Tenant.BranchId
        });
        await scope.Db.SaveChangesAsync();
        var otherId = await CreateRestaurantAsync();
        var otherBranch = await CreateBranchAsync(otherId);
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        if (!restaurant)
        {
            var sibling = await CreateBranchAsync(Tenant.RestaurantId);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await member.PutAsJsonAsync($"{Branches}/{sibling}", Branch)).StatusCode);
        }

        var data = new RestaurantRequest("Sur", true);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"{Root}/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync(Restaurants, data)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"{Restaurants}/{otherId}", data)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync($"{Restaurants}/{otherId}/branches", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"{Branches}/{otherBranch}", Branch)).StatusCode);
        var allowed = restaurant ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
        Assert.Equal(allowed, (await member.GetAsync(Restaurants)).StatusCode);
        if (restaurant)
        {
            var restaurants = await member.GetFromJsonAsync<JsonElement>(Restaurants);
            Assert.Equal(Tenant.RestaurantId,
                Assert.Single(restaurants.EnumerateArray()).GetProperty("restaurantId").GetGuid());
        }

        Assert.Equal(allowed, (await member.PutAsJsonAsync($"{Restaurants}/{Tenant.RestaurantId}", data)).StatusCode);
        var list = await member.GetFromJsonAsync<JsonElement>(Branches);
        Assert.Equal(restaurant ? 1 : 0, list.GetProperty("parents").GetArrayLength());
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(Tenant.BranchId, item.GetProperty("branchId").GetGuid());
        Assert.Equal(allowed, (await member.PostAsJsonAsync($"{Restaurants}/{Tenant.RestaurantId}/branches", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.PutAsJsonAsync($"{Branches}/{Tenant.BranchId}",
            Branch with { Name = "Centro" })).StatusCode);
    }

    [Fact]
    public async Task NamesStatusesAndActiveParentsAreEnforcedWithoutDeleting()
    {
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _admin.PostAsJsonAsync(Restaurants, new RestaurantRequest(" ", true))).StatusCode);
        var id = await CreateRestaurantAsync();
        var url = $"{Restaurants}/{id}";
        var inactive = new RestaurantRequest(" Nuevo ", false);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync(Restaurants, inactive)).StatusCode);
        var branch = await CreateBranchAsync(id);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync($"{url}/branches", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PutAsJsonAsync(url, inactive)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync($"{Branches}/{branch}", Branch with { IsActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync(url, inactive)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync($"{url}/branches", Branch)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PutAsJsonAsync($"{Branches}/{branch}", Branch)).StatusCode);
        var visible = await _admin.GetFromJsonAsync<JsonElement>(Branches);
        Assert.DoesNotContain(visible.GetProperty("parents").EnumerateArray(), r => r.GetProperty("restaurantId").GetGuid() == id);
        Assert.Contains(visible.GetProperty("items").EnumerateArray(), b =>
            b.GetProperty("branchId").GetGuid() == branch && !b.GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync(url, new RestaurantRequest("Renombrado", true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync($"{Branches}/{branch}", Branch)).StatusCode);
        await using var scope = _fixture.CreateScope(Tenant);
        Assert.Equal(1, await scope.Db.BranchCityHistory.CountAsync(h => h.BranchId == branch));
        Assert.Equal(3, await scope.Db.OrganizationAuditEvents.CountAsync(a => a.SubjectId == id));
    }

    [Fact]
    public async Task CityChangeRequiresActiveDestinationAndReasonAndKeepsContiguousHistory()
    {
        var options = await _admin.GetFromJsonAsync<JsonElement>($"{Branches}/city-options?q=Ca");
        Assert.Equal(_destination, Assert.Single(options.EnumerateArray()).GetProperty("cityId").GetGuid());
        var url = $"{Restaurants}/{Tenant.RestaurantId}/branches";
        foreach (var invalid in new[] { Branch with { CityId = _inactive }, Branch with { Name = new string('a', 121) },
            Branch with { Address = " " }, Branch with { TimeZoneId = "bad" } })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync(url, invalid)).StatusCode);
        }

        var id = await CreateBranchAsync(Tenant.RestaurantId);
        var edit = $"{Branches}/{id}";
        var move = Branch with { CityId = _destination, Reason = " Traslado ", Address = " Calle 2 " };
        foreach (var invalid in new[] { move with { Reason = " " }, move with { Reason = new string('a', 501) },
            move with { CityId = _inactive } })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync(edit, invalid)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync(edit, move)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync(edit, move with { Reason = null })).StatusCode);
        var result = await _admin.GetFromJsonAsync<JsonElement>(Branches);
        var item = result.GetProperty("items").EnumerateArray().Single(b => b.GetProperty("branchId").GetGuid() == id);
        Assert.Equal("Calle 2", item.GetProperty("address").GetString());
        Assert.Equal(_destination, item.GetProperty("cityId").GetGuid());
        Assert.EndsWith("Z", item.GetProperty("history")[0].GetProperty("validFromUtc").GetString());
        await using var scope = _fixture.CreateScope(Tenant);
        var rows = await scope.Db.BranchCityHistory.Where(h => h.BranchId == id).OrderBy(h => h.ValidFromUtc).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Asignación inicial", rows[0].Reason);
        Assert.Equal(_fixture.CityId, rows[0].CityId);
        Assert.Equal(rows[1].ValidFromUtc, rows[0].ValidToUtc);
        Assert.Null(rows[1].ValidToUtc);
        Assert.Equal(_destination, rows[1].CityId);
        Assert.Equal("Traslado", rows[1].Reason);
        Assert.Equal(_fixture.Administrator.Id, rows[1].ChangedByUserId);
        var audit = await scope.Db.OrganizationAuditEvents.SingleAsync(a => a.ActionCode == "branch.city.changed");
        Assert.Equal(id, audit.SubjectId);
        Assert.Equal(_fixture.Administrator.Id, audit.ActorUserId);
    }

    [Fact]
    public async Task MissingCurrentHistoryRejectsMoveWithoutInventingHistory()
    {
        await using var scope = _fixture.CreateScope(Tenant);
        var history = await scope.Db.BranchCityHistory.SingleAsync();
        history.ValidToUtc = DateTime.UtcNow;
        await scope.Db.SaveChangesAsync();
        var move = Branch with { CityId = _destination, Reason = "Mudanza" };
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PutAsJsonAsync($"{Branches}/{Tenant.BranchId}", move)).StatusCode);
        Assert.Equal(_fixture.CityId, (await scope.Db.Branches.SingleAsync()).CityId);
        Assert.Single(scope.Db.BranchCityHistory);
        Assert.Single(scope.Db.OrganizationAuditEvents);
    }

    [Fact]
    public async Task FailureAfterWritingAuditRollsBackBothSaves()
    {
        var failure = new FailAfterAudit();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<NaacDbContext>(options => options.AddInterceptors(failure))));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await SqlServerApiFactory.SignInAsync(client, _fixture.Administrator);
        var move = Branch with { CityId = _destination, Reason = "Mudanza" };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Branches}/{Tenant.BranchId}", move)).StatusCode);
        Assert.True(failure.Triggered);
        await using var scope = _fixture.CreateScope(Tenant);
        var branch = await scope.Db.Branches.SingleAsync();
        Assert.Equal(_fixture.CityId, branch.CityId);
        Assert.Equal("Branch", branch.Name);
        Assert.Null((await scope.Db.BranchCityHistory.SingleAsync()).ValidToUtc);
        Assert.Equal("test.seeded", (await scope.Db.OrganizationAuditEvents.SingleAsync()).ActionCode);
    }

    internal sealed class FailAfterAudit : SaveChangesInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<OrganizationAuditEvent>().Any())
            {
                Triggered = true;
                throw new DbUpdateConcurrencyException("Simulated failure after writing audit");
            }

            return ValueTask.FromResult(result);
        }
    }

    private async Task<Guid> CreateRestaurantAsync()
    {
        var response = await _admin.PostAsJsonAsync(Restaurants, new RestaurantRequest("Nuevo", true));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("restaurantId").GetGuid();
    }

    private async Task<Guid> CreateBranchAsync(Guid restaurantId)
    {
        var response = await _admin.PostAsJsonAsync($"{Restaurants}/{restaurantId}/branches", Branch);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("branchId").GetGuid();
    }
}
