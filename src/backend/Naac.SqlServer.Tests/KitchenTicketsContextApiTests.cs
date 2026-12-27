using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class KitchenTicketsContextApiTests : IAsyncLifetime
{
    private readonly TenantFixture _fixture = new();
    private SqlServerApiFactory _factory = null!;
    private HttpClient _client = null!;
    private Guid _readRoleId;
    private Guid _startRoleId;
    private Guid _readyRoleId;
    private Guid _siblingBranchId;
    private Guid _inactiveBranchId;

    public async Task InitializeAsync()
    {
        _readRoleId = Guid.NewGuid();
        _startRoleId = Guid.NewGuid();
        _readyRoleId = Guid.NewGuid();
        _siblingBranchId = Guid.NewGuid();
        _inactiveBranchId = Guid.NewGuid();
        await _fixture.InitializeAsync();
        _factory = new SqlServerApiFactory(_fixture.ConnectionString);

        await using (var scope = _fixture.CreateScope(_fixture.B))
        {
            var readRole = CreateRole(_readRoleId, "kitchen-ticket-read", "kitchen.tickets.read");
            var startRole = CreateRole(_startRoleId, "kitchen-ticket-start", "kitchen.start");
            var readyRole = CreateRole(_readyRoleId, "kitchen-ticket-ready", "kitchen.mark_ready");
            scope.Db.OrganizationRoles.AddRange(readRole, startRole, readyRole);
            scope.Db.MembershipRoleAssignments.Add(new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = _fixture.B.AdministratorMembershipId,
                OrganizationId = _fixture.B.OrganizationId,
                RoleId = readRole.RoleId,
                ScopeType = MembershipRoleScopeType.Branch,
                BranchId = _fixture.B.BranchId
            });
            scope.Db.Branches.AddRange(
                new Branch
                {
                    BranchId = _siblingBranchId,
                    OrganizationId = _fixture.B.OrganizationId,
                    RestaurantId = _fixture.B.RestaurantId,
                    CityId = _fixture.CityId,
                    Name = "Kitchen sibling",
                    Address = "Test address",
                    Status = BranchStatus.Active
                },
                new Branch
                {
                    BranchId = _inactiveBranchId,
                    OrganizationId = _fixture.B.OrganizationId,
                    RestaurantId = _fixture.B.RestaurantId,
                    CityId = _fixture.CityId,
                    Name = "Inactive kitchen branch",
                    Address = "Test address",
                    Status = BranchStatus.Inactive
                });
            await scope.Db.SaveChangesAsync();
        }

        _client = await _factory.LoginAsync(_fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        await using (var scope = _fixture.CreateScope(_fixture.B))
        {
            var roleIds = new[] { _readRoleId, _startRoleId, _readyRoleId };
            scope.Db.MembershipRoleAssignments.RemoveRange(
                scope.Db.MembershipRoleAssignments.Where(assignment =>
                    assignment.OrganizationId == _fixture.B.OrganizationId
                    && roleIds.Contains(assignment.RoleId)));
            scope.Db.OrganizationRolePermissions.RemoveRange(
                scope.Db.OrganizationRolePermissions.Where(permission => roleIds.Contains(permission.RoleId)));
            scope.Db.OrganizationRoles.RemoveRange(
                scope.Db.OrganizationRoles.Where(role => roleIds.Contains(role.RoleId)));
            scope.Db.Branches.RemoveRange(scope.Db.Branches.Where(branch =>
                branch.OrganizationId == _fixture.B.OrganizationId
                && (branch.BranchId == _siblingBranchId || branch.BranchId == _inactiveBranchId)));
            await scope.Db.SaveChangesAsync();
        }
        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task ContextReturnsOnlyReadAuthorizedActiveBranchesAndIndependentActionFlags()
    {
        var initial = await _client.GetFromJsonAsync<JsonElement>(Context(_fixture.B.OrganizationId));
        var restaurant = Assert.Single(initial.EnumerateArray());
        Assert.Equal(_fixture.B.RestaurantId, restaurant.GetProperty("restaurantId").GetGuid());
        Assert.Equal(3, restaurant.EnumerateObject().Count());
        var branch = Assert.Single(restaurant.GetProperty("branches").EnumerateArray());
        Assert.Equal(_fixture.B.BranchId, branch.GetProperty("branchId").GetGuid());
        Assert.False(branch.GetProperty("canStart").GetBoolean());
        Assert.False(branch.GetProperty("canMarkReady").GetBoolean());
        Assert.Equal(4, branch.EnumerateObject().Count());

        await using (var scope = _fixture.CreateScope(_fixture.B))
        {
            scope.Db.MembershipRoleAssignments.AddRange(
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = _fixture.B.AdministratorMembershipId,
                    OrganizationId = _fixture.B.OrganizationId,
                    RoleId = _startRoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = _fixture.B.BranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = _fixture.B.AdministratorMembershipId,
                    OrganizationId = _fixture.B.OrganizationId,
                    RoleId = _readyRoleId,
                    ScopeType = MembershipRoleScopeType.Restaurant,
                    RestaurantId = _fixture.B.RestaurantId
                });
            await scope.Db.SaveChangesAsync();
        }
        var branchScoped = await _client.GetFromJsonAsync<JsonElement>(Context(_fixture.B.OrganizationId));
        var branchFlags = Assert.Single(Assert.Single(branchScoped!.EnumerateArray())
            .GetProperty("branches").EnumerateArray());
        Assert.True(branchFlags.GetProperty("canStart").GetBoolean());
        Assert.True(branchFlags.GetProperty("canMarkReady").GetBoolean());

        await using (var scope = _fixture.CreateScope(_fixture.B))
        {
            var readAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == _fixture.B.OrganizationId && assignment.RoleId == _readRoleId);
            readAssignment.ScopeType = MembershipRoleScopeType.Restaurant;
            readAssignment.BranchId = null;
            readAssignment.RestaurantId = _fixture.B.RestaurantId;
            await scope.Db.SaveChangesAsync();
        }
        var restaurantScoped = await _client.GetFromJsonAsync<JsonElement>(Context(_fixture.B.OrganizationId));
        var visibleBranches = Assert.Single(restaurantScoped!.EnumerateArray())
            .GetProperty("branches").EnumerateArray().ToArray();
        Assert.Equal(2, visibleBranches.Length);
        Assert.DoesNotContain(visibleBranches, item => item.GetProperty("branchId").GetGuid() == _inactiveBranchId);
        var sibling = Assert.Single(visibleBranches, item =>
            item.GetProperty("branchId").GetGuid() == _siblingBranchId);
        Assert.False(sibling.GetProperty("canStart").GetBoolean());
        Assert.True(sibling.GetProperty("canMarkReady").GetBoolean());

        using var crossTenant = await _client.GetAsync(Context(_fixture.A.OrganizationId));
        Assert.Equal(HttpStatusCode.Forbidden, crossTenant.StatusCode);

        await using (var scope = _fixture.CreateScope(_fixture.B))
        {
            await scope.Db.MembershipRoleAssignments
                .Where(assignment => assignment.OrganizationId == _fixture.B.OrganizationId
                    && new[] { _readRoleId, _startRoleId, _readyRoleId }.Contains(assignment.RoleId))
                .ExecuteDeleteAsync();
        }
        using var noReadPermission = await _client.GetAsync(Context(_fixture.B.OrganizationId));
        Assert.Equal(HttpStatusCode.Forbidden, noReadPermission.StatusCode);
    }

    private OrganizationRole CreateRole(Guid roleId, string code, string permissionKey)
    {
        var role = new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = _fixture.B.OrganizationId,
            Code = $"{code}-{Guid.NewGuid():N}",
            Name = code,
            AllowedScopeMask = 14
        };
        role.Permissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = permissionKey
        });
        return role;
    }

    private static string Context(Guid organizationId) =>
        $"/api/organizations/{organizationId}/kitchen/tickets-context";
}
