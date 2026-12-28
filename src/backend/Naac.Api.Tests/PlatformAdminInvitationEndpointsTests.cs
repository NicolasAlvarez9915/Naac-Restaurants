using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authentication;
using Naac.Api.Platform;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class PlatformAdminInvitationEndpointsTests : IAsyncLifetime
{
    private readonly NaacApiFactory _factory = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task InvitationCreatesGlobalAdminAndConsumesTokenOnlyOnce()
    {
        var administrator = await CreateAdministratorAsync("platform-owner@example.test");
        await LoginAsync(_client, administrator.Email, administrator.Password);

        var createResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest(" New.Admin@Example.Test ", "New Admin"));

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        Assert.NotNull(created);
        Assert.Equal("http://localhost:4200/platform/accept-invitation", new Uri(created.AcceptanceUrl).GetLeftPart(UriPartial.Path));

        var invitationToken = Uri.UnescapeDataString(
            new Uri(created.AcceptanceUrl).Query["?token=".Length..]);
        var details = await _client.GetFromJsonAsync<PlatformAdminInvitationDetailsResponse>(
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(invitationToken)}");
        Assert.NotNull(details);
        Assert.Equal("New.Admin@Example.Test", details.Email);
        Assert.Equal("New Admin", details.DisplayName);
        Assert.True(details.IsValid);

        var administratorList = await _client.GetFromJsonAsync<List<PlatformAdministratorResponse>>(
            "/api/platform/administrators");
        Assert.Contains(administratorList!, item => item.UserId == administrator.UserId);
        var invitationList = await _client.GetFromJsonAsync<List<PlatformAdminInvitationListResponse>>(
            "/api/platform/admin-invitations");
        Assert.Equal("Pending", Assert.Single(invitationList!).Status);

        var storedInvitation = await FindInvitationAsync(created.InvitationId);
        Assert.Equal(
            SHA256.HashData(WebEncoders.Base64UrlDecode(invitationToken)),
            storedInvitation.TokenHash);
        Assert.Equal(administrator.UserId, storedInvitation.CreatedByUserId);
        Assert.Equal(TimeSpan.FromHours(48), storedInvitation.ExpiresAtUtc - storedInvitation.CreatedAtUtc);

        var acceptResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(invitationToken)}/accept",
            new PlatformAdminInvitationAcceptRequest("NaacTest-NewAdmin1!"));
        Assert.Equal(HttpStatusCode.NoContent, acceptResponse.StatusCode);
        var effectivePermissions = await _client.GetFromJsonAsync<List<string>>(
            "/api/auth/platform/effective-permissions");
        Assert.Contains("platform.audit.read", effectivePermissions!);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var invitedUser = await db.Users.SingleAsync(user =>
                user.NormalizedEmail == "NEW.ADMIN@EXAMPLE.TEST");
            Assert.Equal(NaacUserStatus.Active, invitedUser.Status);
            Assert.False(invitedUser.EmailConfirmed);
            Assert.Empty(await db.OrganizationMemberships.Where(
                membership => membership.UserId == invitedUser.Id).ToListAsync());
            Assert.Empty(await db.UserPlatformRoleTemplateAssignments
                .Where(assignment => assignment.UserId == invitedUser.Id)
                .Select(assignment => assignment.RoleTemplate.Code)
                .Where(code => code != "platform-admin")
                .ToListAsync());

            var assignment = await db.UserPlatformRoleTemplateAssignments.SingleAsync(
                item => item.UserId == invitedUser.Id);
            Assert.Equal(
                "platform-admin",
                await db.RoleTemplates
                    .Where(template => template.RoleTemplateId == assignment.RoleTemplateId)
                    .Select(template => template.Code)
                    .SingleAsync());
            Assert.Equal(administrator.UserId, assignment.AssignedByUserId);

            var savedInvitation = await db.PlatformAdminInvitations
                .SingleAsync(item => item.PlatformAdminInvitationId == created.InvitationId);
            Assert.NotNull(savedInvitation.AcceptedAtUtc);
            Assert.Equal(invitedUser.Id, savedInvitation.AcceptedByUserId);

            var auditEvents = await db.PlatformAuditEvents
                .Where(item => item.SubjectId == created.InvitationId)
                .ToListAsync();
            Assert.Contains(auditEvents, item =>
                item.ActionCode == "platform.admin-invitation.created"
                && !item.DetailsJson!.Contains(invitationToken, StringComparison.Ordinal));
            Assert.Contains(auditEvents, item =>
                item.ActionCode == "platform.admin-invitation.accepted"
                && !item.DetailsJson!.Contains(invitationToken, StringComparison.Ordinal));
        }

        var secondAcceptance = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(invitationToken)}/accept",
            new PlatformAdminInvitationAcceptRequest("DifferentPassword1!"));
        Assert.Equal(HttpStatusCode.Conflict, secondAcceptance.StatusCode);
    }

    [Fact]
    public async Task ExistingIdentityNeedsMatchingSessionAndDoesNotChangePassword()
    {
        var administrator = await CreateAdministratorAsync("existing-owner@example.test");
        var existing = await CreateUserAsync("existing-invitee@example.test");
        var originalHash = await ReadPasswordHashAsync(existing.UserId);
        await LoginAsync(_client, administrator.Email, administrator.Password);

        var createResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest(existing.Email, "Invitee Name"));
        var created = await createResponse.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var token = Uri.UnescapeDataString(new Uri(created!.AcceptanceUrl).Query["?token=".Length..]);

        using var anonymousClient = CreateClient();
        var unauthorizedAcceptance = await SendMutationAsync(
            anonymousClient,
            HttpMethod.Post,
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(token)}/accept",
            new PlatformAdminInvitationAcceptRequest("AttemptedReplacement1!"));
        Assert.Equal(HttpStatusCode.Forbidden, unauthorizedAcceptance.StatusCode);

        await LoginAsync(anonymousClient, existing.Email, existing.Password);
        var accepted = await SendMutationAsync(
            anonymousClient,
            HttpMethod.Post,
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(token)}/accept",
            new PlatformAdminInvitationAcceptRequest("AttemptedReplacement1!"));
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Equal(originalHash, await ReadPasswordHashAsync(existing.UserId));

        using var verificationClient = CreateClient();
        await LoginAsync(verificationClient, existing.Email, existing.Password);
        var session = await verificationClient.GetFromJsonAsync<AuthenticatedSessionResponse>(
            "/api/auth/session");
        Assert.Equal(existing.UserId, session!.UserId);
    }

    [Fact]
    public async Task PlatformAdministrationRequiresExactPlatformAdminAndProtectsLastActiveAdministrator()
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _client.GetAsync("/api/platform/administrators")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await SendMutationAsync(
                _client,
                HttpMethod.Post,
                "/api/platform/admin-invitations",
                new PlatformAdminInvitationRequest("unauthorized@example.test", "Unauthorized"))).StatusCode);
        var regularUser = await CreateUserAsync("not-platform-admin@example.test");
        await LoginAsync(_client, regularUser.Email, regularUser.Password);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/platform/admin-invitations")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                _client,
                HttpMethod.Post,
                "/api/platform/admin-invitations",
                new PlatformAdminInvitationRequest("forbidden@example.test", "Forbidden"))).StatusCode);

        using var administratorClient = CreateClient();
        var first = await CreateAdministratorAsync("first-platform-admin@example.test");
        var second = await CreateUserAsync("second-platform-admin@example.test");
        await AssignPlatformAdminAsync(second.UserId);
        using var secondAdministratorClient = CreateClient();
        await LoginAsync(administratorClient, first.Email, first.Password);
        await LoginAsync(secondAdministratorClient, second.Email, second.Password);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await SendMutationAsync(
                administratorClient,
                HttpMethod.Post,
                "/api/platform/admin-invitations",
                new PlatformAdminInvitationRequest(first.Email, "Existing Admin"))).StatusCode);

        var revokeFirst = await SendMutationAsync(
            administratorClient,
            HttpMethod.Delete,
            $"/api/platform/administrators/{first.UserId}",
            new { });
        Assert.Equal(HttpStatusCode.NoContent, revokeFirst.StatusCode);
        var revokeLast = await SendMutationAsync(
            secondAdministratorClient,
            HttpMethod.Delete,
            $"/api/platform/administrators/{second.UserId}",
            new { });
        Assert.Equal(HttpStatusCode.Conflict, revokeLast.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.True(await db.Users.AnyAsync(user => user.Id == first.UserId));
        Assert.True(await db.UserPlatformRoleTemplateAssignments.AnyAsync(
            item => item.UserId == second.UserId
                && item.RoleTemplate.Code == "platform-admin"));
    }

    [Fact]
    public async Task ExpiredInvitationIsRevokedBeforeAnotherIsIssued()
    {
        var administrator = await CreateAdministratorAsync("renewal-owner@example.test");
        await LoginAsync(_client, administrator.Email, administrator.Password);
        var firstResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest("renewed@example.test", "Renewed Admin"));
        var first = await firstResponse.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);

        var duplicateResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest("RENEWED@example.test", "Renewed Admin"));
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var invitation = await db.PlatformAdminInvitations
                .SingleAsync(item => item.PlatformAdminInvitationId == first!.InvitationId);
            invitation.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var expiredList = await _client.GetFromJsonAsync<List<PlatformAdminInvitationListResponse>>(
            "/api/platform/admin-invitations");
        Assert.Equal("Expired", Assert.Single(expiredList!).Status);

        var renewalResponse = await SendMutationAsync(
            _client,
            HttpMethod.Post,
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest("RENEWED@example.test", "Renewed Admin"));
        Assert.Equal(HttpStatusCode.Created, renewalResponse.StatusCode);
        var renewal = await renewalResponse.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        Assert.Equal("Renewed", renewal!.Status);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.NotNull((await verifyDb.PlatformAdminInvitations.SingleAsync(
            item => item.PlatformAdminInvitationId == first!.InvitationId)).RevokedAtUtc);
        Assert.Null((await verifyDb.PlatformAdminInvitations.SingleAsync(
            item => item.PlatformAdminInvitationId == renewal.InvitationId)).RevokedAtUtc);
        var listedInvitations = await _client.GetFromJsonAsync<List<PlatformAdminInvitationListResponse>>(
            "/api/platform/admin-invitations");
        Assert.Equal(
            new[] { "Pending", "Revoked" },
            listedInvitations!.OrderBy(item => item.Status).Select(item => item.Status).ToArray());
    }

    private HttpClient CreateClient() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

    private async Task<(Guid UserId, string Email, string Password)> CreateAdministratorAsync(string email)
    {
        var user = await CreateUserAsync(email);
        await AssignPlatformAdminAsync(user.UserId);
        return user;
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

    private async Task AssignPlatformAdminAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var template = await db.RoleTemplates.SingleOrDefaultAsync(
            item => item.Code == "platform-admin");
        if (template is null)
        {
            var now = DateTime.UtcNow;
            template = new RoleTemplate
            {
                RoleTemplateId = Guid.NewGuid(),
                Code = "platform-admin",
                Name = "Platform administrator",
                AllowedScopeMask = 1,
                IsReadOnly = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.RoleTemplates.Add(template);
        }

        if (!await db.Permissions.AnyAsync(item =>
                item.PermissionKey == "platform.audit.read"))
        {
            db.Permissions.Add(new Permission
            {
                PermissionKey = "platform.audit.read",
                ModuleCode = "platform",
                Description = "Read platform audit"
            });
        }

        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = userId,
            RoleTemplateId = template.RoleTemplateId,
            AssignedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task LoginAsync(HttpClient client, string email, string password)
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

    private async Task<PlatformAdminInvitation> FindInvitationAsync(Guid invitationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        return await db.PlatformAdminInvitations.SingleAsync(
            invitation => invitation.PlatformAdminInvitationId == invitationId);
    }

    private async Task<string?> ReadPasswordHashAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
        return (await userManager.FindByIdAsync(userId.ToString()))!.PasswordHash;
    }
}
