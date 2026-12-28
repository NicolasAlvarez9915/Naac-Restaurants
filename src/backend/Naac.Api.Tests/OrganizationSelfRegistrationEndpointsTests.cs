using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authentication;
using Naac.Api.Platform;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class OrganizationSelfRegistrationEndpointsTests : IDisposable
{
    private readonly SelfRegistrationApiFactory _factory = new("Development");
    private readonly HttpClient _client;

    public OrganizationSelfRegistrationEndpointsTests()
    {
        _client = CreateClient(_factory);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task NewIdentityCreatesOrganizationAndSessionWithoutConfirmingEmail()
    {
        await SeedOrganizationAdminTemplateAsync();
        var request = Request(
            email: "  owner@example.test ",
            displayName: " Owner Name ",
            legalName: " Owner Foods ",
            commercialName: " Owner Kitchen ",
            taxIdentifier: " co-123 ",
            timeZoneId: " America/Bogota ");

        using var response = await SendMutationAsync(_client, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        Assert.NotEqual(Guid.Empty, created.OrganizationId);
        Assert.Equal("Owner Foods", created.LegalName);
        Assert.Equal("Owner Kitchen", created.CommercialName);
        Assert.Equal("America/Bogota", created.TimeZoneId);

        using var responseJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(responseJson.RootElement.TryGetProperty("email", out _));
        Assert.False(responseJson.RootElement.TryGetProperty("password", out _));
        Assert.False(responseJson.RootElement.TryGetProperty("verificationUrl", out _));
        Assert.False(responseJson.RootElement.TryGetProperty("token", out _));

        var session = await _client.GetFromJsonAsync<AuthenticatedSessionResponse>("/api/auth/session");
        Assert.NotNull(session);
        Assert.Equal("owner@example.test", session.Email);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var owner = await db.Users.SingleAsync(user => user.Id == session.UserId);
        Assert.False(owner.EmailConfirmed);
        Assert.Equal("Owner Name", owner.DisplayName);
        Assert.Equal(NaacUserStatus.Active, owner.Status);

        var organization = await db.Organizations.SingleAsync(
            item => item.OrganizationId == created.OrganizationId);
        Assert.Equal(OrganizationStatus.Active, organization.Status);
        Assert.Equal("CO-123", organization.TaxIdentifier);
        var membership = await db.OrganizationMemberships.SingleAsync(
            item => item.OrganizationId == created.OrganizationId && item.UserId == owner.Id);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        var assignment = await db.MembershipRoleAssignments.SingleAsync(
            item => item.MembershipId == membership.MembershipId);
        Assert.Equal(MembershipRoleScopeType.Organization, assignment.ScopeType);
        var role = await db.OrganizationRoles.SingleAsync(item => item.RoleId == assignment.RoleId);
        Assert.Equal("organization-admin", role.Code);
        Assert.DoesNotContain(await db.OrganizationRolePermissions
            .Where(item => item.RoleId == role.RoleId)
            .Select(item => item.PermissionKey)
            .ToListAsync(),
            permissionKey => permissionKey.StartsWith("platform.", StringComparison.Ordinal));
        Assert.Empty(await db.UserPlatformRoleTemplateAssignments
            .Where(item => item.UserId == owner.Id)
            .ToListAsync());

        var auditDetails = await db.PlatformAuditEvents
            .Where(item => item.SubjectId == created.OrganizationId
                && item.ActionCode == "platform.organization.self-registered")
            .Select(item => item.DetailsJson!)
            .Concat(db.OrganizationAuditEvents
                .Where(item => item.OrganizationId == created.OrganizationId
                    && item.ActionCode == "organization.self-registered")
                .Select(item => item.DetailsJson!))
            .ToListAsync();
        Assert.Equal(2, auditDetails.Count);
        Assert.All(auditDetails, details =>
        {
            Assert.DoesNotContain(request.Email!, details, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(request.TaxIdentifier!, details, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(request.Password!, details, StringComparison.Ordinal);
        });

        var visibleOrganizations = await _client.GetFromJsonAsync<OrganizationSummaryResponse[]>(
            "/api/auth/organizations");
        Assert.Contains(visibleOrganizations!, item => item.OrganizationId == created.OrganizationId);
    }

    [Fact]
    public async Task ExistingAnonymousIdentityCreatesOrganizationWithoutChangingCredentialsOrName()
    {
        await SeedOrganizationAdminTemplateAsync();
        var existing = await CreateUserAsync("existing-owner@example.test", "Existing Display Name");
        var originalHash = await ReadPasswordHashAsync(existing.UserId);

        using var response = await SendMutationAsync(
            _client,
            Request(
                email: existing.Email,
                displayName: "Must Not Replace Existing Name",
                password: existing.Password,
                legalName: "Additional Owner Organization"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        var session = await _client.GetFromJsonAsync<AuthenticatedSessionResponse>("/api/auth/session");
        Assert.Equal(existing.UserId, session!.UserId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var owner = await db.Users.SingleAsync(item => item.Id == existing.UserId);
        Assert.Equal("Existing Display Name", owner.DisplayName);
        Assert.Equal(originalHash, owner.PasswordHash);
        Assert.True(owner.EmailConfirmed);
        Assert.True(await db.OrganizationMemberships.AnyAsync(
            item => item.OrganizationId == created.OrganizationId && item.UserId == existing.UserId));
    }

    [Fact]
    public async Task AnonymousCredentialAndIdentityCreationFailuresAreGenericAndDoNotEnumerateEmail()
    {
        var existing = await CreateUserAsync("known-owner@example.test");
        var incorrectPassword = await SendMutationAsync(
            _client,
            Request(
                email: existing.Email,
                password: "Wrong-Password1!",
                legalName: "Known Owner Organization"));
        var unknownEmailWithInvalidPassword = await SendMutationAsync(
            _client,
            Request(
                email: "unknown-owner@example.test",
                password: "weak",
                legalName: "Unknown Owner Organization"));

        Assert.Equal(HttpStatusCode.BadRequest, incorrectPassword.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownEmailWithInvalidPassword.StatusCode);
        var wrongBody = await incorrectPassword.Content.ReadAsStringAsync();
        var unknownBody = await unknownEmailWithInvalidPassword.Content.ReadAsStringAsync();
        Assert.Equal(wrongBody, unknownBody);
        Assert.DoesNotContain(existing.Email, wrongBody, StringComparison.OrdinalIgnoreCase);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(1, (await db.Users.SingleAsync(item => item.Id == existing.UserId)).AccessFailedCount);
        Assert.False(await db.Users.AnyAsync(item => item.NormalizedEmail == "UNKNOWN-OWNER@EXAMPLE.TEST"));
        Assert.Empty(await db.Organizations.ToListAsync());
    }

    [Fact]
    public async Task RepeatedWrongPasswordsRespectIdentityLockoutAndRemainGeneric()
    {
        var existing = await CreateUserAsync("locked-owner@example.test");
        string? commonError = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var response = await SendMutationAsync(
                _client,
                Request(
                    email: existing.Email,
                    password: "Wrong-Password1!",
                    legalName: "Locked Owner Organization"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = await response.Content.ReadAsStringAsync();
            commonError ??= error;
            Assert.Equal(commonError, error);
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var locked = await db.Users.SingleAsync(item => item.Id == existing.UserId);
        Assert.True(locked.LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AuthenticatedIdentityMustUseCookieAndCanCreateAdditionalOrganizations()
    {
        await SeedOrganizationAdminTemplateAsync();
        var user = await CreateUserAsync("cookie-owner@example.test", "Cookie Owner");
        var originalHash = await ReadPasswordHashAsync(user.UserId);
        await LoginAsync(_client, user.Email, user.Password);

        using var mismatched = await SendMutationAsync(
            _client,
            Request(
                email: "other-owner@example.test",
                displayName: "Other Owner",
                password: "Other-Password1!",
                legalName: "Must Not Be Created"));
        Assert.Equal(HttpStatusCode.BadRequest, mismatched.StatusCode);

        var organizations = new List<Guid>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await SendMutationAsync(
                _client,
                Request(
                    email: null,
                    displayName: null,
                    password: null,
                    legalName: $"Cookie Owner Organization {attempt}"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
            organizations.Add(created.OrganizationId);
        }

        var session = await _client.GetFromJsonAsync<AuthenticatedSessionResponse>("/api/auth/session");
        Assert.Equal(user.UserId, session!.UserId);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var owner = await db.Users.SingleAsync(item => item.Id == user.UserId);
        Assert.Equal("Cookie Owner", owner.DisplayName);
        Assert.Equal(originalHash, owner.PasswordHash);
        Assert.All(organizations, organizationId => Assert.True(
            db.OrganizationMemberships.Any(
                item => item.OrganizationId == organizationId && item.UserId == owner.Id)));
    }

    [Fact]
    public async Task PlatformAdminsAndInactiveIdentitiesAreRejectedWithoutCreatingOrganizations()
    {
        await SeedOrganizationAdminTemplateAsync();
        var platformAdmin = await CreateUserAsync("self-platform-admin@example.test");
        await AssignPlatformAdminRoleAsync(platformAdmin.UserId);
        using var anonymousAdminResponse = await SendMutationAsync(
            _client,
            Request(
                email: platformAdmin.Email,
                password: platformAdmin.Password,
                legalName: "Platform Admin Attempt"));
        Assert.Equal(HttpStatusCode.Conflict, anonymousAdminResponse.StatusCode);
        Assert.Contains("administración de plataforma",
            await anonymousAdminResponse.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);

        var inactive = await CreateUserAsync("inactive-owner@example.test");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var persisted = await db.Users.SingleAsync(item => item.Id == inactive.UserId);
            persisted.Status = NaacUserStatus.Suspended;
            await db.SaveChangesAsync();
        }
        using var inactiveResponse = await SendMutationAsync(
            _client,
            Request(
                email: inactive.Email,
                password: inactive.Password,
                legalName: "Inactive Owner Attempt"));
        Assert.Equal(HttpStatusCode.BadRequest, inactiveResponse.StatusCode);
        using var sessionResponse = await _client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);

        using var authenticatedAdmin = CreateClient(_factory);
        await LoginAsync(authenticatedAdmin, platformAdmin.Email, platformAdmin.Password);
        using var adminResponse = await SendMutationAsync(
            authenticatedAdmin,
            Request(email: null, displayName: null, password: null));
        Assert.Equal(HttpStatusCode.Conflict, adminResponse.StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Empty(await verifyDb.Organizations.ToListAsync());
    }

    [Fact]
    public async Task RegistrationIsAvailableWithoutAnEmailProviderOutsideDevelopment()
    {
        using var factory = new SelfRegistrationApiFactory("Testing");
        await SeedOrganizationAdminTemplateAsync(factory.Services);
        using var client = CreateClient(factory);

        using var response = await SendMutationAsync(
            client,
            Request(email: "testing@example.test", legalName: "Testing Organization"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.False((await db.Users.SingleAsync(item =>
            item.NormalizedEmail == "TESTING@EXAMPLE.TEST")).EmailConfirmed);
        Assert.True(await db.Organizations.AnyAsync(item =>
            item.OrganizationId == created.OrganizationId));
    }

    [Fact]
    public async Task RateLimitRemainsFiveAttemptsPerRemoteIpAndDoesNotTrustForwardedHeaders()
    {
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, RegistrationPath)
            {
                Content = JsonContent.Create(Request(
                    email: $"rate-limit-{attempt}@example.test",
                    taxIdentifier: new string('A', 33)))
            };
            request.Headers.Add("X-Forwarded-For", $"192.0.2.{attempt}");
            var token = await _client.GetFromJsonAsync<AntiforgeryTokenResponse>(
                "/api/auth/antiforgery");
            request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
            using var response = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var limited = await SendMutationAsync(
            _client,
            Request(email: "rate-limit-6@example.test"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task TokenLookupAndAcceptanceRoutesAreNoLongerMapped()
    {
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"{RegistrationPath}/obsolete-token")).StatusCode);
        using var response = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            $"{RegistrationPath}/obsolete-token/accept",
            new { password = "NaacTest-Password1!" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string RegistrationPath => "/api/auth/organization-registrations";

    private static OrganizationSelfRegistrationRequest Request(
        string? email = "owner@example.test",
        string? displayName = "Owner",
        string? password = "NaacTest-Owner1!",
        string legalName = "Owner Foods",
        string? commercialName = null,
        string? taxIdentifier = null,
        string timeZoneId = "America/Bogota") =>
        new(email, displayName, password, legalName, commercialName, taxIdentifier, timeZoneId);

    private async Task<(Guid UserId, string Email, string Password)> CreateUserAsync(
        string email,
        string displayName = "Existing Owner")
    {
        var password = $"NaacTest-{Guid.NewGuid():N}aA1!";
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
        var user = new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            DisplayName = displayName,
            EmailConfirmed = true,
            Status = NaacUserStatus.Active,
            LockoutEnabled = true
        };
        var result = await userManager.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code)));
        return (user.Id, email, password);
    }

    private async Task SeedOrganizationAdminTemplateAsync() =>
        await SeedOrganizationAdminTemplateAsync(_factory.Services);

    private static async Task SeedOrganizationAdminTemplateAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var templateId = Guid.NewGuid();
        db.Permissions.Add(new Permission
        {
            PermissionKey = "roles.manage",
            ModuleCode = "organization",
            Description = "Manage organization roles"
        });
        db.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = templateId,
            Code = "organization-admin",
            Name = "Organization administrator",
            AllowedScopeMask = 14,
            IsReadOnly = true,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
            RoleTemplatePermissions =
            {
                new RoleTemplatePermission
                {
                    RoleTemplateId = templateId,
                    PermissionKey = "roles.manage"
                }
            }
        });
        await db.SaveChangesAsync();
    }

    private async Task AssignPlatformAdminRoleAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var templateId = Guid.NewGuid();
        db.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = templateId,
            Code = "platform-admin",
            Name = "Platform administrator",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        });
        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = userId,
            RoleTemplateId = templateId,
            AssignedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<string?> ReadPasswordHashAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
        return (await userManager.FindByIdAsync(userId.ToString()))!.PasswordHash;
    }

    private static async Task LoginAsync(HttpClient client, string email, string password)
    {
        var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendMutationAsync(
        HttpClient client,
        OrganizationSelfRegistrationRequest request) =>
        await SendMutationAsync(client, HttpMethod.Post, RegistrationPath, request);

    private static async Task<HttpResponseMessage> SendMutationAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body)
    {
        var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        return await client.SendAsync(request);
    }

    private static HttpClient CreateClient(SelfRegistrationApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

    private sealed class SelfRegistrationApiFactory(string environment)
        : WebApplicationFactory<Program>
    {
        private readonly string _databaseName = $"NaacDirectRegistrationApiTests_{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Naac", string.Empty);
            builder.UseSetting("Cors:AngularOrigin", "http://localhost:4200");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Naac"] = string.Empty,
                    ["Cors:AngularOrigin"] = "http://localhost:4200"
                }));
            builder.ConfigureServices(services =>
                services.AddDbContext<NaacDbContext>(options =>
                {
                    options
                        .UseInMemoryDatabase(_databaseName)
                        .ConfigureWarnings(warnings =>
                            warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                }));
        }
    }
}
