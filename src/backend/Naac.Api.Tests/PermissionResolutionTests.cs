using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class PermissionResolutionTests
{
    [Fact]
    public async Task AuthorizationCombinesOnlyAssignmentsThatCoverTheRequestedResource()
    {
        await using var factory = new NaacApiFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var scenario = await SeedScenarioAsync(dbContext);
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var principal = Principal(scenario.UserId);

        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new OrganizationAuthorizationResource(scenario.OrganizationId)));
        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new RestaurantAuthorizationResource(scenario.RestaurantAId)));
        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new BranchAuthorizationResource(scenario.BranchAId)));
        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new BranchAuthorizationResource(scenario.BranchBId)));

        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "payments.record",
            new OrganizationAuthorizationResource(scenario.OrganizationId)));
        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "payments.record",
            new RestaurantAuthorizationResource(scenario.RestaurantAId)));
        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "payments.record",
            new BranchAuthorizationResource(scenario.BranchAId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "payments.record",
            new RestaurantAuthorizationResource(scenario.RestaurantBId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "payments.record",
            new BranchAuthorizationResource(scenario.BranchBId)));

        Assert.True(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "tables.open_session",
            new BranchAuthorizationResource(scenario.BranchAId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "tables.open_session",
            new RestaurantAuthorizationResource(scenario.RestaurantAId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "tables.open_session",
            new BranchAuthorizationResource(scenario.BranchBId)));

        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new RestaurantAuthorizationResource(scenario.ForeignRestaurantId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new BranchAuthorizationResource(Guid.NewGuid())));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "Orders.Create",
            new OrganizationAuthorizationResource(scenario.OrganizationId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.ForeignOrganizationId,
            "orders.create",
            new OrganizationAuthorizationResource(scenario.ForeignOrganizationId)));
    }

    [Fact]
    public async Task PlatformPermissionsAreSeparateAndMembershipSuspensionTakesEffectImmediately()
    {
        await using var factory = new NaacApiFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var scenario = await SeedScenarioAsync(dbContext);
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var principal = Principal(scenario.UserId);

        var platformResult = await authorization.AuthorizeAsync(
            principal,
            new PlatformPermissionContext(),
            new PermissionRequirement("platform.audit.read"));
        Assert.True(platformResult.Succeeded);

        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "platform.audit.read",
            new OrganizationAuthorizationResource(scenario.OrganizationId)));
        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.ForeignOrganizationId,
            "platform.audit.read",
            new OrganizationAuthorizationResource(scenario.ForeignOrganizationId)));

        var membership = await dbContext.OrganizationMemberships
            .SingleAsync(item => item.MembershipId == scenario.MembershipId);
        membership.Status = OrganizationMembershipStatus.Suspended;
        await dbContext.SaveChangesAsync();

        Assert.False(await AuthorizeAsync(
            authorization,
            principal,
            scenario.OrganizationId,
            "orders.create",
            new OrganizationAuthorizationResource(scenario.OrganizationId)));
        Assert.True((await authorization.AuthorizeAsync(
            principal,
            new PlatformPermissionContext(),
            new PermissionRequirement("platform.audit.read"))).Succeeded);

        var user = await dbContext.Users.SingleAsync(item => item.Id == scenario.UserId);
        user.Status = NaacUserStatus.Disabled;
        await dbContext.SaveChangesAsync();
        Assert.False((await authorization.AuthorizeAsync(
            principal,
            new PlatformPermissionContext(),
            new PermissionRequirement("platform.audit.read"))).Succeeded);
    }

    [Fact]
    public async Task CustomPlatformTemplateDoesNotBypassTenantMembershipAuthorization()
    {
        await using var factory = new NaacApiFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var scenario = await SeedScenarioAsync(dbContext);
        var user = NewUser();
        var now = DateTime.UtcNow;
        var templateId = Guid.NewGuid();
        dbContext.Users.Add(user);
        dbContext.Permissions.Add(new Permission
        {
            PermissionKey = "cities.manage",
            ModuleCode = "platform",
            Description = "Manage cities"
        });
        dbContext.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = templateId,
            Code = "custom-platform-template",
            Name = "Custom platform",
            AllowedScopeMask = 1,
            IsReadOnly = false,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        dbContext.RoleTemplatePermissions.Add(new RoleTemplatePermission
        {
            RoleTemplateId = templateId,
            PermissionKey = "cities.manage"
        });
        dbContext.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = user.Id,
            RoleTemplateId = templateId,
            AssignedAtUtc = now
        });
        await dbContext.SaveChangesAsync();

        var principal = Principal(user.Id);
        var resolver = scope.ServiceProvider.GetRequiredService<PermissionResolver>();
        Assert.True(await resolver.HasPlatformPermissionAsync(principal, "cities.manage"));
        Assert.False(await resolver.HasOrganizationPermissionAsync(
            principal,
            "orders.create",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new OrganizationAuthorizationResource(scenario.OrganizationId))));
        Assert.False(await resolver.HasOrganizationPermissionAsync(
            principal,
            "cities.manage",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new OrganizationAuthorizationResource(scenario.OrganizationId))));
    }

    [Fact]
    public async Task PlatformAdminWithoutMembershipReceivesCatalogPermissionsForValidatedTenantResources()
    {
        await using var factory = new NaacApiFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var scenario = await SeedScenarioAsync(dbContext);
        var user = NewUser();
        var now = DateTime.UtcNow;
        var templateId = Guid.NewGuid();
        dbContext.Users.Add(user);
        dbContext.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = templateId,
            Code = "platform-admin",
            Name = "Platform administrator",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        dbContext.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = user.Id,
            RoleTemplateId = templateId,
            AssignedAtUtc = now
        });
        await dbContext.SaveChangesAsync();

        var principal = Principal(user.Id);
        var resolver = scope.ServiceProvider.GetRequiredService<PermissionResolver>();
        Assert.True(await resolver.HasOrganizationPermissionAsync(
            principal,
            "orders.create",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new OrganizationAuthorizationResource(scenario.OrganizationId))));
        Assert.True(await resolver.HasOrganizationPermissionAsync(
            principal,
            "payments.record",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new BranchAuthorizationResource(scenario.BranchAId))));
        Assert.False(await resolver.HasOrganizationPermissionAsync(
            principal,
            "orders.create",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new RestaurantAuthorizationResource(scenario.ForeignRestaurantId))));
        Assert.False(await resolver.HasOrganizationPermissionAsync(
            principal,
            "not.registered",
            new OrganizationPermissionContext(
                scenario.OrganizationId,
                new OrganizationAuthorizationResource(scenario.OrganizationId))));

        var effective = await resolver.GetEffectivePermissionsAsync(principal, scenario.OrganizationId);
        var effectiveGrants = effective!;
        Assert.Equal(
            new[] { "orders.create", "payments.record", "tables.open_session" },
            effectiveGrants.Select(grant => grant.PermissionKey));
        Assert.All(effectiveGrants, grant =>
        {
            Assert.Equal("Organization", grant.ScopeType);
            Assert.Equal(scenario.OrganizationId, grant.ResourceId);
        });
        Assert.Equal(
            new[] { "platform.audit.read" },
            await resolver.GetEffectivePlatformPermissionsAsync(principal));

        var organization = await dbContext.Organizations
            .SingleAsync(item => item.OrganizationId == scenario.OrganizationId);
        organization.Status = OrganizationStatus.Suspended;
        await dbContext.SaveChangesAsync();
        Assert.False(await resolver.HasOrganizationPermissionAsync(
            principal,
            "orders.create",
            new OrganizationPermissionContext(scenario.OrganizationId)));
        Assert.Null(await resolver.GetEffectivePermissionsAsync(principal, scenario.OrganizationId));
    }

    private static async Task<bool> AuthorizeAsync(
        IAuthorizationService authorization,
        ClaimsPrincipal principal,
        Guid organizationId,
        string permissionKey,
        AuthorizationResource? resource) =>
        (await authorization.AuthorizeAsync(
            principal,
            new OrganizationPermissionContext(organizationId, resource),
            new PermissionRequirement(permissionKey))).Succeeded;

    private static ClaimsPrincipal Principal(Guid userId) =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            authenticationType: "test"));

    private static async Task<AuthorizationScenario> SeedScenarioAsync(NaacDbContext dbContext)
    {
        var now = DateTime.UtcNow;
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        var foreignOrganization = NewOrganization("Organization B");
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var restaurantA = NewRestaurant(organization.OrganizationId, "Restaurant A");
        var restaurantB = NewRestaurant(organization.OrganizationId, "Restaurant B");
        var foreignRestaurant = NewRestaurant(foreignOrganization.OrganizationId, "Foreign Restaurant");
        var branchA = NewBranch(organization.OrganizationId, restaurantA.RestaurantId);
        var branchB = NewBranch(organization.OrganizationId, restaurantB.RestaurantId);

        dbContext.AddRange(user, organization, foreignOrganization, membership);
        dbContext.Restaurants.AddRange(restaurantA, restaurantB, foreignRestaurant);
        dbContext.Branches.AddRange(branchA, branchB);
        dbContext.Permissions.AddRange(
            NewPermission("orders.create"),
            NewPermission("payments.record"),
            NewPermission("tables.open_session"),
            NewPermission("platform.audit.read"));

        var organizationRole = NewRole(organization.OrganizationId, "organization-role", 2);
        var restaurantRole = NewRole(organization.OrganizationId, "restaurant-role", 4);
        var branchRole = NewRole(organization.OrganizationId, "branch-role", 8);
        dbContext.OrganizationRoles.AddRange(organizationRole, restaurantRole, branchRole);
        dbContext.OrganizationRolePermissions.AddRange(
            NewGrant(organizationRole.RoleId, "orders.create"),
            NewGrant(restaurantRole.RoleId, "payments.record"),
            NewGrant(branchRole.RoleId, "tables.open_session"));
        dbContext.MembershipRoleAssignments.AddRange(
            NewAssignment(
                membership.MembershipId,
                organization.OrganizationId,
                organizationRole.RoleId,
                MembershipRoleScopeType.Organization),
            NewAssignment(
                membership.MembershipId,
                organization.OrganizationId,
                restaurantRole.RoleId,
                MembershipRoleScopeType.Restaurant,
                restaurantId: restaurantA.RestaurantId),
            NewAssignment(
                membership.MembershipId,
                organization.OrganizationId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchA.BranchId));

        var platformTemplateId = Guid.NewGuid();
        dbContext.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = platformTemplateId,
            Code = "test-platform",
            Name = "Test platform",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        dbContext.RoleTemplatePermissions.Add(new RoleTemplatePermission
        {
            RoleTemplateId = platformTemplateId,
            PermissionKey = "platform.audit.read"
        });
        dbContext.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = user.Id,
            RoleTemplateId = platformTemplateId,
            AssignedAtUtc = now
        });

        await dbContext.SaveChangesAsync();
        return new AuthorizationScenario(
            user.Id,
            organization.OrganizationId,
            foreignOrganization.OrganizationId,
            membership.MembershipId,
            restaurantA.RestaurantId,
            restaurantB.RestaurantId,
            foreignRestaurant.RestaurantId,
            branchA.BranchId,
            branchB.BranchId);
    }

    private static NaacUser NewUser()
    {
        var userId = Guid.NewGuid();
        var email = $"{userId:N}@example.test";
        var now = DateTime.UtcNow;
        return new NaacUser
        {
            Id = userId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Authorization Test User",
            Status = NaacUserStatus.Active,
            LockoutEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Organization NewOrganization(string legalName)
    {
        var now = DateTime.UtcNow;
        return new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = legalName,
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Restaurant NewRestaurant(Guid organizationId, string name)
    {
        var now = DateTime.UtcNow;
        return new Restaurant
        {
            RestaurantId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Name = name,
            Status = RestaurantStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Branch NewBranch(Guid organizationId, Guid restaurantId)
    {
        var now = DateTime.UtcNow;
        return new Branch
        {
            BranchId = Guid.NewGuid(),
            OrganizationId = organizationId,
            RestaurantId = restaurantId,
            CityId = Guid.NewGuid(),
            Name = $"Branch {Guid.NewGuid():N}",
            Address = "Test address",
            Status = BranchStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Permission NewPermission(string key) => new()
    {
        PermissionKey = key,
        ModuleCode = key.Split('.')[0],
        Description = $"Permission {key}"
    };

    private static OrganizationRole NewRole(Guid organizationId, string code, byte allowedScopeMask)
    {
        var now = DateTime.UtcNow;
        return new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = code,
            Name = code,
            AllowedScopeMask = allowedScopeMask,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static OrganizationRolePermission NewGrant(Guid roleId, string permissionKey) => new()
    {
        RoleId = roleId,
        PermissionKey = permissionKey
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
        Guid UserId,
        Guid OrganizationId,
        Guid ForeignOrganizationId,
        Guid MembershipId,
        Guid RestaurantAId,
        Guid RestaurantBId,
        Guid ForeignRestaurantId,
        Guid BranchAId,
        Guid BranchBId);
}
