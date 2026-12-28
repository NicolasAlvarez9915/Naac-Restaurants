using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authorization;
using Naac.Api.Authentication;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class AuthEndpointsTests : IAsyncLifetime
{
    private readonly NaacApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task LoginRequiresAntiforgeryAndAnonymousSessionDoesNotRedirect()
    {
        var loginResponse = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("unknown@example.test", "invalid"));
        await GetAntiforgeryTokenAsync();
        using var invalidTokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest("unknown@example.test", "invalid"))
        };
        invalidTokenRequest.Headers.Add("X-XSRF-TOKEN", "invalid-token");
        var invalidTokenResponse = await _client.SendAsync(invalidTokenRequest);
        var sessionResponse = await _client.GetAsync("/api/auth/session");
        var permissionSummaryResponse = await _client.GetAsync(
            $"/api/auth/organizations/{Guid.NewGuid()}/effective-permissions");
        var platformPermissionResponse = await _client.GetAsync(
            "/api/auth/platform/effective-permissions");

        Assert.Equal(HttpStatusCode.BadRequest, loginResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidTokenResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, permissionSummaryResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, platformPermissionResponse.StatusCode);
        Assert.NotEqual("text/html", sessionResponse.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("Location", sessionResponse.Headers.Select(header => header.Key));
    }

    [Fact]
    public async Task InitialSetupStatusReturnsOnlyWhetherTheInstallIsEmpty()
    {
        var response = await _client.GetAsync("/api/auth/initial-setup");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"required\":true}", body);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task InitialSetupIsUnavailableWhenEitherUsersOrOrganizationsExist(
        bool seedUser,
        bool seedOrganization)
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            if (seedUser)
            {
                var now = DateTime.UtcNow;
                dbContext.Users.Add(new NaacUser
                {
                    Id = Guid.NewGuid(),
                    UserName = "existing@example.test",
                    NormalizedUserName = "EXISTING@EXAMPLE.TEST",
                    Email = "existing@example.test",
                    NormalizedEmail = "EXISTING@EXAMPLE.TEST",
                    DisplayName = "Existing User",
                    Status = NaacUserStatus.Active,
                    LockoutEnabled = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            }
            if (seedOrganization) dbContext.Organizations.Add(NewOrganization("Existing Org", OrganizationStatus.Active));
            await dbContext.SaveChangesAsync();
        }

        var status = await _client.GetFromJsonAsync<InitialSetupStatusResponse>(
            "/api/auth/initial-setup");
        var token = await GetAntiforgeryTokenAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/initial-setup")
        {
            Content = JsonContent.Create(new InitialSetupRequest(
                "owner@example.test",
                "Owner",
                "NaacTest-password1!"))
        };
        request.Headers.Add("X-XSRF-TOKEN", token);
        var response = await _client.SendAsync(request);

        Assert.False(status!.Required);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scopeAfter = _factory.Services.CreateScope();
        var stored = scopeAfter.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(seedUser ? 1 : 0, await stored.Users.CountAsync());
        Assert.Equal(seedOrganization ? 1 : 0, await stored.Organizations.CountAsync());
        Assert.Empty(await stored.OrganizationMemberships.ToListAsync());
    }

    [Fact]
    public async Task InitialSetupPostRequiresAntiforgery()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/initial-setup",
            new InitialSetupRequest(
                "owner@example.test",
                "Owner",
                "NaacTest-password1!"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Empty(await dbContext.Users.ToListAsync());
        Assert.Empty(await dbContext.Organizations.ToListAsync());
    }

    [Fact]
    public async Task PlatformEffectivePermissionsReturnsEmptyForAuthenticatedUserWithoutPlatformRole()
    {
        var user = await CreateUserAsync("no-platform-role@example.test");
        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await PostLoginAsync("no-platform-role@example.test", user.Password, token)).StatusCode);

        var response = await _client.GetAsync("/api/auth/platform/effective-permissions");
        var permissions = await response.Content.ReadFromJsonAsync<List<string>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(permissions!);
    }

    [Fact]
    public async Task PlatformEffectivePermissionsReturnsOnlyCurrentUsersPlatformModuleGrants()
    {
        var currentUser = await CreateUserAsync("platform-admin@example.test");
        var otherUser = await CreateUserAsync("other-platform-admin@example.test");
        var now = DateTime.UtcNow;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var currentTemplateId = Guid.NewGuid();
            var otherTemplateId = Guid.NewGuid();
            dbContext.RoleTemplates.AddRange(
                new RoleTemplate
                {
                    RoleTemplateId = currentTemplateId,
                    Code = "current-platform-test",
                    Name = "Current platform test",
                    AllowedScopeMask = 1,
                    IsReadOnly = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new RoleTemplate
                {
                    RoleTemplateId = otherTemplateId,
                    Code = "other-platform-test",
                    Name = "Other platform test",
                    AllowedScopeMask = 1,
                    IsReadOnly = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            dbContext.Permissions.AddRange(
                new Permission
                {
                    PermissionKey = "cities.manage",
                    ModuleCode = "platform",
                    Description = "Manage cities"
                },
                new Permission
                {
                    PermissionKey = "organizations.manage",
                    ModuleCode = "platform",
                    Description = "Manage organizations"
                },
                new Permission
                {
                    PermissionKey = "platform.audit.read",
                    ModuleCode = "platform",
                    Description = "Read platform audit"
                },
                new Permission
                {
                    PermissionKey = "orders.create",
                    ModuleCode = "orders",
                    Description = "Create orders"
                });
            dbContext.RoleTemplatePermissions.AddRange(
                new RoleTemplatePermission
                {
                    RoleTemplateId = currentTemplateId,
                    PermissionKey = "cities.manage"
                },
                new RoleTemplatePermission
                {
                    RoleTemplateId = currentTemplateId,
                    PermissionKey = "organizations.manage"
                },
                new RoleTemplatePermission
                {
                    RoleTemplateId = currentTemplateId,
                    PermissionKey = "orders.create"
                },
                new RoleTemplatePermission
                {
                    RoleTemplateId = otherTemplateId,
                    PermissionKey = "platform.audit.read"
                });
            dbContext.UserPlatformRoleTemplateAssignments.AddRange(
                new UserPlatformRoleTemplateAssignment
                {
                    UserId = currentUser.UserId,
                    RoleTemplateId = currentTemplateId,
                    AssignedAtUtc = now
                },
                new UserPlatformRoleTemplateAssignment
                {
                    UserId = otherUser.UserId,
                    RoleTemplateId = otherTemplateId,
                    AssignedAtUtc = now
                });
            await dbContext.SaveChangesAsync();
        }

        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await PostLoginAsync("platform-admin@example.test", currentUser.Password, token)).StatusCode);

        var response = await _client.GetAsync("/api/auth/platform/effective-permissions");
        var permissions = await response.Content.ReadFromJsonAsync<List<string>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { "cities.manage", "organizations.manage" }, permissions);
    }

    [Fact]
    public async Task ValidLoginIssuesHttpOnlyCookieAndReturnsCurrentSession()
    {
        var user = await CreateUserAsync("active@example.test");
        var token = await GetAntiforgeryTokenAsync();
        var loginResponse = await PostLoginAsync("active@example.test", user.Password, token);
        var cookie = Assert.Single(loginResponse.Headers.GetValues("Set-Cookie"));
        var session = await _client.GetFromJsonAsync<AuthenticatedSessionResponse>("/api/auth/session");

        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        Assert.Contains("naac.auth=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(user.UserId, session!.UserId);
        Assert.Equal("active@example.test", session.Email);
    }

    [Fact]
    public async Task InvalidPasswordAndInactiveUserReceiveGenericUnauthorizedResponse()
    {
        await CreateUserAsync("active@example.test");
        var inactive = await CreateUserAsync("inactive@example.test", NaacUserStatus.Suspended);
        var token = await GetAntiforgeryTokenAsync();
        var wrongPassword = await PostLoginAsync("active@example.test", "wrong", token);
        var suspendedUser = await PostLoginAsync("inactive@example.test", inactive.Password, token);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, suspendedUser.StatusCode);
        Assert.Equal(await wrongPassword.Content.ReadAsStringAsync(), await suspendedUser.Content.ReadAsStringAsync());
        Assert.False(HasAuthenticationCookie(wrongPassword));
        Assert.False(HasAuthenticationCookie(suspendedUser));
    }

    [Fact]
    public async Task FiveFailedAttemptsLockOutUserAndKeepResponseGeneric()
    {
        var account = await CreateUserAsync("lockout@example.test");
        var token = await GetAntiforgeryTokenAsync();
        var responseBodies = new List<string>();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await PostLoginAsync("lockout@example.test", "wrong", token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            responseBodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.All(responseBodies, body => Assert.Equal(responseBodies[0], body));
        var correctPasswordAfterLockout = await PostLoginAsync("lockout@example.test", account.Password, token);
        Assert.Equal(HttpStatusCode.Unauthorized, correctPasswordAfterLockout.StatusCode);
        Assert.False(HasAuthenticationCookie(correctPasswordAfterLockout));
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NaacUser>>();
        var lockedUser = await userManager.FindByEmailAsync("lockout@example.test");
        Assert.True(await userManager.IsLockedOutAsync(lockedUser!));
    }

    [Fact]
    public async Task UserStatusIsRevalidatedForEachAuthenticatedRequest()
    {
        var user = await CreateUserAsync("status@example.test");
        var token = await GetAntiforgeryTokenAsync();
        var loginResponse = await PostLoginAsync("status@example.test", user.Password, token);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/auth/session")).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var storedUser = await dbContext.Users.SingleAsync(candidate => candidate.Id == user.UserId);
            storedUser.Status = NaacUserStatus.Disabled;
            await dbContext.SaveChangesAsync();
        }

        var nextRequest = await _client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, nextRequest.StatusCode);
    }

    [Fact]
    public async Task OrganizationsAreFilteredByCurrentUserAndActiveMembershipAndOrganization()
    {
        var user = await CreateUserAsync("member@example.test");
        var otherUser = await CreateUserAsync("other@example.test");
        var active = NewOrganization("Active Org", OrganizationStatus.Active);
        var suspendedOrganization = NewOrganization("Suspended Org", OrganizationStatus.Suspended);
        var suspendedMembershipOrganization = NewOrganization("Membership Suspended Org", OrganizationStatus.Active);
        var foreignUserOrganization = NewOrganization("Other User Org", OrganizationStatus.Active);

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            dbContext.Organizations.AddRange(
                active,
                suspendedOrganization,
                suspendedMembershipOrganization,
                foreignUserOrganization);
            dbContext.OrganizationMemberships.AddRange(
                NewMembership(user.UserId, active.OrganizationId, OrganizationMembershipStatus.Active),
                NewMembership(user.UserId, suspendedOrganization.OrganizationId, OrganizationMembershipStatus.Active),
                NewMembership(user.UserId, suspendedMembershipOrganization.OrganizationId, OrganizationMembershipStatus.Suspended),
                NewMembership(otherUser.UserId, foreignUserOrganization.OrganizationId, OrganizationMembershipStatus.Active));
            await dbContext.SaveChangesAsync();
        }

        var token = await GetAntiforgeryTokenAsync();
        var loginResponse = await PostLoginAsync("member@example.test", user.Password, token);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);

        var organizations = await _client.GetFromJsonAsync<List<OrganizationSummaryResponse>>("/api/auth/organizations");

        var organization = Assert.Single(organizations!);
        Assert.Equal(active.OrganizationId, organization.OrganizationId);
        Assert.Equal("Active Org", organization.LegalName);
    }

    [Fact]
    public async Task PlatformAdminWithoutMembershipListsActiveOrganizationsAndGetsTenantCatalogPermissions()
    {
        var user = await CreateUserAsync("global-admin@example.test");
        var active = NewOrganization("Active Org", OrganizationStatus.Active);
        var suspended = NewOrganization("Suspended Org", OrganizationStatus.Suspended);
        var now = DateTime.UtcNow;
        var templateId = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            dbContext.Organizations.AddRange(active, suspended);
            dbContext.Permissions.AddRange(
                new Permission
                {
                    PermissionKey = "cities.manage",
                    ModuleCode = "platform",
                    Description = "Manage cities"
                },
                new Permission
                {
                    PermissionKey = "platform.audit.read",
                    ModuleCode = "platform",
                    Description = "Read platform audit"
                },
                new Permission
                {
                    PermissionKey = "orders.create",
                    ModuleCode = "orders",
                    Description = "Create orders"
                },
                new Permission
                {
                    PermissionKey = "payments.record",
                    ModuleCode = "pos",
                    Description = "Record payments"
                });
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
                UserId = user.UserId,
                RoleTemplateId = templateId,
                AssignedAtUtc = now
            });
            await dbContext.SaveChangesAsync();
        }

        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostLoginAsync("global-admin@example.test", user.Password, token)).StatusCode);

        var organizations = await _client.GetFromJsonAsync<List<OrganizationSummaryResponse>>(
            "/api/auth/organizations");
        var organization = Assert.Single(organizations!);
        Assert.Equal(active.OrganizationId, organization.OrganizationId);

        var effective = await _client.GetFromJsonAsync<List<EffectivePermissionGrant>>(
            $"/api/auth/organizations/{active.OrganizationId}/effective-permissions");
        Assert.Equal(
            new[]
            {
                new EffectivePermissionGrant("orders.create", "Organization", active.OrganizationId),
                new EffectivePermissionGrant("payments.record", "Organization", active.OrganizationId)
            },
            effective);
        var platformPermissions = await _client.GetFromJsonAsync<List<string>>(
            "/api/auth/platform/effective-permissions");
        Assert.Equal(new[] { "cities.manage", "platform.audit.read" }, platformPermissions);

        using var verify = _factory.Services.CreateScope();
        var verificationDb = verify.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Empty(await verificationDb.OrganizationMemberships.ToListAsync());
    }

    [Fact]
    public async Task EffectivePermissionsRequiresActiveMembershipReturnsOnlyCurrentUsersScopesAndReflectsRevocation()
    {
        var user = await CreateUserAsync("permissions@example.test");
        var otherUser = await CreateUserAsync("permissions-other@example.test");
        var organization = NewOrganization("RBAC Organization", OrganizationStatus.Active);
        var restaurantId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            dbContext.Organizations.Add(organization);
            dbContext.Restaurants.Add(new Restaurant
            {
                RestaurantId = restaurantId,
                OrganizationId = organization.OrganizationId,
                Name = "RBAC Restaurant",
                Status = RestaurantStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });

            var otherMembership = NewMembership(
                otherUser.UserId,
                organization.OrganizationId,
                OrganizationMembershipStatus.Active);
            var otherRoleId = Guid.NewGuid();
            dbContext.OrganizationMemberships.Add(otherMembership);
            dbContext.Permissions.Add(new Permission
            {
                PermissionKey = "payments.record",
                ModuleCode = "pos",
                Description = "Record payments"
            });
            dbContext.OrganizationRoles.Add(new OrganizationRole
            {
                RoleId = otherRoleId,
                OrganizationId = organization.OrganizationId,
                Code = "other-user-role",
                Name = "Other user role",
                AllowedScopeMask = 2,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            dbContext.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = otherRoleId,
                PermissionKey = "payments.record"
            });
            dbContext.MembershipRoleAssignments.Add(new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = otherMembership.MembershipId,
                OrganizationId = organization.OrganizationId,
                RoleId = otherRoleId,
                ScopeType = MembershipRoleScopeType.Organization,
                AssignedAtUtc = now
            });
            await dbContext.SaveChangesAsync();
        }

        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await PostLoginAsync("permissions@example.test", user.Password, token)).StatusCode);

        var endpoint = $"/api/auth/organizations/{organization.OrganizationId}/effective-permissions";
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(endpoint)).StatusCode);

        OrganizationMembership membership;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            membership = NewMembership(
                user.UserId,
                organization.OrganizationId,
                OrganizationMembershipStatus.Active);
            dbContext.OrganizationMemberships.Add(membership);
            await dbContext.SaveChangesAsync();
        }

        var emptyPermissions = await _client.GetFromJsonAsync<List<EffectivePermissionGrant>>(endpoint);
        Assert.Empty(emptyPermissions!);

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var roleId = Guid.NewGuid();
            dbContext.Permissions.Add(new Permission
            {
                PermissionKey = "orders.create",
                ModuleCode = "orders",
                Description = "Create orders"
            });
            dbContext.OrganizationRoles.Add(new OrganizationRole
            {
                RoleId = roleId,
                OrganizationId = organization.OrganizationId,
                Code = "current-user-role",
                Name = "Current user role",
                AllowedScopeMask = 4,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            dbContext.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = roleId,
                PermissionKey = "orders.create"
            });
            dbContext.MembershipRoleAssignments.Add(new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = membership.MembershipId,
                OrganizationId = organization.OrganizationId,
                RoleId = roleId,
                ScopeType = MembershipRoleScopeType.Restaurant,
                RestaurantId = restaurantId,
                AssignedAtUtc = now
            });
            await dbContext.SaveChangesAsync();
        }

        var permissions = await _client.GetFromJsonAsync<List<EffectivePermissionGrant>>(endpoint);
        var grant = Assert.Single(permissions!);
        Assert.Equal("orders.create", grant.PermissionKey);
        Assert.Equal("Restaurant", grant.ScopeType);
        Assert.Equal(restaurantId, grant.ResourceId);

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var storedMembership = await dbContext.OrganizationMemberships
                .SingleAsync(item => item.MembershipId == membership.MembershipId);
            storedMembership.Status = OrganizationMembershipStatus.Suspended;
            await dbContext.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(endpoint)).StatusCode);
    }

    [Fact]
    public async Task LogoutRequiresAntiforgeryAndClearsSession()
    {
        var user = await CreateUserAsync("logout@example.test");
        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await PostLoginAsync("logout@example.test", user.Password, token)).StatusCode);

        var freshToken = await GetAntiforgeryTokenAsync();
        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { })
        };
        logoutRequest.Headers.Add("X-XSRF-TOKEN", freshToken);
        var logoutResponse = await _client.SendAsync(logoutRequest);

        Assert.True(
            logoutResponse.StatusCode == HttpStatusCode.NoContent,
            await logoutResponse.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/auth/session")).StatusCode);
    }

    [Fact]
    public async Task InvalidLogoutTokenDoesNotChangeAuthenticatedSession()
    {
        var user = await CreateUserAsync("invalid-logout@example.test");
        var token = await GetAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await PostLoginAsync("invalid-logout@example.test", user.Password, token)).StatusCode);

        using var invalidTokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { })
        };
        invalidTokenRequest.Headers.Add("X-XSRF-TOKEN", "invalid-token");
        var invalidTokenResponse = await _client.SendAsync(invalidTokenRequest);

        Assert.Equal(HttpStatusCode.BadRequest, invalidTokenResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/auth/session")).StatusCode);
    }

    [Fact]
    public async Task CorsAllowsCredentialsOnlyFromConfiguredAngularOrigin()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        request.Headers.Add("Origin", "http://localhost:4200");

        var response = await _client.SendAsync(request);

        Assert.Equal("http://localhost:4200", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));

        using var untrustedRequest = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        untrustedRequest.Headers.Add("Origin", "http://untrusted.example");
        var untrustedResponse = await _client.SendAsync(untrustedRequest);
        Assert.False(untrustedResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private async Task<string> GetAntiforgeryTokenAsync()
    {
        var response = await _client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery");
        return response!.RequestToken;
    }

    private async Task<HttpResponseMessage> PostLoginAsync(string email, string password, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await _client.SendAsync(request);
    }

    private static bool HasAuthenticationCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(cookie => cookie.StartsWith("naac.auth=", StringComparison.OrdinalIgnoreCase));

    private async Task<(Guid UserId, string Password)> CreateUserAsync(
        string email,
        NaacUserStatus status = NaacUserStatus.Active)
    {
        var password = $"NaacTest-{Guid.NewGuid():N}aA1!";
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NaacUser>>();
        var user = new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            DisplayName = email,
            Status = status,
            LockoutEnabled = true
        };
        var result = await userManager.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code)));
        return (user.Id, password);
    }

    private static Organization NewOrganization(string legalName, OrganizationStatus status) => new()
    {
        OrganizationId = Guid.NewGuid(),
        LegalName = legalName,
        Status = status
    };

    private static OrganizationMembership NewMembership(
        Guid userId,
        Guid organizationId,
        OrganizationMembershipStatus status) => new()
    {
        MembershipId = Guid.NewGuid(),
        UserId = userId,
        OrganizationId = organizationId,
        Status = status,
        RevokedAtUtc = status == OrganizationMembershipStatus.Revoked ? DateTime.UtcNow : null
    };
}

public sealed class NaacApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"NaacApiTests_{Guid.NewGuid():N}";
    private readonly SaveChangesInterceptor? _saveChangesInterceptor;

    public NaacApiFactory(SaveChangesInterceptor? saveChangesInterceptor = null) =>
        _saveChangesInterceptor = saveChangesInterceptor;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Cors:AngularOrigin", "http://localhost:4200");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cors:AngularOrigin"] = "http://localhost:4200"
            }));
        builder.ConfigureServices(services =>
            services.AddDbContext<NaacDbContext>(options =>
            {
                options
                    .UseInMemoryDatabase(_databaseName)
                    // Transactional behavior is covered with SQLite in Naac.Persistence.Tests.
                    .ConfigureWarnings(warnings =>
                        warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                if (_saveChangesInterceptor is not null)
                {
                    options.AddInterceptors(_saveChangesInterceptor);
                }
            }));
    }
}
