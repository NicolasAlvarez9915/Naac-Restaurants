using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authentication;
using Naac.Api.Authorization;
using Naac.Api.Rbac;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class OrganizationRoleAdminEndpointsTests : IAsyncLifetime
{
    private readonly NaacApiFactory _factory = new();
    private HttpClient _client = null!;
    private AuthorizationScenario _scenario = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        _scenario = await SeedScenarioAsync();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task RoleAdministrationRequiresAuthenticationAndOrganizationScopeForDefinitions()
    {
        var anonymousResponse = await _client.GetAsync(
            $"/api/organizations/{_scenario.OrganizationId}/roles");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using var memberClient = await LoginAsync(_scenario.MemberEmail);
        var withoutManagePermission = await memberClient.GetAsync(
            $"/api/organizations/{_scenario.OrganizationId}/role-templates");
        Assert.Equal(HttpStatusCode.Forbidden, withoutManagePermission.StatusCode);

        using var restaurantClient = await LoginAsync(_scenario.RestaurantManagerEmail);
        var restaurantDefinitions = await restaurantClient.GetAsync(
            $"/api/organizations/{_scenario.OrganizationId}/roles");
        Assert.Equal(HttpStatusCode.Forbidden, restaurantDefinitions.StatusCode);

        using var organizationClient = await LoginAsync(_scenario.OrganizationManagerEmail);
        var templatesResponse = await organizationClient.GetAsync(
            $"/api/organizations/{_scenario.OrganizationId}/role-templates");
        var templates = await templatesResponse.Content.ReadFromJsonAsync<List<RoleTemplateResponse>>();
        Assert.Equal(HttpStatusCode.OK, templatesResponse.StatusCode);
        Assert.NotEmpty(templates!);
        Assert.DoesNotContain(templates!, template => (template.AllowedScopeMask & 1) != 0);

        var foreignOrganization = await organizationClient.GetAsync(
            $"/api/organizations/{_scenario.ForeignOrganizationId}/roles");
        Assert.Equal(HttpStatusCode.Forbidden, foreignOrganization.StatusCode);
    }

    [Fact]
    public async Task AssignmentListingFiltersRowsByRestaurantAndBranchDelegation()
    {
        using var organizationClient = await LoginAsync(_scenario.OrganizationManagerEmail);
        using var restaurantClient = await LoginAsync(_scenario.RestaurantManagerEmail);
        using var branchClient = await LoginAsync(_scenario.BranchManagerEmail);
        var route =
            $"/api/organizations/{_scenario.OrganizationId}/memberships/{_scenario.TargetMembershipId}/role-assignments";

        var organizationRows = await organizationClient.GetFromJsonAsync<List<MembershipRoleAssignmentResponse>>(route);
        var restaurantRows = await restaurantClient.GetFromJsonAsync<List<MembershipRoleAssignmentResponse>>(route);
        var branchRows = await branchClient.GetFromJsonAsync<List<MembershipRoleAssignmentResponse>>(route);

        Assert.Equal(3, organizationRows!.Count);
        Assert.Equal(
            new[] { "Branch", "Restaurant" },
            restaurantRows!.Select(row => row.ScopeType).OrderBy(scope => scope));
        Assert.Equal(new[] { "Branch" }, branchRows!.Select(row => row.ScopeType));
        Assert.Contains(restaurantRows!, row => row.RestaurantId == _scenario.RestaurantAId);
        Assert.Contains(restaurantRows!, row => row.BranchId == _scenario.BranchAId);
        Assert.DoesNotContain(restaurantRows!, row => row.BranchId == _scenario.BranchBId);
        Assert.Contains(branchRows!, row => row.BranchId == _scenario.BranchAId);
        Assert.DoesNotContain(branchRows!, row => row.BranchId == _scenario.BranchBId);
    }

    [Fact]
    public async Task AssignmentListingHidesMembershipsOutsideTheTenant()
    {
        using var organizationClient = await LoginAsync(_scenario.OrganizationManagerEmail);
        var response = await organizationClient.GetAsync(
            $"/api/organizations/{_scenario.OrganizationId}/memberships/{_scenario.ForeignMembershipId}/role-assignments");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ScopedManagerCannotGrantOutsideTheManagedResource()
    {
        using var branchClient = await LoginAsync(_scenario.BranchManagerEmail);
        var antiforgery = await branchClient.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/organizations/{_scenario.OrganizationId}/memberships/{_scenario.TargetMembershipId}/role-assignments")
        {
            Content = JsonContent.Create(new GrantMembershipRoleRequest(
                _scenario.BranchAssignmentRoleId,
                nameof(MembershipRoleScopeType.Branch),
                null,
                _scenario.BranchBId))
        };
        request.Headers.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);

        var response = await branchClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(6, await dbContext.MembershipRoleAssignments.CountAsync());
    }

    [Fact]
    public async Task OrganizationManagerWithOnlyRolesManageCanGrantOperationalRoleInBranch()
    {
        using var client = await LoginAsync(_scenario.OrganizationManagerEmail);
        var actorGrants = await client.GetFromJsonAsync<List<EffectivePermissionGrant>>(
            $"/api/auth/organizations/{_scenario.OrganizationId}/effective-permissions");
        Assert.Equal("roles.manage", Assert.Single(actorGrants!).PermissionKey);

        var response = await PostGrantAsync(
            client,
            _scenario.BranchAssignmentRoleId,
            MembershipRoleScopeType.Branch,
            branchId: _scenario.BranchBId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var assignment = await dbContext.MembershipRoleAssignments
            .SingleAsync(item => item.MembershipId == _scenario.UnassignedMembershipId);
        Assert.Equal(_scenario.BranchAssignmentRoleId, assignment.RoleId);
        Assert.Equal(_scenario.BranchBId, assignment.BranchId);
        var auditEvent = await dbContext.OrganizationAuditEvents.SingleAsync();
        Assert.Equal("rbac.assignment.granted", auditEvent.ActionCode);
        Assert.Equal(assignment.AssignmentId, auditEvent.SubjectId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScopedManagersCanGrantOnlyInsideTheirManagedResources(bool restaurantManager)
    {
        using var client = await LoginAsync(restaurantManager
            ? _scenario.RestaurantManagerEmail
            : _scenario.BranchManagerEmail);

        var organization = await PostGrantAsync(
            client, _scenario.BranchAssignmentRoleId, MembershipRoleScopeType.Organization);
        var otherRestaurant = await PostGrantAsync(
            client,
            _scenario.RestaurantAssignmentRoleId,
            MembershipRoleScopeType.Restaurant,
            restaurantId: _scenario.RestaurantBId);
        var otherBranch = await PostGrantAsync(
            client,
            _scenario.BranchAssignmentRoleId,
            MembershipRoleScopeType.Branch,
            branchId: _scenario.BranchBId);
        var parentRestaurant = await PostGrantAsync(
            client,
            _scenario.RestaurantAssignmentRoleId,
            MembershipRoleScopeType.Restaurant,
            restaurantId: _scenario.RestaurantAId);
        var ownBranch = await PostGrantAsync(
            client,
            _scenario.BranchAssignmentRoleId,
            MembershipRoleScopeType.Branch,
            branchId: _scenario.BranchAId);

        Assert.Equal(HttpStatusCode.Forbidden, organization.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherRestaurant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherBranch.StatusCode);
        Assert.Equal(
            restaurantManager ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            parentRestaurant.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownBranch.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(
            restaurantManager ? 2 : 1,
            await dbContext.MembershipRoleAssignments
                .CountAsync(item => item.MembershipId == _scenario.UnassignedMembershipId));
    }

    [Fact]
    public async Task RemovingTheLastOrganizationAdministratorReturnsConflict()
    {
        using var client = await LoginAsync(_scenario.OrganizationManagerEmail);
        MembershipRoleAssignment assignment;
        using (var scope = _factory.Services.CreateScope())
        {
            assignment = await scope.ServiceProvider.GetRequiredService<NaacDbContext>()
                .MembershipRoleAssignments
                .AsNoTracking()
                .SingleAsync(item => item.Role.Code == "org-manager");
        }

        var antiforgery = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);
        var organizationRoute = $"/api/organizations/{_scenario.OrganizationId}";
        var revocation = await client.DeleteAsync(
            $"{organizationRoute}/memberships/{assignment.MembershipId}/role-assignments/{assignment.AssignmentId}");
        var update = await client.PutAsJsonAsync(
            $"{organizationRoute}/roles/{assignment.RoleId}",
            new UpdateOrganizationRoleRequest("org-manager", "Changed", null, 2, ["orders.create"]));

        Assert.Equal(HttpStatusCode.Conflict, revocation.StatusCode);
        Assert.Contains("administrador", await revocation.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        var roles = await client.GetFromJsonAsync<List<OrganizationRoleResponse>>($"{organizationRoute}/roles");
        Assert.Equal("org-manager", roles!.Single(role => role.RoleId == assignment.RoleId).Name);
    }

    [Fact]
    public async Task RoleAdminContextRequiresOrganizationScopedRolesManage()
    {
        var route = $"/api/organizations/{_scenario.OrganizationId}/role-admin-context";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(route)).StatusCode);

        foreach (var email in new[]
        {
            _scenario.MemberEmail,
            _scenario.RestaurantManagerEmail,
            _scenario.BranchManagerEmail
        })
        {
            using var client = await LoginAsync(email);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route)).StatusCode);
        }

        using var organizationClient = await LoginAsync(_scenario.OrganizationManagerEmail);
        var foreignContext = await organizationClient.GetAsync(
            $"/api/organizations/{_scenario.ForeignOrganizationId}/role-admin-context");
        Assert.Equal(HttpStatusCode.Forbidden, foreignContext.StatusCode);
    }

    [Fact]
    public async Task RoleAdminContextReturnsOnlyActiveResourcesOfTheOrganization()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
            var suspendedUser = await CreateUserAsync(
                userManager, "suspended-user@example.test", _scenario.Password);
            suspendedUser.Status = NaacUserStatus.Suspended;
            var formerMember = await CreateUserAsync(
                userManager, "former-member@example.test", _scenario.Password);
            var suspendedMembership = NewMembership(formerMember.Id, _scenario.OrganizationId);
            suspendedMembership.Status = OrganizationMembershipStatus.Suspended;
            var inactiveRestaurant = NewRestaurant(_scenario.OrganizationId, "Inactive restaurant");
            inactiveRestaurant.Status = RestaurantStatus.Inactive;
            var inactiveBranch = NewBranch(_scenario.OrganizationId, _scenario.RestaurantAId);
            inactiveBranch.Status = BranchStatus.Inactive;
            var foreignRestaurant = NewRestaurant(_scenario.ForeignOrganizationId, "Foreign restaurant");
            var futurePermission = NewPermission("delivery.orders.read");
            futurePermission.IsP1 = true;
            dbContext.AddRange(
                NewMembership(suspendedUser.Id, _scenario.OrganizationId),
                suspendedMembership,
                inactiveRestaurant,
                NewBranch(_scenario.OrganizationId, inactiveRestaurant.RestaurantId),
                inactiveBranch,
                foreignRestaurant,
                NewBranch(_scenario.ForeignOrganizationId, foreignRestaurant.RestaurantId),
                futurePermission,
                new Permission
                {
                    PermissionKey = "cities.manage",
                    ModuleCode = "platform",
                    Description = "Platform permission"
                });
            await dbContext.SaveChangesAsync();
        }

        using var client = await LoginAsync(_scenario.OrganizationManagerEmail);
        var context = await client.GetFromJsonAsync<RoleAdminContextResponse>(
            $"/api/organizations/{_scenario.OrganizationId}/role-admin-context");

        Assert.Equal(
            new[]
            {
                "branch-admin@example.test",
                "member@example.test",
                "org-admin@example.test",
                "restaurant-admin@example.test",
                "unassigned@example.test"
            },
            context!.Memberships.Select(membership => membership.Email));
        Assert.Contains(
            context.Memberships,
            membership => membership.MembershipId == _scenario.TargetMembershipId);
        Assert.Equal(
            new[] { _scenario.RestaurantAId, _scenario.RestaurantBId },
            context.Restaurants.Select(restaurant => restaurant.RestaurantId));
        Assert.Equal(
            new[]
            {
                (_scenario.BranchAId, _scenario.RestaurantAId),
                (_scenario.BranchBId, _scenario.RestaurantBId)
            }.Order(),
            context.Branches.Select(branch => (branch.BranchId, branch.RestaurantId)).Order());
        Assert.Equal(
            new[] { ("delivery.orders.read", true), ("orders.create", false), ("roles.manage", false) },
            context.Permissions.Select(permission => (permission.PermissionKey, permission.IsP1)));
    }

    private async Task<HttpResponseMessage> PostGrantAsync(
        HttpClient client,
        Guid roleId,
        MembershipRoleScopeType scopeType,
        Guid? restaurantId = null,
        Guid? branchId = null)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/organizations/{_scenario.OrganizationId}/memberships/{_scenario.UnassignedMembershipId}/role-assignments")
        {
            Content = JsonContent.Create(new GrantMembershipRoleRequest(
                roleId,
                scopeType.ToString(),
                restaurantId,
                branchId))
        };
        request.Headers.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);
        return await client.SendAsync(request);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, _scenario.Password))
        };
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private async Task<AuthorizationScenario> SeedScenarioAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
        var password = $"NaacTest-{Guid.NewGuid():N}aA1!";
        var organizationManager = await CreateUserAsync(userManager, "org-admin@example.test", password);
        var restaurantManager = await CreateUserAsync(userManager, "restaurant-admin@example.test", password);
        var branchManager = await CreateUserAsync(userManager, "branch-admin@example.test", password);
        var member = await CreateUserAsync(userManager, "member@example.test", password);
        var foreignMember = await CreateUserAsync(userManager, "foreign-member@example.test", password);
        var unassignedMember = await CreateUserAsync(userManager, "unassigned@example.test", password);

        var now = DateTime.UtcNow;
        var organization = NewOrganization("Organization A");
        var foreignOrganization = NewOrganization("Organization B");
        var restaurantA = NewRestaurant(organization.OrganizationId, "Restaurant A");
        var restaurantB = NewRestaurant(organization.OrganizationId, "Restaurant B");
        var branchA = NewBranch(organization.OrganizationId, restaurantA.RestaurantId);
        var branchB = NewBranch(organization.OrganizationId, restaurantB.RestaurantId);
        var organizationManagerMembership = NewMembership(organizationManager.Id, organization.OrganizationId);
        var restaurantManagerMembership = NewMembership(restaurantManager.Id, organization.OrganizationId);
        var branchManagerMembership = NewMembership(branchManager.Id, organization.OrganizationId);
        var targetMembership = NewMembership(member.Id, organization.OrganizationId);
        var foreignMembership = NewMembership(foreignMember.Id, foreignOrganization.OrganizationId);
        var unassignedMembership = NewMembership(unassignedMember.Id, organization.OrganizationId);
        var roleManage = NewPermission("roles.manage");
        var assignmentPermission = NewPermission("orders.create");

        var organizationRole = NewRole(organization.OrganizationId, "org-manager", 2);
        var restaurantRole = NewRole(organization.OrganizationId, "restaurant-manager", 4);
        var branchRole = NewRole(organization.OrganizationId, "branch-manager", 8);
        var restaurantAssignmentRole = NewRole(organization.OrganizationId, "restaurant-reader", 4);
        var branchAssignmentRole = NewRole(organization.OrganizationId, "branch-reader", 8);
        var template = new RoleTemplate
        {
            RoleTemplateId = Guid.NewGuid(),
            Code = "organization-template",
            Name = "Organization template",
            AllowedScopeMask = 2,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var platformTemplate = new RoleTemplate
        {
            RoleTemplateId = Guid.NewGuid(),
            Code = "platform-template",
            Name = "Platform template",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        dbContext.AddRange(
            organization,
            foreignOrganization,
            restaurantA,
            restaurantB,
            branchA,
            branchB,
            organizationManagerMembership,
            restaurantManagerMembership,
            branchManagerMembership,
            targetMembership,
            foreignMembership,
            unassignedMembership,
            roleManage,
            assignmentPermission,
            organizationRole,
            restaurantRole,
            branchRole,
            restaurantAssignmentRole,
            branchAssignmentRole,
            template,
            platformTemplate);
        dbContext.OrganizationRolePermissions.AddRange(
            NewGrant(organizationRole.RoleId, roleManage.PermissionKey),
            NewGrant(restaurantRole.RoleId, roleManage.PermissionKey),
            NewGrant(branchRole.RoleId, roleManage.PermissionKey),
            NewGrant(restaurantAssignmentRole.RoleId, assignmentPermission.PermissionKey),
            NewGrant(branchAssignmentRole.RoleId, assignmentPermission.PermissionKey));
        dbContext.MembershipRoleAssignments.AddRange(
            NewAssignment(
                organizationManagerMembership.MembershipId,
                organization.OrganizationId,
                organizationRole.RoleId,
                MembershipRoleScopeType.Organization),
            NewAssignment(
                restaurantManagerMembership.MembershipId,
                organization.OrganizationId,
                restaurantRole.RoleId,
                MembershipRoleScopeType.Restaurant,
                restaurantId: restaurantA.RestaurantId),
            NewAssignment(
                branchManagerMembership.MembershipId,
                organization.OrganizationId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchA.BranchId),
            NewAssignment(
                targetMembership.MembershipId,
                organization.OrganizationId,
                restaurantAssignmentRole.RoleId,
                MembershipRoleScopeType.Restaurant,
                restaurantId: restaurantA.RestaurantId),
            NewAssignment(
                targetMembership.MembershipId,
                organization.OrganizationId,
                branchAssignmentRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchA.BranchId),
            NewAssignment(
                targetMembership.MembershipId,
                organization.OrganizationId,
                branchAssignmentRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchB.BranchId));
        dbContext.RoleTemplatePermissions.Add(new RoleTemplatePermission
        {
            RoleTemplateId = template.RoleTemplateId,
            PermissionKey = assignmentPermission.PermissionKey
        });
        await dbContext.SaveChangesAsync();

        return new AuthorizationScenario(
            organization.OrganizationId,
            foreignOrganization.OrganizationId,
            restaurantA.RestaurantId,
            branchA.BranchId,
            branchB.BranchId,
            targetMembership.MembershipId,
            foreignMembership.MembershipId,
            "org-admin@example.test",
            "restaurant-admin@example.test",
            "branch-admin@example.test",
            "member@example.test",
            branchAssignmentRole.RoleId,
            restaurantAssignmentRole.RoleId,
            restaurantB.RestaurantId,
            unassignedMembership.MembershipId,
            password);
    }

    private static async Task<NaacUser> CreateUserAsync(
        UserManager<NaacUser> userManager,
        string email,
        string password)
    {
        var user = new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            DisplayName = email,
            Status = NaacUserStatus.Active,
            LockoutEnabled = true
        };
        var result = await userManager.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code)));
        return user;
    }

    private static Organization NewOrganization(string name) => new()
    {
        OrganizationId = Guid.NewGuid(),
        LegalName = name,
        Status = OrganizationStatus.Active,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };

    private static OrganizationMembership NewMembership(Guid userId, Guid organizationId) => new()
    {
        MembershipId = Guid.NewGuid(),
        UserId = userId,
        OrganizationId = organizationId,
        Status = OrganizationMembershipStatus.Active,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };

    private static Restaurant NewRestaurant(Guid organizationId, string name) => new()
    {
        RestaurantId = Guid.NewGuid(),
        OrganizationId = organizationId,
        Name = name,
        Status = RestaurantStatus.Active,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };

    private static Branch NewBranch(Guid organizationId, Guid restaurantId) => new()
    {
        BranchId = Guid.NewGuid(),
        OrganizationId = organizationId,
        RestaurantId = restaurantId,
        CityId = Guid.NewGuid(),
        Name = $"Branch {Guid.NewGuid():N}",
        Address = "Test address",
        Status = BranchStatus.Active,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };

    private static Permission NewPermission(string key) => new()
    {
        PermissionKey = key,
        ModuleCode = key.Split('.')[0],
        Description = $"Permission {key}"
    };

    private static OrganizationRole NewRole(Guid organizationId, string code, byte scopeMask) => new()
    {
        RoleId = Guid.NewGuid(),
        OrganizationId = organizationId,
        Code = code,
        Name = code,
        AllowedScopeMask = scopeMask,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };

    private static OrganizationRolePermission NewGrant(Guid roleId, string key) => new()
    {
        RoleId = roleId,
        PermissionKey = key
    };

    private static MembershipRoleAssignment NewAssignment(
        Guid membershipId,
        Guid organizationId,
        Guid roleId,
        MembershipRoleScopeType scopeType,
        Guid? restaurantId = null,
        Guid? branchId = null) => new()
    {
        AssignmentId = Guid.NewGuid(),
        MembershipId = membershipId,
        OrganizationId = organizationId,
        RoleId = roleId,
        ScopeType = scopeType,
        RestaurantId = restaurantId,
        BranchId = branchId,
        AssignedAtUtc = DateTime.UtcNow
    };

    private sealed record AuthorizationScenario(
        Guid OrganizationId,
        Guid ForeignOrganizationId,
        Guid RestaurantAId,
        Guid BranchAId,
        Guid BranchBId,
        Guid TargetMembershipId,
        Guid ForeignMembershipId,
        string OrganizationManagerEmail,
        string RestaurantManagerEmail,
        string BranchManagerEmail,
        string MemberEmail,
        Guid BranchAssignmentRoleId,
        Guid RestaurantAssignmentRoleId,
        Guid RestaurantBId,
        Guid UnassignedMembershipId,
        string Password);
}
