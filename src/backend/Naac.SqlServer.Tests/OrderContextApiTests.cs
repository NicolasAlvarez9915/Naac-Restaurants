using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authentication;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class OrderContextApiTests(TenantFixture fixture) : IAsyncLifetime
{
    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);
    private HttpClient _client = null!;
    private Guid _readRoleId;
    private Guid _createRoleId;
    private Guid _submitRoleId;
    private Guid _deliverRoleId;
    private Guid _cancelRoleId;
    private Guid _customerReadRoleId;
    private Guid _secondBranchId;
    private Guid _submitBranchId;
    private Guid _deliverBranchId;
    private Guid _cancelBranchId;
    private Guid _inactiveRestaurantId;
    private Guid _inactiveBranchId;

    public async Task InitializeAsync()
    {
        _readRoleId = Guid.NewGuid();
        _createRoleId = Guid.NewGuid();
        _submitRoleId = Guid.NewGuid();
        _deliverRoleId = Guid.NewGuid();
        _cancelRoleId = Guid.NewGuid();
        _customerReadRoleId = Guid.NewGuid();
        _secondBranchId = Guid.NewGuid();
        _submitBranchId = Guid.NewGuid();
        _deliverBranchId = Guid.NewGuid();
        _cancelBranchId = Guid.NewGuid();
        _inactiveRestaurantId = Guid.NewGuid();
        _inactiveBranchId = Guid.NewGuid();

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var readRole = new OrganizationRole
            {
                RoleId = _readRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"orders-read-{Guid.NewGuid():N}",
                Name = "Orders read only",
                AllowedScopeMask = 14
            };
            readRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = readRole.RoleId,
                PermissionKey = "orders.read"
            });
            var createRole = new OrganizationRole
            {
                RoleId = _createRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"orders-create-{Guid.NewGuid():N}",
                Name = "Orders create only",
                AllowedScopeMask = 14
            };
            createRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = createRole.RoleId,
                PermissionKey = "orders.create"
            });
            var submitRole = new OrganizationRole
            {
                RoleId = _submitRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"orders-submit-{Guid.NewGuid():N}",
                Name = "Orders submit only",
                AllowedScopeMask = 14
            };
            submitRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = submitRole.RoleId,
                PermissionKey = "orders.submit"
            });
            var customerReadRole = new OrganizationRole
            {
                RoleId = _customerReadRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"customers-read-{Guid.NewGuid():N}",
                Name = "Customer read only",
                AllowedScopeMask = 14
            };
            customerReadRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = customerReadRole.RoleId,
                PermissionKey = "customers.read"
            });
            var deliverRole = new OrganizationRole
            {
                RoleId = _deliverRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"kitchen-deliver-{Guid.NewGuid():N}",
                Name = "Kitchen delivery only",
                AllowedScopeMask = 14
            };
            deliverRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = deliverRole.RoleId,
                PermissionKey = "kitchen.mark_delivered"
            });
            var cancelRole = new OrganizationRole
            {
                RoleId = _cancelRoleId,
                OrganizationId = fixture.A.OrganizationId,
                Code = $"orders-cancel-{Guid.NewGuid():N}",
                Name = "Orders cancel unserved lines only",
                AllowedScopeMask = 14
            };
            cancelRole.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = cancelRole.RoleId,
                PermissionKey = "orders.cancel_unserved_lines"
            });
            db.OrganizationRoles.AddRange(
                readRole, createRole, submitRole, customerReadRole, deliverRole, cancelRole);
            db.MembershipRoleAssignments.AddRange(
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = readRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = fixture.A.BranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = createRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = _secondBranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = submitRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = _submitBranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = deliverRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = _deliverBranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = cancelRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = fixture.A.BranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = cancelRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = _cancelBranchId
                },
                new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = fixture.A.AdministratorMembershipId,
                    OrganizationId = fixture.A.OrganizationId,
                    RoleId = customerReadRole.RoleId,
                    ScopeType = MembershipRoleScopeType.Branch,
                    BranchId = fixture.A.BranchId
                });
            db.Branches.Add(new Branch
            {
                BranchId = _secondBranchId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CityId = fixture.CityId,
                Name = "Branch two",
                Address = "Test address",
                Status = BranchStatus.Active
            });
            db.Branches.Add(new Branch
            {
                BranchId = _deliverBranchId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CityId = fixture.CityId,
                Name = "Delivery only branch",
                Address = "Test address",
                Status = BranchStatus.Active
            });
            db.Branches.Add(new Branch
            {
                BranchId = _cancelBranchId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CityId = fixture.CityId,
                Name = "Cancel only branch",
                Address = "Test address",
                Status = BranchStatus.Active
            });
            db.Branches.Add(new Branch
            {
                BranchId = _submitBranchId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CityId = fixture.CityId,
                Name = "Submit only branch",
                Address = "Test address",
                Status = BranchStatus.Active
            });
            db.Restaurants.Add(new Restaurant
            {
                RestaurantId = _inactiveRestaurantId,
                OrganizationId = fixture.A.OrganizationId,
                Name = "Inactive restaurant",
                Status = RestaurantStatus.Inactive
            });
            db.Branches.Add(new Branch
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
            var assignments = await db.MembershipRoleAssignments.Where(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId
                && (assignment.RoleId == _readRoleId || assignment.RoleId == _createRoleId
                    || assignment.RoleId == _submitRoleId || assignment.RoleId == _deliverRoleId
                    || assignment.RoleId == _cancelRoleId
                    || assignment.RoleId == _customerReadRoleId)).ToListAsync();
            db.MembershipRoleAssignments.RemoveRange(assignments);
            db.OrganizationRolePermissions.RemoveRange(db.OrganizationRolePermissions.Where(permission =>
                permission.RoleId == _readRoleId || permission.RoleId == _createRoleId
                || permission.RoleId == _submitRoleId || permission.RoleId == _deliverRoleId
                || permission.RoleId == _cancelRoleId || permission.RoleId == _customerReadRoleId));
            db.OrganizationRoles.RemoveRange(db.OrganizationRoles.Where(role =>
                role.OrganizationId == fixture.A.OrganizationId
                && (role.RoleId == _readRoleId || role.RoleId == _createRoleId
                    || role.RoleId == _submitRoleId || role.RoleId == _deliverRoleId
                    || role.RoleId == _cancelRoleId || role.RoleId == _customerReadRoleId)));
            db.Branches.RemoveRange(db.Branches.Where(branch =>
                branch.OrganizationId == fixture.A.OrganizationId
                && (branch.BranchId == _secondBranchId || branch.BranchId == _submitBranchId
                || branch.BranchId == _deliverBranchId || branch.BranchId == _cancelBranchId
                || branch.BranchId == _inactiveBranchId)));
            db.Restaurants.RemoveRange(db.Restaurants.Where(restaurant =>
                restaurant.OrganizationId == fixture.A.OrganizationId
                && restaurant.RestaurantId == _inactiveRestaurantId));
            await db.SaveChangesAsync();
        }
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ContextReturnsOnlyActiveBranchesAndSeparatesReadCreateScopes()
    {
        var context = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        var restaurant = Assert.Single(context!);
        Assert.Equal(fixture.A.RestaurantId, restaurant.RestaurantId);
        Assert.DoesNotContain(context!, item => item.RestaurantId == _inactiveRestaurantId);
        Assert.DoesNotContain(restaurant.Branches, branch => branch.BranchId == _inactiveBranchId);

        var readBranch = Assert.Single(restaurant.Branches, branch => branch.BranchId == fixture.A.BranchId);
        Assert.True(readBranch.CanRead);
        Assert.False(readBranch.CanCreate);
        Assert.True(readBranch.CanCancelUnservedLines);
        Assert.True(readBranch.CanReadCustomers);
        var createBranch = Assert.Single(restaurant.Branches, branch => branch.BranchId == _secondBranchId);
        Assert.False(createBranch.CanRead);
        Assert.True(createBranch.CanCreate);
        Assert.False(createBranch.CanSubmit);
        Assert.False(createBranch.CanCancelUnservedLines);
        Assert.False(createBranch.CanReadCustomers);
        var submitBranch = Assert.Single(restaurant.Branches, branch => branch.BranchId == _submitBranchId);
        Assert.False(submitBranch.CanRead);
        Assert.False(submitBranch.CanCreate);
        Assert.True(submitBranch.CanSubmit);
        Assert.False(submitBranch.CanCancelUnservedLines);
        Assert.False(submitBranch.CanReadCustomers);
        var deliveryBranch = Assert.Single(restaurant.Branches, branch => branch.BranchId == _deliverBranchId);
        Assert.False(deliveryBranch.CanRead);
        Assert.False(deliveryBranch.CanCreate);
        Assert.False(deliveryBranch.CanSubmit);
        Assert.True(deliveryBranch.CanMarkDelivered);
        Assert.False(deliveryBranch.CanCancelUnservedLines);
        Assert.False(deliveryBranch.CanReadCustomers);
        var cancelBranch = Assert.Single(restaurant.Branches, branch => branch.BranchId == _cancelBranchId);
        Assert.False(cancelBranch.CanRead);
        Assert.False(cancelBranch.CanCreate);
        Assert.False(cancelBranch.CanSubmit);
        Assert.True(cancelBranch.CanCancelUnservedLines);
        Assert.False(cancelBranch.CanMarkDelivered);
        Assert.False(cancelBranch.CanReadCustomers);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var customerReadAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId
                && assignment.RoleId == _customerReadRoleId);
            customerReadAssignment.ScopeType = MembershipRoleScopeType.Restaurant;
            customerReadAssignment.RestaurantId = fixture.A.RestaurantId;
            customerReadAssignment.BranchId = null;
            await scope.Db.SaveChangesAsync();
        }
        var restaurantCustomerScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.All(Assert.Single(restaurantCustomerScope!).Branches,
            branch => Assert.True(branch.CanReadCustomers));

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var cancelAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId
                && assignment.RoleId == _cancelRoleId && assignment.BranchId == fixture.A.BranchId);
            cancelAssignment.ScopeType = MembershipRoleScopeType.Restaurant;
            cancelAssignment.RestaurantId = fixture.A.RestaurantId;
            cancelAssignment.BranchId = null;
            await scope.Db.SaveChangesAsync();
        }
        var restaurantCancelScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.All(Assert.Single(restaurantCancelScope!).Branches,
            branch => Assert.True(branch.CanCancelUnservedLines));
        Assert.Contains(Assert.Single(restaurantCancelScope!).Branches,
            branch => branch.CanRead && branch.CanCancelUnservedLines);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var createAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId && assignment.RoleId == _createRoleId);
            createAssignment.ScopeType = MembershipRoleScopeType.Restaurant;
            createAssignment.RestaurantId = fixture.A.RestaurantId;
            createAssignment.BranchId = null;
            await scope.Db.SaveChangesAsync();
        }
        var restaurantScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        var restaurantBranches = Assert.Single(restaurantScope!).Branches;
        Assert.All(restaurantBranches, branch => Assert.True(branch.CanCreate));
        Assert.Contains(restaurantBranches, branch => branch.CanRead && branch.BranchId == fixture.A.BranchId);
        Assert.Contains(restaurantBranches, branch => !branch.CanRead && branch.BranchId == _secondBranchId);
        Assert.Contains(restaurantBranches, branch => branch.CanSubmit && branch.BranchId == _submitBranchId);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var createAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId && assignment.RoleId == _createRoleId);
            createAssignment.ScopeType = MembershipRoleScopeType.Organization;
            createAssignment.RestaurantId = null;
            createAssignment.BranchId = null;
            await scope.Db.SaveChangesAsync();
        }
        var organizationScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        var organizationBranches = Assert.Single(organizationScope!).Branches;
        Assert.All(organizationBranches, branch => Assert.True(branch.CanCreate));
        Assert.All(organizationBranches, branch => Assert.True(branch.CanCancelUnservedLines));
        Assert.DoesNotContain(organizationScope!, item => item.RestaurantId == _inactiveRestaurantId);
        Assert.Contains(organizationBranches, branch => branch.CanSubmit && branch.BranchId == _submitBranchId);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var deliveryAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId && assignment.RoleId == _deliverRoleId);
            deliveryAssignment.ScopeType = MembershipRoleScopeType.Organization;
            deliveryAssignment.BranchId = null;
            await scope.Db.SaveChangesAsync();
        }
        var deliveryOrganizationScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.All(Assert.Single(deliveryOrganizationScope!).Branches,
            branch => Assert.True(branch.CanMarkDelivered));

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var cancelAssignment = await scope.Db.MembershipRoleAssignments.SingleAsync(assignment =>
                assignment.OrganizationId == fixture.A.OrganizationId
                && assignment.RoleId == _cancelRoleId && assignment.ScopeType == MembershipRoleScopeType.Restaurant);
            cancelAssignment.ScopeType = MembershipRoleScopeType.Organization;
            cancelAssignment.RestaurantId = null;
            await scope.Db.SaveChangesAsync();
        }
        var cancelOrganizationScope = await _client.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.A.OrganizationId));
        Assert.All(Assert.Single(cancelOrganizationScope!).Branches,
            branch => Assert.True(branch.CanCancelUnservedLines));

        using var member = await _factory.LoginAsync(fixture.MemberOfB);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.GetAsync(Context(fixture.A.OrganizationId))).StatusCode);
        var noGrantContext = await member.GetFromJsonAsync<OrderRestaurantResponse[]>(
            Context(fixture.B.OrganizationId));
        Assert.Empty(noGrantContext!);
    }

    private static string Context(Guid organizationId) =>
        $"/api/organizations/{organizationId}/orders/context";

    private sealed record OrderRestaurantResponse(
        Guid RestaurantId,
        string Name,
        OrderBranchResponse[] Branches);

    private sealed record OrderBranchResponse(
        Guid BranchId,
        string Name,
        bool CanRead,
        bool CanCreate,
        bool CanSubmit,
        bool CanCancelUnservedLines,
        bool CanMarkDelivered,
        bool CanReadCustomers);
}
