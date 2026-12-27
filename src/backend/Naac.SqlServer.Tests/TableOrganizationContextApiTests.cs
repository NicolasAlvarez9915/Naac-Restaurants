using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class TableOrganizationContextApiTests(TenantFixture fixture) : IAsyncLifetime
{
    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);
    private readonly Guid _organizationReadRoleId = Guid.NewGuid();
    private readonly Guid _restaurantReadRoleId = Guid.NewGuid();
    private readonly Guid _branchReadRoleId = Guid.NewGuid();
    private readonly Guid _restaurantManageRoleId = Guid.NewGuid();
    private readonly Guid _branchCleanRoleId = Guid.NewGuid();
    private readonly Guid _secondRestaurantId = Guid.NewGuid();
    private readonly Guid _secondBranchId = Guid.NewGuid();
    private readonly Guid _thirdBranchId = Guid.NewGuid();
    private readonly Guid _inactiveRestaurantId = Guid.NewGuid();
    private readonly Guid _inactiveBranchId = Guid.NewGuid();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var organizationRead = NewRole(_organizationReadRoleId, "tables.read");
            var restaurantRead = NewRole(_restaurantReadRoleId, "tables.read");
            var branchRead = NewRole(_branchReadRoleId, "tables.read");
            var restaurantManage = NewRole(_restaurantManageRoleId, "tables.manage");
            var branchClean = NewRole(_branchCleanRoleId, "tables.mark_clean");
            db.OrganizationRoles.AddRange(
                organizationRead, restaurantRead, branchRead, restaurantManage, branchClean);
            db.MembershipRoleAssignments.AddRange(
                Assignment(_organizationReadRoleId, MembershipRoleScopeType.Organization),
                Assignment(_restaurantReadRoleId, MembershipRoleScopeType.Restaurant,
                    restaurantId: fixture.A.RestaurantId),
                Assignment(_branchReadRoleId, MembershipRoleScopeType.Branch,
                    branchId: fixture.A.BranchId),
                Assignment(_restaurantManageRoleId, MembershipRoleScopeType.Restaurant,
                    restaurantId: fixture.A.RestaurantId),
                Assignment(_branchCleanRoleId, MembershipRoleScopeType.Branch,
                    branchId: fixture.A.BranchId));
            db.Restaurants.AddRange(
                new Restaurant
                {
                    RestaurantId = _secondRestaurantId,
                    OrganizationId = fixture.A.OrganizationId,
                    Name = "Second active restaurant"
                },
                new Restaurant
                {
                    RestaurantId = _inactiveRestaurantId,
                    OrganizationId = fixture.A.OrganizationId,
                    Name = "Inactive restaurant",
                    Status = RestaurantStatus.Inactive
                });
            db.Branches.AddRange(
                NewBranch(_secondBranchId, fixture.A.RestaurantId, "Second branch"),
                NewBranch(_thirdBranchId, _secondRestaurantId, "Third branch"),
                new Branch
                {
                    BranchId = _inactiveBranchId,
                    OrganizationId = fixture.A.OrganizationId,
                    RestaurantId = fixture.A.RestaurantId,
                    CityId = fixture.CityId,
                    Name = "Inactive branch",
                    Address = "Test address",
                    Status = BranchStatus.Inactive
                });
            await db.SaveChangesAsync();
        }

        _client = await _factory.LoginAsync(fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var roleIds = new[]
            {
                _organizationReadRoleId, _restaurantReadRoleId, _branchReadRoleId,
                _restaurantManageRoleId, _branchCleanRoleId
            };
            db.MembershipRoleAssignments.RemoveRange(await db.MembershipRoleAssignments
                .Where(assignment => roleIds.Contains(assignment.RoleId)).ToListAsync());
            db.OrganizationRolePermissions.RemoveRange(await db.OrganizationRolePermissions
                .Where(permission => roleIds.Contains(permission.RoleId)).ToListAsync());
            db.OrganizationRoles.RemoveRange(await db.OrganizationRoles
                .Where(role => roleIds.Contains(role.RoleId)).ToListAsync());
            db.Branches.RemoveRange(await db.Branches.Where(branch =>
                branch.OrganizationId == fixture.A.OrganizationId
                && (branch.BranchId == _secondBranchId || branch.BranchId == _thirdBranchId
                    || branch.BranchId == _inactiveBranchId)).ToListAsync());
            db.Restaurants.RemoveRange(await db.Restaurants.Where(restaurant =>
                restaurant.OrganizationId == fixture.A.OrganizationId
                && (restaurant.RestaurantId == _secondRestaurantId
                    || restaurant.RestaurantId == _inactiveRestaurantId)).ToListAsync());
            await db.SaveChangesAsync();
        }
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ContextAppliesOrganizationRestaurantAndBranchScopesAndOnlyListsActiveResources()
    {
        var context = await _client.GetFromJsonAsync<TableBranchResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.Equal(3, context!.Length);
        Assert.DoesNotContain(context, branch => branch.RestaurantId == _inactiveRestaurantId);
        Assert.DoesNotContain(context, branch => branch.BranchId == _inactiveBranchId);
        Assert.Contains(context, branch => branch.BranchId == _thirdBranchId);
        var baseBranch = Assert.Single(context, branch => branch.BranchId == fixture.A.BranchId);
        Assert.True(baseBranch.CanRead);
        Assert.True(baseBranch.CanManage);
        Assert.True(baseBranch.CanMarkClean);
        Assert.False(baseBranch.CanOpenSession);
        var restaurantScope = Assert.Single(context, branch => branch.BranchId == _secondBranchId);
        Assert.True(restaurantScope.CanManage);
        Assert.False(restaurantScope.CanMarkClean);
        var organizationScope = Assert.Single(context, branch => branch.BranchId == _thirdBranchId);
        Assert.False(organizationScope.CanManage);
        Assert.False(organizationScope.CanMarkClean);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var read = await scope.Db.OrganizationRolePermissions.SingleAsync(permission =>
                permission.RoleId == _organizationReadRoleId
                && permission.PermissionKey == "tables.read");
            scope.Db.OrganizationRolePermissions.Remove(read);
            await scope.Db.SaveChangesAsync();
        }
        var narrower = await _client.GetFromJsonAsync<TableBranchResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.Equal(2, narrower!.Length);
        Assert.DoesNotContain(narrower, branch => branch.RestaurantId == _secondRestaurantId);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var read = await scope.Db.OrganizationRolePermissions.SingleAsync(permission =>
                permission.RoleId == _restaurantReadRoleId
                && permission.PermissionKey == "tables.read");
            scope.Db.OrganizationRolePermissions.Remove(read);
            await scope.Db.SaveChangesAsync();
        }
        var branchOnly = await _client.GetFromJsonAsync<TableBranchResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.Equal(fixture.A.BranchId, Assert.Single(branchOnly!).BranchId);
    }

    [Fact]
    public async Task ContextIsEmptyWithoutReadAndForbiddenForAnotherTenant()
    {
        using var member = await _factory.LoginAsync(fixture.MemberOfB);
        var ownTenant = await member.GetFromJsonAsync<TableBranchResponse[]>(
            Context(fixture.B.OrganizationId));
        Assert.Empty(ownTenant!);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.GetAsync(Context(fixture.A.OrganizationId))).StatusCode);
    }

    private OrganizationRole NewRole(Guid roleId, string permission) 
    {
        var role = new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = fixture.A.OrganizationId,
            Code = $"tables-{roleId:N}",
            Name = "Table context test role",
            AllowedScopeMask = 14
        };
        role.Permissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = permission
        });
        return role;
    }

    private MembershipRoleAssignment Assignment(
        Guid roleId,
        MembershipRoleScopeType scopeType,
        Guid? restaurantId = null,
        Guid? branchId = null) =>
        new()
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = fixture.A.AdministratorMembershipId,
            OrganizationId = fixture.A.OrganizationId,
            RoleId = roleId,
            ScopeType = scopeType,
            RestaurantId = restaurantId,
            BranchId = branchId
        };

    private Branch NewBranch(Guid id, Guid restaurantId, string name) => new()
    {
        BranchId = id,
        OrganizationId = fixture.A.OrganizationId,
        RestaurantId = restaurantId,
        CityId = fixture.CityId,
        Name = name,
        Address = "Test address",
        Status = BranchStatus.Active
    };

    private static string Context(Guid organizationId) =>
        $"/api/organizations/{organizationId}/tables/context";

    private sealed record TableBranchResponse(
        Guid RestaurantId,
        string RestaurantName,
        Guid BranchId,
        string BranchName,
        bool CanRead,
        bool CanManage,
        bool CanOpenSession,
        bool CanMoveSession,
        bool CanRequestBill,
        bool CanSplitBill,
        bool CanCloseSession,
        bool CanMarkClean);
}
