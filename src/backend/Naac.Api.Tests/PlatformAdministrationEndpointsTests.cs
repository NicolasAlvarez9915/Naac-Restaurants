using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authentication;
using Naac.Api.Platform;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class PlatformAdministrationEndpointsTests : IAsyncLifetime
{
    private readonly NaacApiFactory _factory = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task EveryPlatformRouteRequiresAuthenticationAndItsPermission()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.GetAsync("/api/platform/cities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.GetAsync("/api/platform/audit-events")).StatusCode);

        var cityId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{cityId}",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{cityId}/status",
            new PlatformCityStatusRequest("Inactive"))).StatusCode);

        var account = await CreateUserAsync("without-platform-permissions@example.test");
        await LoginAsync(account.Email, account.Password);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/platform/cities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/platform/audit-events")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{cityId}",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{cityId}/status",
            new PlatformCityStatusRequest("Inactive"))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await SendMutationAsync(
            HttpMethod.Delete,
            $"/api/platform/cities/{cityId}",
            new { })).StatusCode);
    }

    [Fact]
    public async Task PlatformCityWritesAuditAndStatusChangesPreserveBranchReferences()
    {
        var account = await CreateUserAsync("city-manager@example.test");
        await GrantPlatformPermissionsAsync(
            account.UserId,
            "cities.manage",
            "platform.audit.read");
        await LoginAsync(account.Email, account.Password);

        var createResponse = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest(" CO ", " Meta ", " Villavicencio ", " VLL "));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var createdCity = await createResponse.Content.ReadFromJsonAsync<PlatformCityResponse>();
        Assert.NotNull(createdCity);
        Assert.Equal("CO", createdCity.CountryCode);
        Assert.Equal("Meta", createdCity.DepartmentName);
        Assert.Equal("Villavicencio", createdCity.Name);
        Assert.Equal("VLL", createdCity.OfficialCode);
        Assert.Equal("Active", createdCity.Status);

        var organizationId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var now = DateTime.UtcNow;
            db.AddRange(
                new Organization
                {
                    OrganizationId = organizationId,
                    LegalName = "Reference organization",
                    Status = OrganizationStatus.Active,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new Restaurant
                {
                    RestaurantId = restaurantId,
                    OrganizationId = organizationId,
                    Name = "Reference restaurant",
                    Status = RestaurantStatus.Active,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new Branch
                {
                    BranchId = branchId,
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    CityId = createdCity!.CityId,
                    Name = "Reference branch",
                    Address = "1 Main Street",
                    Status = BranchStatus.Active,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new OrganizationAuditEvent
                {
                    AuditEventId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    ActorUserId = account.UserId,
                    ActionCode = "platform.city.created",
                    SubjectType = "PlatformCity",
                    SubjectId = createdCity.CityId,
                    OccurredAtUtc = now,
                    DetailsJson = null
                });
            await db.SaveChangesAsync();
        }

        var filteredCities = await _client.GetFromJsonAsync<List<PlatformCityResponse>>(
            "/api/platform/cities?countryCode=CO&status=Active&search=villa");
        Assert.Contains(filteredCities!, item => item.CityId == createdCity!.CityId);

        var updateResponse = await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{createdCity!.CityId}",
            new PlatformCityRequest("CO", "Cundinamarca", "Bogota", "BOG"));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updatedCity = await updateResponse.Content.ReadFromJsonAsync<PlatformCityResponse>();
        Assert.Equal("Active", updatedCity!.Status);
        Assert.Equal("Bogota", updatedCity.Name);

        var statusResponse = await SendMutationAsync(
            HttpMethod.Put,
            $"/api/platform/cities/{createdCity.CityId}/status",
            new PlatformCityStatusRequest("Inactive"));
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        var inactiveCity = await statusResponse.Content.ReadFromJsonAsync<PlatformCityResponse>();
        Assert.Equal("Inactive", inactiveCity!.Status);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var branch = await db.Branches.SingleAsync(item => item.BranchId == branchId);
            Assert.Equal(createdCity.CityId, branch.CityId);
            Assert.Equal(
                PlatformCityStatus.Inactive,
                (await db.PlatformCities.SingleAsync(item => item.CityId == branch.CityId)).Status);
        }

        var firstPage = await _client.GetFromJsonAsync<PlatformAuditPageResponse>(
            $"/api/platform/audit-events?subjectType=PlatformCity&subjectId={createdCity.CityId}&page=1&pageSize=2");
        Assert.Equal(3, firstPage!.TotalCount);
        Assert.Equal(2, firstPage.Items.Count);

        var secondPage = await _client.GetFromJsonAsync<PlatformAuditPageResponse>(
            $"/api/platform/audit-events?subjectType=PlatformCity&subjectId={createdCity.CityId}&page=2&pageSize=2");
        Assert.Single(secondPage!.Items);
        Assert.All(firstPage.Items.Concat(secondPage.Items), item =>
        {
            Assert.Equal("PlatformCity", item.SubjectType);
            Assert.Equal(createdCity.CityId, item.SubjectId);
        });

        var statusEvents = await _client.GetFromJsonAsync<PlatformAuditPageResponse>(
            "/api/platform/audit-events?actionCode=platform.city.status-changed");
        var statusEvent = Assert.Single(statusEvents!.Items);
        Assert.Equal(account.UserId, statusEvent.ActorUserId);
        Assert.Equal("PlatformCity", statusEvent.SubjectType);
        Assert.Contains("\"before\"", statusEvent.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("\"after\"", statusEvent.DetailsJson, StringComparison.Ordinal);

        var createEvent = await _client.GetFromJsonAsync<PlatformAuditPageResponse>(
            "/api/platform/audit-events?actionCode=platform.city.created");
        Assert.Equal(1, createEvent!.TotalCount);
        Assert.Contains("Villavicencio", Assert.Single(createEvent.Items).DetailsJson);

        var fromUtc = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"));
        var toUtc = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"));
        var dateFiltered = await _client.GetFromJsonAsync<PlatformAuditPageResponse>(
            $"/api/platform/audit-events?subjectId={createdCity.CityId}&fromUtc={fromUtc}&toUtc={toUtc}");
        Assert.Equal(3, dateFiltered!.TotalCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(
            "/api/platform/audit-events?pageSize=101")).StatusCode);
        var reversedDateFilter = await _client.GetAsync(
            $"/api/platform/audit-events?fromUtc={toUtc}&toUtc={fromUtc}");
        Assert.Equal(HttpStatusCode.BadRequest, reversedDateFilter.StatusCode);
    }

    [Fact]
    public async Task CityInputsAndUniqueNameOrOfficialCodeCollisionsReturnClientErrors()
    {
        var account = await CreateUserAsync("city-validator@example.test");
        await GrantPlatformPermissionsAsync(account.UserId, "cities.manage");
        await LoginAsync(account.Email, account.Password);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/platform/audit-events")).StatusCode);

        var first = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", "VLL"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var duplicateName = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Villavicencio", "OTHER"));
        Assert.Equal(HttpStatusCode.Conflict, duplicateName.StatusCode);

        var duplicateCode = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Cundinamarca", "Bogota", "VLL"));
        Assert.Equal(HttpStatusCode.Conflict, duplicateCode.StatusCode);

        var sameOfficialCodeInAnotherCountry = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("US", "Texas", "Austin", "VLL"));
        Assert.Equal(HttpStatusCode.Created, sameOfficialCodeInAnotherCountry.StatusCode);

        var invalidCountry = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("co", "Meta", "Riohacha", null));
        Assert.Equal(HttpStatusCode.BadRequest, invalidCountry.StatusCode);

        var invalidCode = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Riohacha", "CIUDAD-1234567"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidCode.StatusCode);

        var nonAsciiCode = await SendMutationAsync(
            HttpMethod.Post,
            "/api/platform/cities",
            new PlatformCityRequest("CO", "Meta", "Riohacha", "BOGOTÁ"));
        Assert.Equal(HttpStatusCode.BadRequest, nonAsciiCode.StatusCode);

        var invalidSearch = await _client.GetAsync(
            $"/api/platform/cities?search={new string('x', 121)}");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSearch.StatusCode);
    }

    [Fact]
    public async Task AuditReadPermissionDoesNotGrantCityManagement()
    {
        var account = await CreateUserAsync("platform-auditor@example.test");
        await GrantPlatformPermissionsAsync(account.UserId, "platform.audit.read");
        await LoginAsync(account.Email, account.Password);

        var auditResponse = await _client.GetAsync("/api/platform/audit-events");
        var auditPage = await auditResponse.Content.ReadFromJsonAsync<PlatformAuditPageResponse>();

        Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
        Assert.Empty(auditPage!.Items);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/platform/cities")).StatusCode);
    }

    [Fact]
    public async Task PlatformCityAndAuditEventAreNotPersistedWhenAuditSaveFails()
    {
        await using var factory = new NaacApiFactory(new FailPlatformAuditWriteInterceptor());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        const string email = "audit-write-failure@example.test";
        const string password = "NaacTest-PlatformAudit1!";
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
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
            Assert.True(result.Succeeded);

            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var now = DateTime.UtcNow;
            var templateId = Guid.NewGuid();
            db.RoleTemplates.Add(new RoleTemplate
            {
                RoleTemplateId = templateId,
                Code = $"platform-test-{templateId:N}",
                Name = "City manager",
                AllowedScopeMask = 1,
                IsReadOnly = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            db.Permissions.Add(new Permission
            {
                PermissionKey = "cities.manage",
                ModuleCode = "platform",
                Description = "Manage cities"
            });
            db.RoleTemplatePermissions.Add(new RoleTemplatePermission
            {
                RoleTemplateId = templateId,
                PermissionKey = "cities.manage"
            });
            db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
            {
                UserId = user.Id,
                RoleTemplateId = templateId,
                AssignedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        var antiforgery = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        loginRequest.Headers.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(loginRequest)).StatusCode);

        var requestToken = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/platform/cities")
        {
            Content = JsonContent.Create(new PlatformCityRequest("CO", "Meta", "Villavicencio", null))
        };
        createRequest.Headers.Add("X-XSRF-TOKEN", requestToken!.RequestToken);
        await Assert.ThrowsAsync<PlatformAuditWriteException>(() => client.SendAsync(createRequest));

        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Empty(await verificationDb.PlatformCities.ToListAsync());
        Assert.Empty(await verificationDb.PlatformAuditEvents.ToListAsync());
    }

    private async Task<(Guid UserId, string Email, string Password)> CreateUserAsync(string email)
    {
        var password = $"NaacTest-{Guid.NewGuid():N}aA1!";
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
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
        return (user.Id, email, password);
    }

    private async Task GrantPlatformPermissionsAsync(Guid userId, params string[] permissionKeys)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var templateId = Guid.NewGuid();
        db.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = templateId,
            Code = $"platform-test-{templateId:N}",
            Name = "Platform test",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        foreach (var permissionKey in permissionKeys)
        {
            db.Permissions.Add(new Permission
            {
                PermissionKey = permissionKey,
                ModuleCode = "platform",
                Description = permissionKey
            });
            db.RoleTemplatePermissions.Add(new RoleTemplatePermission
            {
                RoleTemplateId = templateId,
                PermissionKey = permissionKey
            });
        }
        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = userId,
            RoleTemplateId = templateId,
            AssignedAtUtc = now
        });
        await db.SaveChangesAsync();
    }

    private async Task LoginAsync(string email, string password)
    {
        var token = await _client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendMutationAsync(
        HttpMethod method,
        string path,
        object body)
    {
        var token = await _client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        return await _client.SendAsync(request);
    }

    private sealed class FailPlatformAuditWriteInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker
                .Entries<PlatformAuditEvent>()
                .Any(entry => entry.State == EntityState.Added) == true)
            {
                throw new PlatformAuditWriteException();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class PlatformAuditWriteException : Exception
    {
    }
}
