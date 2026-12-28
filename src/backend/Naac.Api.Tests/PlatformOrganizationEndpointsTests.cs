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

public sealed class PlatformOrganizationEndpointsTests : IAsyncLifetime
{
    private readonly NaacApiFactory _factory = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = CreateClient(_factory);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task OrganizationRoutesRequireGlobalOrganizationsManagePermission()
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _client.GetAsync("/api/platform/organizations")).StatusCode);

        var tenantManager = await CreateUserAsync("tenant-role@example.test");
        var organizationId = Guid.NewGuid();
        await AssignTenantRolesManageAsync(tenantManager.UserId, organizationId);
        using var tenantClient = CreateClient(_factory);
        await LoginAsync(tenantClient, tenantManager.Email, tenantManager.Password);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await tenantClient.GetAsync("/api/platform/organizations")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await tenantClient.GetAsync($"/api/platform/organizations/{organizationId}")).StatusCode);

        var platformManager = await CreatePlatformManagerAsync("global-org-manager@example.test");
        using var platformClient = CreateClient(_factory);
        await LoginAsync(platformClient, platformManager.Email, platformManager.Password);
        Assert.Equal(
            HttpStatusCode.OK,
            (await platformClient.GetAsync("/api/platform/organizations")).StatusCode);
    }

    [Fact]
    public async Task CreationIsPendingSetupAndDoesNotProvisionTenantResources()
    {
        var platformManager = await CreatePlatformManagerAsync("create-org@example.test");
        await LoginAsync(_client, platformManager.Email, platformManager.Password);
        var payload = new PlatformOrganizationRequest(
            "  Example Legal  ",
            "  Example Brand ",
            " nit-123 ",
            "America/Bogota");

        var createdResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/organizations",
            payload);

        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<PlatformOrganizationResponse>();
        Assert.NotNull(created);
        Assert.Equal(
            $"/api/platform/organizations/{created.OrganizationId}",
            createdResponse.Headers.Location!.ToString());
        Assert.Equal("Example Legal", created.LegalName);
        Assert.Equal("Example Brand", created.CommercialName);
        Assert.Equal("NIT-123", created.TaxIdentifier);
        Assert.Equal("PendingSetup", created.Status);
        Assert.Equal(platformManager.UserId, (await FindPlatformAuditAsync(created.OrganizationId)).ActorUserId);

        var detail = await _client.GetFromJsonAsync<PlatformOrganizationResponse>(
            $"/api/platform/organizations/{created.OrganizationId}");
        Assert.Equal(created, detail);
        var list = await _client.GetFromJsonAsync<List<PlatformOrganizationSummaryResponse>>(
            "/api/platform/organizations");
        Assert.Contains(list!, item => item.OrganizationId == created.OrganizationId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.OrganizationMemberships.ToListAsync());
        Assert.Empty(await db.Restaurants.ToListAsync());
        Assert.Empty(await db.Branches.ToListAsync());
        var organizationAudit = await db.OrganizationAuditEvents.SingleAsync();
        Assert.Equal(created.OrganizationId, organizationAudit.OrganizationId);
        Assert.DoesNotContain("NIT-123", organizationAudit.DetailsJson!);

        var duplicateNamesAndTax = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/organizations",
            payload);
        Assert.Equal(HttpStatusCode.Created, duplicateNamesAndTax.StatusCode);
    }

    [Fact]
    public async Task SettingsAreValidatedNormalizedAndAuditedWithoutTaxIdentifierValues()
    {
        var platformManager = await CreatePlatformManagerAsync("edit-org@example.test");
        await LoginAsync(_client, platformManager.Email, platformManager.Password);
        var invalidRequests = new[]
        {
            new PlatformOrganizationRequest(" ", null, null, "America/Bogota"),
            new PlatformOrganizationRequest(new string('x', 201), null, null, "America/Bogota"),
            new PlatformOrganizationRequest("Legal", new string('x', 201), null, "America/Bogota"),
            new PlatformOrganizationRequest("Legal", null, new string('x', 33), "America/Bogota"),
            new PlatformOrganizationRequest("Legal", null, null, "Not/A_Time_Zone"),
            new PlatformOrganizationRequest("Legal", null, null, new string('x', 65))
        };
        foreach (var invalid in invalidRequests)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await SendMutationAsync(
                    _client,
                    HttpMethod.Post,
                    "/api/platform/organizations",
                    invalid)).StatusCode);
        }

        var created = await CreateOrganizationAsync();
        var updatedResponse = await SendMutationAsync(
            _client,
            HttpMethod.Put,
            $"/api/platform/organizations/{created.OrganizationId}/settings",
            new PlatformOrganizationRequest(
                "Updated Legal",
                "Updated Brand",
                " new-tax-99 ",
                "America/New_York"));

        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = await updatedResponse.Content.ReadFromJsonAsync<PlatformOrganizationResponse>();
        Assert.Equal("NEW-TAX-99", updated!.TaxIdentifier);
        Assert.Equal("America/New_York", updated.TimeZoneId);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendMutationAsync(
                _client,
                HttpMethod.Put,
                $"/api/platform/organizations/{Guid.NewGuid()}/settings",
                new PlatformOrganizationRequest("Legal", null, null, "UTC"))).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var events = await db.PlatformAuditEvents
            .Where(item => item.SubjectId == created.OrganizationId)
            .ToListAsync();
        Assert.Contains(events, item => item.ActionCode == "platform.organization.created");
        var settingsEvent = Assert.Single(events, item =>
            item.ActionCode == "platform.organization.settings.updated");
        Assert.Contains("\"taxIdentifierChanged\":true", settingsEvent.DetailsJson);
        Assert.DoesNotContain("NIT-123", settingsEvent.DetailsJson!);
        Assert.DoesNotContain("NEW-TAX-99", settingsEvent.DetailsJson!);
    }

    [Fact]
    public async Task StatusTransitionsRequireActiveOrganizationAdministratorAndAreIdempotent()
    {
        var platformManager = await CreatePlatformManagerAsync("status-org@example.test");
        await LoginAsync(_client, platformManager.Email, platformManager.Password);
        var created = await CreateOrganizationAsync();

        Assert.Equal(HttpStatusCode.BadRequest,
            (await ChangeStatusAsync(created.OrganizationId, "1")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await ChangeStatusAsync(created.OrganizationId, "Active")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await ChangeStatusAsync(created.OrganizationId, "Suspended")).StatusCode);

        var orgAdmin = await CreateUserAsync("organization-admin@example.test");
        await AssignOrganizationAdminAsync(orgAdmin.UserId, created.OrganizationId);
        Assert.Equal(HttpStatusCode.OK,
            (await ChangeStatusAsync(created.OrganizationId, "Active")).StatusCode);
        var auditCountAfterActivation = await CountOrganizationAuditsAsync(created.OrganizationId);
        Assert.Equal(HttpStatusCode.OK,
            (await ChangeStatusAsync(created.OrganizationId, "Active")).StatusCode);
        Assert.Equal(auditCountAfterActivation, await CountOrganizationAuditsAsync(created.OrganizationId));

        Assert.Equal(HttpStatusCode.OK,
            (await ChangeStatusAsync(created.OrganizationId, "Suspended")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await ChangeStatusAsync(created.OrganizationId, "Active")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await ChangeStatusAsync(created.OrganizationId, "PendingSetup")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await ChangeStatusAsync(created.OrganizationId, "Closed")).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var organization = await db.Organizations.SingleAsync(
            item => item.OrganizationId == created.OrganizationId);
        Assert.Equal(OrganizationStatus.Active, organization.Status);
        Assert.Equal(4, await db.PlatformAuditEvents.CountAsync(
            item => item.SubjectId == created.OrganizationId));
        Assert.Equal(4, await db.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == created.OrganizationId));
    }

    [Fact]
    public async Task ConcurrentOrganizationUpdateReturnsConflictWithoutWritingAudit()
    {
        await using var factory = new NaacApiFactory(new FailOrganizationUpdateInterceptor());
        using var client = CreateClient(factory);
        var platformManager = await CreatePlatformManagerAsync(factory, "concurrent-org@example.test");
        await LoginAsync(client, platformManager.Email, platformManager.Password);
        var organization = new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = "Before conflict",
            TimeZoneId = "UTC",
            Status = OrganizationStatus.PendingSetup,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            db.Organizations.Add(organization);
            await db.SaveChangesAsync();
        }

        var response = await SendMutationAsync(
            client,
            HttpMethod.Put,
            $"/api/platform/organizations/{organization.OrganizationId}/settings",
            new PlatformOrganizationRequest("After conflict", null, null, "UTC"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal("Before conflict", (await verifyDb.Organizations.SingleAsync()).LegalName);
        Assert.Empty(await verifyDb.PlatformAuditEvents.ToListAsync());
        Assert.Empty(await verifyDb.OrganizationAuditEvents.ToListAsync());
    }

    [Fact]
    public async Task ClosedOrganizationsCannotBeEditedOrTransitioned()
    {
        var platformManager = await CreatePlatformManagerAsync("closed-org@example.test");
        await LoginAsync(_client, platformManager.Email, platformManager.Password);
        var closedOrganization = new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = "Closed Organization",
            TimeZoneId = "UTC",
            Status = OrganizationStatus.Closed,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            db.Organizations.Add(closedOrganization);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                _client,
                HttpMethod.Put,
                $"/api/platform/organizations/{closedOrganization.OrganizationId}/settings",
                new PlatformOrganizationRequest("Changed", null, null, "UTC"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await ChangeStatusAsync(closedOrganization.OrganizationId, "Closed")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await ChangeStatusAsync(closedOrganization.OrganizationId, "Active")).StatusCode);
    }

    [Fact]
    public async Task CreationPersistsNoOrganizationWhenEitherAuditWriteFails()
    {
        await using var factory = new NaacApiFactory(new FailOrganizationAuditWriteInterceptor());
        using var client = CreateClient(factory);
        var platformManager = await CreatePlatformManagerAsync(
            factory,
            "audit-failure-org@example.test");
        await LoginAsync(client, platformManager.Email, platformManager.Password);

        await Assert.ThrowsAsync<OrganizationAuditWriteException>(() =>
            SendMutationAsync(
                client,
                HttpMethod.Post,
                "/api/platform/organizations",
                new PlatformOrganizationRequest(
                    "Atomic Organization",
                    null,
                    "TAX-123",
                    "America/Bogota")));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Empty(await db.Organizations.ToListAsync());
        Assert.Empty(await db.PlatformAuditEvents.ToListAsync());
        Assert.Empty(await db.OrganizationAuditEvents.ToListAsync());
    }

    private async Task<PlatformOrganizationResponse> CreateOrganizationAsync() =>
        await CreateOrganizationAsync(_client, "Pending Organization");

    private static async Task<PlatformOrganizationResponse> CreateOrganizationAsync(
        HttpClient client,
        string legalName)
    {
        var response = await SendMutationAsync(
            client,
            HttpMethod.Post,
            "/api/platform/organizations",
            new PlatformOrganizationRequest(legalName, null, null, "America/Bogota"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlatformOrganizationResponse>())!;
    }

    private async Task<HttpResponseMessage> ChangeStatusAsync(Guid organizationId, string status) =>
        await SendMutationAsync(
            _client,
            HttpMethod.Put,
            $"/api/platform/organizations/{organizationId}/status",
            new PlatformOrganizationStatusRequest(status));

    private async Task<int> CountOrganizationAuditsAsync(Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        return await db.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == organizationId);
    }

    private async Task<PlatformAuditEvent> FindPlatformAuditAsync(Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        return await db.PlatformAuditEvents.SingleAsync(
            item => item.SubjectId == organizationId
                && item.ActionCode == "platform.organization.created");
    }

    private static HttpClient CreateClient(NaacApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

    private async Task<(Guid UserId, string Email, string Password)> CreatePlatformManagerAsync(
        string email) =>
        await CreatePlatformManagerAsync(_factory, email);

    private static async Task<(Guid UserId, string Email, string Password)> CreatePlatformManagerAsync(
        NaacApiFactory factory,
        string email)
    {
        var account = await CreateUserAsync(factory, email);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var roleTemplateId = Guid.NewGuid();
        db.Permissions.Add(new Permission
        {
            PermissionKey = "organizations.manage",
            ModuleCode = "platform",
            Description = "Manage organizations"
        });
        db.RoleTemplates.Add(new RoleTemplate
        {
            RoleTemplateId = roleTemplateId,
            Code = $"platform-org-manager-{roleTemplateId:N}",
            Name = "Platform organization manager",
            AllowedScopeMask = 1,
            IsReadOnly = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.RoleTemplatePermissions.Add(new RoleTemplatePermission
        {
            RoleTemplateId = roleTemplateId,
            PermissionKey = "organizations.manage"
        });
        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = account.UserId,
            RoleTemplateId = roleTemplateId,
            AssignedAtUtc = now
        });
        await db.SaveChangesAsync();
        return account;
    }

    private async Task<(Guid UserId, string Email, string Password)> CreateUserAsync(string email) =>
        await CreateUserAsync(_factory, email);

    private static async Task<(Guid UserId, string Email, string Password)> CreateUserAsync(
        NaacApiFactory factory,
        string email)
    {
        var password = $"NaacTest-{Guid.NewGuid():N}aA1!";
        using var scope = factory.Services.CreateScope();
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

    private async Task AssignTenantRolesManageAsync(Guid userId, Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var roleId = Guid.NewGuid();
        db.Organizations.Add(new Organization
        {
            OrganizationId = organizationId,
            LegalName = "Tenant role organization",
            TimeZoneId = "UTC",
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.Permissions.Add(new Permission
        {
            PermissionKey = "roles.manage",
            ModuleCode = "organization",
            Description = "Manage organization roles"
        });
        db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = organizationId,
            Code = "org-manager",
            Name = "Organization manager",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = "roles.manage"
        });
        db.OrganizationMemberships.Add(new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        await db.SaveChangesAsync();
    }

    private async Task AssignOrganizationAdminAsync(Guid userId, Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var roleId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        if (!await db.Permissions.AnyAsync(item => item.PermissionKey == "roles.manage"))
        {
            db.Permissions.Add(new Permission
            {
                PermissionKey = "roles.manage",
                ModuleCode = "organization",
                Description = "Manage organization roles"
            });
        }
        db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = organizationId,
            Code = "org-admin-test",
            Name = "Organization admin",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = "roles.manage"
        });
        db.OrganizationMemberships.Add(new OrganizationMembership
        {
            MembershipId = membershipId,
            UserId = userId,
            OrganizationId = organizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.MembershipRoleAssignments.Add(new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = membershipId,
            OrganizationId = organizationId,
            RoleId = roleId,
            ScopeType = MembershipRoleScopeType.Organization,
            AssignedAtUtc = now
        });
        await db.SaveChangesAsync();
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
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request)).StatusCode);
    }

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

    private sealed class FailOrganizationAuditWriteInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var addedAudit = eventData.Context?.ChangeTracker.Entries()
                .Any(entry => entry.State == EntityState.Added
                    && entry.Entity is OrganizationAuditEvent or PlatformAuditEvent) == true;
            if (addedAudit)
            {
                throw new OrganizationAuditWriteException();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class FailOrganizationUpdateInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<Organization>()
                    .Any(entry => entry.State == EntityState.Modified) == true)
            {
                throw new DbUpdateConcurrencyException(
                    "The test interceptor simulated a concurrent organization update.");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class OrganizationAuditWriteException()
        : Exception("The test interceptor rejected organization audit writes.");
}
