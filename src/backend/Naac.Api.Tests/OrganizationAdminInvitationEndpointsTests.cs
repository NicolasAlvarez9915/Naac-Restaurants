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

public sealed class OrganizationAdminInvitationEndpointsTests : IAsyncLifetime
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
    public async Task ManagementRequiresGlobalPermissionAndSupportsRenewalRevocationAndValidation()
    {
        var organization = await CreateOrganizationAsync();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.GetAsync(InvitationsPath(organization.OrganizationId))).StatusCode);

        var manager = await CreatePlatformManagerAsync("platform-owner-invite@example.test");
        var tenantUser = await CreateUserAsync("tenant-owner-invite@example.test");
        await AssignTenantRolesManagerAsync(tenantUser.UserId, organization.OrganizationId);
        using var tenantClient = CreateClient(_factory);
        await LoginAsync(tenantClient, tenantUser.Email, tenantUser.Password);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await tenantClient.GetAsync(InvitationsPath(organization.OrganizationId))).StatusCode);

        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var basePath = InvitationsPath(organization.OrganizationId);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                basePath,
                new OrganizationAdminInvitationRequest("bad-email", "Owner"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                basePath,
                new OrganizationAdminInvitationRequest(manager.Email, "Self"))).StatusCode);

        var platformAdministrator = await CreatePlatformAdministratorAsync(
            "already-global@example.test");
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                basePath,
                new OrganizationAdminInvitationRequest(platformAdministrator.Email, "Platform"))).StatusCode);

        var createResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            basePath,
            new OrganizationAdminInvitationRequest(" Owner@Example.Test ", " First Owner "));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var first = await createResponse.Content
            .ReadFromJsonAsync<OrganizationAdminInvitationCreatedResponse>();
        Assert.NotNull(first);
        Assert.Equal("Owner@Example.Test", first.Email);
        Assert.Equal("First Owner", first.DisplayName);
        Assert.Equal(TimeSpan.FromHours(48), first.ExpiresAtUtc - first.CreatedAtUtc);
        Assert.Equal(
            "http://localhost:4200",
            new Uri(first.AcceptanceUrl).GetLeftPart(UriPartial.Authority));

        var duplicate = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            basePath,
            new OrganizationAdminInvitationRequest("different@example.test", "Different"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var invitation = await db.OrganizationAdminInvitations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId
                    && item.OrganizationAdminInvitationId == first.InvitationId);
            invitation.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var renewResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            basePath,
            new OrganizationAdminInvitationRequest(" New.Owner@Example.Test ", "Second Owner"));
        Assert.Equal(HttpStatusCode.Created, renewResponse.StatusCode);
        var renewed = await renewResponse.Content
            .ReadFromJsonAsync<OrganizationAdminInvitationCreatedResponse>();
        Assert.Equal("Renewed", renewed!.Status);

        var firstToken = GetToken(first.AcceptanceUrl);
        using var anonymousClient = CreateClient(_factory);
        var expiredPreview = await anonymousClient.GetFromJsonAsync<OrganizationAdminInvitationDetailsResponse>(
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(firstToken)}");
        Assert.False(expiredPreview!.IsValid);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(firstToken)}/accept",
                new OrganizationAdminInvitationAcceptRequest("NaacTest-Valid1!"))).StatusCode);

        var list = await managerClient.GetFromJsonAsync<List<OrganizationAdminInvitationListResponse>>(
            basePath);
        Assert.Equal(
            new[] { "Pending", "Revoked" },
            list!.OrderBy(item => item.Status).Select(item => item.Status).ToArray());
        Assert.DoesNotContain("TokenHash", System.Text.Json.JsonSerializer.Serialize(list));

        var revokeResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Delete,
            $"{basePath}/{renewed.InvitationId}",
            new { });
        Assert.Equal(HttpStatusCode.NoContent, revokeResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(GetToken(renewed.AcceptanceUrl))}/accept",
                new OrganizationAdminInvitationAcceptRequest("NaacTest-Valid1!"))).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(4, await verifyDb.PlatformAuditEvents.CountAsync(
            item => item.SubjectType == nameof(OrganizationAdminInvitation)));
        Assert.Equal(4, await verifyDb.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == organization.OrganizationId));
        Assert.Equal(4, await verifyDb.PlatformAuditEvents.CountAsync(
            item => item.SubjectId == first.InvitationId
                || item.SubjectId == renewed.InvitationId));
        Assert.Equal(4, await verifyDb.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == organization.OrganizationId
                && (item.SubjectId == first.InvitationId
                    || item.SubjectId == renewed.InvitationId)));
    }

    [Fact]
    public async Task NewIdentityIsCreatedActivatedAndAssignedOnlyOrganizationAdmin()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreatePlatformManagerAsync("new-owner-inviter@example.test");
        await LoginAsync(_client, manager.Email, manager.Password);
        var invitation = await CreateInvitationAsync(
            _client,
            organization.OrganizationId,
            "new.owner@example.test",
            "New Owner");
        var token = GetToken(invitation.AcceptanceUrl);

        using var anonymousClient = CreateClient(_factory);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                "/api/auth/organization-owner-invitations/not-a-token")).StatusCode);
        var preview = await anonymousClient.GetFromJsonAsync<OrganizationAdminInvitationDetailsResponse>(
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}");
        Assert.Equal("new.owner@example.test", preview!.Email);
        Assert.Equal("New Owner", preview.DisplayName);
        Assert.True(preview.IsValid);

        var missingPassword = await SendMutationAsync(
            anonymousClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
            new OrganizationAdminInvitationAcceptRequest(null));
        Assert.Equal(HttpStatusCode.BadRequest, missingPassword.StatusCode);

        var accepted = await SendMutationAsync(
            anonymousClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
            new OrganizationAdminInvitationAcceptRequest("NaacTest-NewOwner1!"));
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        var session = await anonymousClient.GetFromJsonAsync<AuthenticatedSessionResponse>(
            "/api/auth/session");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var invitedUser = await db.Users.SingleAsync(user =>
            user.NormalizedEmail == "NEW.OWNER@EXAMPLE.TEST");
        Assert.Equal(invitedUser.Id, session!.UserId);
        Assert.False(invitedUser.EmailConfirmed);
        Assert.Equal(NaacUserStatus.Active, invitedUser.Status);
        Assert.Empty(await db.UserPlatformRoleTemplateAssignments
            .Where(item => item.UserId == invitedUser.Id)
            .ToListAsync());
        Assert.Empty(await db.OrganizationMemberships
            .Where(item => item.UserId == invitedUser.Id
                && item.OrganizationId != organization.OrganizationId)
            .ToListAsync());

        var savedOrganization = await db.Organizations.SingleAsync(
            item => item.OrganizationId == organization.OrganizationId);
        Assert.Equal(OrganizationStatus.Active, savedOrganization.Status);
        var membership = await db.OrganizationMemberships.SingleAsync(
            item => item.UserId == invitedUser.Id
                && item.OrganizationId == organization.OrganizationId);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        var assignment = await db.MembershipRoleAssignments.SingleAsync(
            item => item.MembershipId == membership.MembershipId);
        Assert.Equal(MembershipRoleScopeType.Organization, assignment.ScopeType);
        Assert.Equal(manager.UserId, assignment.AssignedByUserId);
        var role = await db.OrganizationRoles.SingleAsync(item => item.RoleId == assignment.RoleId);
        Assert.Equal("organization-admin", role.Code);
        Assert.DoesNotContain(await db.OrganizationRolePermissions
            .Where(item => item.RoleId == role.RoleId)
            .Select(item => item.PermissionKey)
            .ToListAsync(),
            permissionKey => permissionKey.StartsWith("platform.", StringComparison.Ordinal));

        var storedInvitation = await db.OrganizationAdminInvitations.SingleAsync(
            item => item.OrganizationAdminInvitationId == invitation.InvitationId);
        Assert.Equal(
            SHA256.HashData(WebEncoders.Base64UrlDecode(token)),
            storedInvitation.TokenHash);
        Assert.Equal(invitedUser.Id, storedInvitation.AcceptedByUserId);
        Assert.NotNull(storedInvitation.AcceptedAtUtc);
        var lookup = await db.OrganizationAdminInvitationTokenLookups.SingleAsync(
            item => item.TokenHash.SequenceEqual(storedInvitation.TokenHash));
        Assert.Equal(organization.OrganizationId, lookup.OrganizationId);

        var auditDetails = await db.PlatformAuditEvents
            .Where(item => item.SubjectId == invitation.InvitationId)
            .Select(item => item.DetailsJson!)
            .ToListAsync();
        Assert.Equal(2, auditDetails.Count);
        Assert.All(auditDetails, details =>
        {
            Assert.DoesNotContain(token, details, StringComparison.Ordinal);
            Assert.DoesNotContain("NaacTest-NewOwner1!", details, StringComparison.Ordinal);
            Assert.DoesNotContain(invitation.AcceptanceUrl, details, StringComparison.Ordinal);
        });
        Assert.False((await anonymousClient.GetFromJsonAsync<OrganizationAdminInvitationDetailsResponse>(
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}"))!.IsValid);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
                new OrganizationAdminInvitationAcceptRequest("Another-Password1!"))).StatusCode);
    }

    [Fact]
    public async Task ExistingIdentityNeedsMatchingSessionAndKeepsItsPassword()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreatePlatformManagerAsync("existing-owner-inviter@example.test");
        var invited = await CreateUserAsync("existing.owner@example.test");
        var other = await CreateUserAsync("other.session@example.test");
        var originalPasswordHash = await ReadPasswordHashAsync(invited.UserId);
        await LoginAsync(_client, manager.Email, manager.Password);
        var invitation = await CreateInvitationAsync(
            _client,
            organization.OrganizationId,
            invited.Email,
            "Existing Owner");
        var token = GetToken(invitation.AcceptanceUrl);
        var acceptPath =
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept";

        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                _client,
                HttpMethod.Post,
                acceptPath,
                new OrganizationAdminInvitationAcceptRequest("Attempted-New-Password1!"))).StatusCode);

        using var unauthenticated = CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                unauthenticated,
                HttpMethod.Post,
                acceptPath,
                new OrganizationAdminInvitationAcceptRequest("Attempted-New-Password1!"))).StatusCode);

        using var mismatched = CreateClient(_factory);
        await LoginAsync(mismatched, other.Email, other.Password);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                mismatched,
                HttpMethod.Post,
                acceptPath,
                new OrganizationAdminInvitationAcceptRequest("Attempted-New-Password1!"))).StatusCode);

        using var matching = CreateClient(_factory);
        await LoginAsync(matching, invited.Email, invited.Password);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendMutationAsync(
                matching,
                HttpMethod.Post,
                acceptPath,
                new OrganizationAdminInvitationAcceptRequest("Attempted-New-Password1!"))).StatusCode);
        Assert.Equal(originalPasswordHash, await ReadPasswordHashAsync(invited.UserId));

        var userSession = await matching.GetFromJsonAsync<AuthenticatedSessionResponse>(
            "/api/auth/session");
        Assert.Equal(invited.UserId, userSession!.UserId);
    }

    [Fact]
    public async Task ExistingPlatformAdministratorCannotAcceptOwnerInvitation()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreatePlatformManagerAsync("platform-role-inviter@example.test");
        var invited = await CreateUserAsync("future-platform-admin@example.test");
        await LoginAsync(_client, manager.Email, manager.Password);
        var invitation = await CreateInvitationAsync(
            _client,
            organization.OrganizationId,
            invited.Email,
            "Future Platform Administrator");
        await AssignPlatformAdministratorAsync(invited.UserId);
        var originalPasswordHash = await ReadPasswordHashAsync(invited.UserId);

        using var invitedClient = CreateClient(_factory);
        await LoginAsync(invitedClient, invited.Email, invited.Password);
        var response = await SendMutationAsync(
            invitedClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(GetToken(invitation.AcceptanceUrl))}/accept",
            new OrganizationAdminInvitationAcceptRequest("Ignored-Password1!"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(originalPasswordHash, await ReadPasswordHashAsync(invited.UserId));

        using var verifyScope = _factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(OrganizationStatus.PendingSetup,
            (await db.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId)).Status);
        Assert.Null((await db.OrganizationAdminInvitations.SingleAsync(
            item => item.OrganizationAdminInvitationId == invitation.InvitationId)).AcceptedAtUtc);
        Assert.Empty(await db.OrganizationMemberships
            .Where(item => item.OrganizationId == organization.OrganizationId)
            .ToListAsync());
    }

    [Fact]
    public async Task OnlyPendingOrganizationsWithoutAnActiveAdministratorCanBeInvited()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreatePlatformManagerAsync("eligibility-owner-inviter@example.test");
        await LoginAsync(_client, manager.Email, manager.Password);
        var path = InvitationsPath(organization.OrganizationId);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var persisted = await db.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId);
            persisted.Status = OrganizationStatus.Active;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                _client,
                HttpMethod.Post,
                path,
                new OrganizationAdminInvitationRequest("owner@example.test", "Owner"))).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var persisted = await db.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId);
            persisted.Status = OrganizationStatus.PendingSetup;
            await db.SaveChangesAsync();
        }
        var organizationAdmin = await CreateUserAsync("existing-owner-admin@example.test");
        await AssignOrganizationAdminAsync(
            organizationAdmin.UserId,
            organization.OrganizationId);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                _client,
                HttpMethod.Post,
                path,
                new OrganizationAdminInvitationRequest("owner@example.test", "Owner"))).StatusCode);
    }

    private async Task<Organization> CreateOrganizationAsync()
    {
        var organization = new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = "Pending owner invitation",
            TimeZoneId = "UTC",
            Status = OrganizationStatus.PendingSetup,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        return organization;
    }

    private async Task<OrganizationAdminInvitationCreatedResponse> CreateInvitationAsync(
        HttpClient client,
        Guid organizationId,
        string email,
        string displayName)
    {
        var response = await SendMutationAsync(
            client,
            HttpMethod.Post,
            InvitationsPath(organizationId),
            new OrganizationAdminInvitationRequest(email, displayName));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content
            .ReadFromJsonAsync<OrganizationAdminInvitationCreatedResponse>())!;
    }

    private async Task<(Guid UserId, string Email, string Password)> CreatePlatformManagerAsync(
        string email)
    {
        var user = await CreateUserAsync(email);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var roleTemplateId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.Permissions.AddRange(
            new Permission
            {
                PermissionKey = "organizations.manage",
                ModuleCode = "platform",
                Description = "Manage organizations"
            },
            new Permission
            {
                PermissionKey = "roles.manage",
                ModuleCode = "organization",
                Description = "Manage organization roles"
            });
        db.RoleTemplates.AddRange(
            new RoleTemplate
            {
                RoleTemplateId = roleTemplateId,
                Code = $"platform-org-manager-{roleTemplateId:N}",
                Name = "Platform organization manager",
                AllowedScopeMask = 1,
                IsReadOnly = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            },
            new RoleTemplate
            {
                RoleTemplateId = Guid.NewGuid(),
                Code = "organization-admin",
                Name = "Organization administrator",
                AllowedScopeMask = 14,
                IsReadOnly = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                RoleTemplatePermissions =
                {
                    new RoleTemplatePermission
                    {
                        PermissionKey = "roles.manage"
                    }
                }
            });
        db.RoleTemplatePermissions.Add(new RoleTemplatePermission
        {
            RoleTemplateId = roleTemplateId,
            PermissionKey = "organizations.manage"
        });
        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = user.UserId,
            RoleTemplateId = roleTemplateId,
            AssignedAtUtc = now
        });
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<(Guid UserId, string Email, string Password)> CreatePlatformAdministratorAsync(
        string email)
    {
        var user = await CreateUserAsync(email);
        await AssignPlatformAdministratorAsync(user.UserId);
        return user;
    }

    private async Task AssignPlatformAdministratorAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var roleTemplate = await db.RoleTemplates.SingleOrDefaultAsync(
            item => item.Code == "platform-admin");
        if (roleTemplate is null)
        {
            roleTemplate = new RoleTemplate
            {
                RoleTemplateId = Guid.NewGuid(),
                Code = "platform-admin",
                Name = "Platform administrator",
                AllowedScopeMask = 1,
                IsReadOnly = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.RoleTemplates.Add(roleTemplate);
        }
        db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
        {
            UserId = userId,
            RoleTemplateId = roleTemplate.RoleTemplateId,
            AssignedAtUtc = now
        });
        await db.SaveChangesAsync();
    }

    private async Task AssignTenantRolesManagerAsync(Guid userId, Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var membershipId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        db.Permissions.Add(new Permission
        {
            PermissionKey = "orders.create",
            ModuleCode = "organization",
            Description = "Create organization orders"
        });
        db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = organizationId,
            Code = "tenant-order-user",
            Name = "Tenant order user",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = "orders.create"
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

    private async Task AssignOrganizationAdminAsync(Guid userId, Guid organizationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var now = DateTime.UtcNow;
        var membershipId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = organizationId,
            Code = "existing-organization-admin",
            Name = "Existing organization administrator",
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

    private async Task<string?> ReadPasswordHashAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();
        return (await userManager.FindByIdAsync(userId.ToString()))!.PasswordHash;
    }

    private static HttpClient CreateClient(NaacApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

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

    private static string InvitationsPath(Guid organizationId) =>
        $"/api/platform/organizations/{organizationId}/owner-invitations";

    private static string GetToken(string acceptanceUrl) =>
        Uri.UnescapeDataString(
            new Uri(acceptanceUrl).Query["?token=".Length..]);
}
