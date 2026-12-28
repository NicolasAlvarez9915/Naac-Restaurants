using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authentication;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Api.Tests;

public sealed class OrganizationStaffInvitationEndpointsTests : IAsyncLifetime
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
    public async Task ManagementRequiresOrganizationPermissionAndCreatesHashedInvitation()
    {
        var organization = await CreateOrganizationAsync();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _client.GetAsync(InvitationsPath(organization.OrganizationId))).StatusCode);

        var manager = await CreateUserAsync("staff-manager@example.test");
        await AssignOrganizationMembershipAsync(
            manager.UserId,
            organization.OrganizationId,
            hasMembershipsManage: true);
        var memberWithoutPermission = await CreateUserAsync("staff-reader@example.test");
        await AssignOrganizationMembershipAsync(
            memberWithoutPermission.UserId,
            organization.OrganizationId,
            hasMembershipsManage: false);
        var otherOrganization = await CreateOrganizationAsync();
        var otherManager = await CreateUserAsync("other-staff-manager@example.test");
        await AssignOrganizationMembershipAsync(
            otherManager.UserId,
            otherOrganization.OrganizationId,
            hasMembershipsManage: true);

        using var memberClient = CreateClient(_factory);
        await LoginAsync(memberClient, memberWithoutPermission.Email, memberWithoutPermission.Password);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await memberClient.GetAsync(InvitationsPath(organization.OrganizationId))).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                memberClient,
                HttpMethod.Post,
                InvitationsPath(organization.OrganizationId),
                new OrganizationStaffInvitationRequest("denied@example.test", "Denied"))).StatusCode);
        var deniedInvitationId = Guid.NewGuid();
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                memberClient,
                HttpMethod.Delete,
                $"{InvitationsPath(organization.OrganizationId)}/{deniedInvitationId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                memberClient,
                HttpMethod.Post,
                $"{InvitationsPath(organization.OrganizationId)}/{deniedInvitationId}/resend")).StatusCode);

        using var otherTenantClient = CreateClient(_factory);
        await LoginAsync(otherTenantClient, otherManager.Email, otherManager.Password);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await otherTenantClient.GetAsync(InvitationsPath(organization.OrganizationId))).StatusCode);

        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var path = InvitationsPath(organization.OrganizationId);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                path,
                new OrganizationStaffInvitationRequest("bad-email", "Staff"))).StatusCode);

        var response = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            path,
            new OrganizationStaffInvitationRequest(" Staff.Member@Example.Test ", " Staff Member "));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationCreatedResponse>())!;
        Assert.Equal("Staff.Member@Example.Test", created.Email);
        Assert.Equal("Staff Member", created.DisplayName);
        Assert.Equal("Created", created.Status);
        Assert.Equal(TimeSpan.FromHours(48), created.ExpiresAtUtc - created.CreatedAtUtc);
        Assert.Equal("http://localhost:4200", new Uri(created.AcceptanceUrl).GetLeftPart(UriPartial.Authority));

        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                path,
                new OrganizationStaffInvitationRequest("staff.member@example.test", "Duplicate"))).StatusCode);

        var token = GetToken(created.AcceptanceUrl);
        using var anonymousClient = CreateClient(_factory);
        var previewResponse = await anonymousClient.GetAsync(
            $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = (await previewResponse.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationDetailsResponse>())!;
        Assert.Equal("Staff.Member@Example.Test", preview.Email);
        Assert.Equal("Staff Member", preview.DisplayName);
        Assert.True(preview.IsPending);
        var previewJson = await previewResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TokenHash", previewJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OrganizationId", previewJson, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                "/api/auth/organization-staff-invitations/not-a-token")).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var invitation = await db.OrganizationStaffInvitations.SingleAsync(
            item => item.OrganizationStaffInvitationId == created.InvitationId);
        var tokenHash = SHA256.HashData(WebEncoders.Base64UrlDecode(token));
        Assert.Equal(tokenHash, invitation.TokenHash);
        Assert.Single(await db.OrganizationStaffInvitationTokenLookups
            .Where(item => item.TokenHash.SequenceEqual(tokenHash))
            .ToListAsync());
        Assert.DoesNotContain(await db.Users.ToListAsync(),
            item => item.NormalizedEmail == "STAFF.MEMBER@EXAMPLE.TEST");
        Assert.Empty(await db.OrganizationMemberships
            .Where(item => item.OrganizationId == organization.OrganizationId
                && item.UserId != manager.UserId
                && item.UserId != memberWithoutPermission.UserId)
            .ToListAsync());
        Assert.Empty(await db.MembershipRoleAssignments
            .Where(item => item.Membership.OrganizationId == organization.OrganizationId
                && item.Membership.UserId != manager.UserId
                && item.Membership.UserId != memberWithoutPermission.UserId)
            .ToListAsync());

        var audit = await db.OrganizationAuditEvents
            .Where(item => item.SubjectId == created.InvitationId)
            .SingleAsync();
        Assert.Equal(manager.UserId, audit.ActorUserId);
        Assert.DoesNotContain(token, audit.DetailsJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(created.Email, audit.DetailsJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(created.AcceptanceUrl, audit.DetailsJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(token, System.Text.Json.JsonSerializer.Serialize(
            await managerClient.GetFromJsonAsync<List<OrganizationStaffInvitationListResponse>>(path)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredInvitationIsRevokedBeforeCreationAndResendRevokesOldToken()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreateManagerAsync(organization.OrganizationId);
        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var path = InvitationsPath(organization.OrganizationId);

        var first = await CreateInvitationAsync(
            managerClient,
            organization.OrganizationId,
            "renew@example.test",
            "Renew User");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var invitation = await db.OrganizationStaffInvitations.SingleAsync(
                item => item.OrganizationStaffInvitationId == first.InvitationId);
            invitation.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var renewedResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            path,
            new OrganizationStaffInvitationRequest("RENEW@example.test", "Renewed User"));
        Assert.Equal(HttpStatusCode.Created, renewedResponse.StatusCode);
        var renewed = (await renewedResponse.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationCreatedResponse>())!;
        Assert.Equal("Renewed", renewed.Status);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var invitation = await db.OrganizationStaffInvitations.SingleAsync(
                item => item.OrganizationStaffInvitationId == renewed.InvitationId);
            invitation.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var expired = await db.OrganizationStaffInvitations.SingleAsync(
                item => item.OrganizationStaffInvitationId == first.InvitationId);
            Assert.NotNull(expired.RevokedAtUtc);
        }

        using var anonymousClient = CreateClient(_factory);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(GetToken(first.AcceptanceUrl))}"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                AcceptancePath(GetToken(first.AcceptanceUrl)),
                new OrganizationStaffInvitationAcceptRequest("NaacTest-ExpiredStaff1!"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(GetToken(renewed.AcceptanceUrl))}"))
            .StatusCode);

        var resendResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            $"{path}/{renewed.InvitationId}/resend");
        Assert.Equal(HttpStatusCode.Created, resendResponse.StatusCode);
        var resent = (await resendResponse.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationCreatedResponse>())!;
        Assert.NotEqual(renewed.InvitationId, resent.InvitationId);
        Assert.Equal("Renewed", resent.Status);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(GetToken(renewed.AcceptanceUrl))}"))
            .StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Delete,
                $"{path}/{resent.InvitationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Delete,
                $"{path}/{resent.InvitationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(GetToken(resent.AcceptanceUrl))}"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                AcceptancePath(GetToken(resent.AcceptanceUrl)),
                new OrganizationStaffInvitationAcceptRequest("NaacTest-RevokedStaff1!"))).StatusCode);

        var list = await managerClient.GetFromJsonAsync<List<OrganizationStaffInvitationListResponse>>(path);
        Assert.Equal(3, list!.Count);
        Assert.Equal(
            new[] { "Revoked", "Revoked", "Revoked" },
            list.Select(item => item.Status).OrderBy(status => status).ToArray());
        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        Assert.Equal(6, await verifyDb.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == organization.OrganizationId));
    }

    [Fact]
    public async Task AcceptanceCreatesOnlyAnActiveMembershipAndRequiresMatchingSessionForExistingIdentity()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreateManagerAsync(organization.OrganizationId);
        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var newInvitation = await CreateInvitationAsync(
            managerClient,
            organization.OrganizationId,
            "new.staff@example.test",
            "New Staff");
        var newToken = GetToken(newInvitation.AcceptanceUrl);
        var acceptPath = AcceptancePath(newToken);

        using var anonymousClient = CreateClient(_factory);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest(null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest("NaacTest-NewStaff1!"))).StatusCode);
        var newSession = await anonymousClient.GetFromJsonAsync<AuthenticatedSessionResponse>(
            "/api/auth/session");
        Assert.NotNull(newSession);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(newToken)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest("NaacTest-NewStaff1!"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Post,
                $"{InvitationsPath(organization.OrganizationId)}/{newInvitation.InvitationId}/resend"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendMutationAsync(
                managerClient,
                HttpMethod.Delete,
                $"{InvitationsPath(organization.OrganizationId)}/{newInvitation.InvitationId}"))
            .StatusCode);

        var existing = await CreateUserAsync("existing.staff@example.test");
        var wrongSession = await CreateUserAsync("wrong.staff@example.test");
        var originalPasswordHash = await ReadPasswordHashAsync(existing.UserId);
        var existingInvitation = await CreateInvitationAsync(
            managerClient,
            organization.OrganizationId,
            existing.Email,
            "Existing Staff");
        var existingAcceptPath = AcceptancePath(GetToken(existingInvitation.AcceptanceUrl));

        using var anonymousExistingClient = CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                anonymousExistingClient,
                HttpMethod.Post,
                existingAcceptPath,
                new OrganizationStaffInvitationAcceptRequest("Ignored-Password1!"))).StatusCode);
        using var wrongClient = CreateClient(_factory);
        await LoginAsync(wrongClient, wrongSession.Email, wrongSession.Password);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendMutationAsync(
                wrongClient,
                HttpMethod.Post,
                existingAcceptPath,
                new OrganizationStaffInvitationAcceptRequest("Ignored-Password1!"))).StatusCode);
        using var matchingClient = CreateClient(_factory);
        await LoginAsync(matchingClient, existing.Email, existing.Password);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendMutationAsync(
                matchingClient,
                HttpMethod.Post,
                existingAcceptPath,
                new OrganizationStaffInvitationAcceptRequest("Ignored-Password1!"))).StatusCode);
        Assert.Equal(originalPasswordHash, await ReadPasswordHashAsync(existing.UserId));

        var inactiveInvitation = await CreateInvitationAsync(
            managerClient,
            organization.OrganizationId,
            "inactive-org-staff@example.test",
            "Inactive Org Staff");
        using (var statusScope = _factory.Services.CreateScope())
        {
            var statusDb = statusScope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var persisted = await statusDb.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId);
            persisted.Status = OrganizationStatus.Suspended;
            await statusDb.SaveChangesAsync();
        }
        var inactiveToken = GetToken(inactiveInvitation.AcceptanceUrl);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymousClient.GetAsync(
                $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(inactiveToken)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendMutationAsync(
                anonymousClient,
                HttpMethod.Post,
                AcceptancePath(inactiveToken),
                new OrganizationStaffInvitationAcceptRequest("NaacTest-InactiveOrg1!"))).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var createdIdentity = await verifyDb.Users.SingleAsync(item => item.Id == newSession!.UserId);
        Assert.False(createdIdentity.EmailConfirmed);
        Assert.Equal(NaacUserStatus.Active, createdIdentity.Status);
        Assert.Equal("new.staff@example.test", createdIdentity.Email);
        Assert.Equal("New Staff", createdIdentity.DisplayName);
        var newMembership = await verifyDb.OrganizationMemberships.SingleAsync(
            item => item.UserId == createdIdentity.Id
                && item.OrganizationId == organization.OrganizationId);
        Assert.Equal(OrganizationMembershipStatus.Active, newMembership.Status);
        Assert.Empty(await verifyDb.MembershipRoleAssignments
            .Where(item => item.MembershipId == newMembership.MembershipId)
            .ToListAsync());
        Assert.Single(await verifyDb.OrganizationMemberships
            .Where(item => item.UserId == existing.UserId
                && item.OrganizationId == organization.OrganizationId)
            .ToListAsync());
        Assert.Equal(2, await verifyDb.OrganizationAuditEvents.CountAsync(
            item => item.ActionCode == "organization.staff-invitation.accepted"
                && item.OrganizationId == organization.OrganizationId));
        Assert.Equal(manager.UserId, (await verifyDb.OrganizationAuditEvents
            .Where(item => item.SubjectId == newInvitation.InvitationId
                && item.ActionCode == "organization.staff-invitation.created")
            .SingleAsync()).ActorUserId);
        Assert.Equal(createdIdentity.Id, (await verifyDb.OrganizationStaffInvitations.SingleAsync(
            item => item.OrganizationStaffInvitationId == newInvitation.InvitationId)).AcceptedByUserId);
        Assert.Equal(createdIdentity.Id, (await verifyDb.OrganizationAuditEvents.SingleAsync(
            item => item.SubjectId == newInvitation.InvitationId
                && item.ActionCode == "organization.staff-invitation.accepted")).ActorUserId);
        Assert.Equal(existing.UserId, (await verifyDb.OrganizationAuditEvents.SingleAsync(
            item => item.SubjectId == existingInvitation.InvitationId
                && item.ActionCode == "organization.staff-invitation.accepted")).ActorUserId);
    }

    [Theory]
    [InlineData(OrganizationMembershipStatus.Active)]
    [InlineData(OrganizationMembershipStatus.Suspended)]
    [InlineData(OrganizationMembershipStatus.Revoked)]
    public async Task FreshInvitationOnlyRestoresRevokedMembershipAndRemovesOldRoleGrants(
        OrganizationMembershipStatus status)
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreateManagerAsync(organization.OrganizationId);
        var invitee = await CreateUserAsync($"already-member-{status}@example.test");
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = invitee.UserId,
            OrganizationId = organization.OrganizationId,
            Status = status,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-1),
            UpdatedAtUtc = DateTime.UtcNow.AddDays(-1),
            RevokedAtUtc = status == OrganizationMembershipStatus.Revoked
                ? DateTime.UtcNow.AddHours(-1)
                : null
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            db.OrganizationMemberships.Add(membership);
            Guid? previousRoleId = null;
            if (status == OrganizationMembershipStatus.Revoked)
            {
                previousRoleId = Guid.NewGuid();
                db.OrganizationRoles.Add(new OrganizationRole
                {
                    RoleId = previousRoleId.Value,
                    OrganizationId = organization.OrganizationId,
                    Code = $"revoked-membership-role-{previousRoleId:N}",
                    Name = "Previous staff role",
                    AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                db.MembershipRoleAssignments.Add(new MembershipRoleAssignment
                {
                    AssignmentId = Guid.NewGuid(),
                    MembershipId = membership.MembershipId,
                    OrganizationId = organization.OrganizationId,
                    RoleId = previousRoleId.Value,
                    ScopeType = MembershipRoleScopeType.Organization,
                    AssignedAtUtc = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync();
        }

        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var createResponse = await SendMutationAsync(
            managerClient,
            HttpMethod.Post,
            InvitationsPath(organization.OrganizationId),
            new OrganizationStaffInvitationRequest(invitee.Email, "Existing Member"));
        if (status != OrganizationMembershipStatus.Revoked)
        {
            Assert.Equal(HttpStatusCode.Conflict, createResponse.StatusCode);
            using var unchangedScope = _factory.Services.CreateScope();
            var unchangedDb = unchangedScope.ServiceProvider.GetRequiredService<NaacDbContext>();
            var unchanged = await unchangedDb.OrganizationMemberships.SingleAsync(
                item => item.MembershipId == membership.MembershipId);
            Assert.Equal(status, unchanged.Status);
            Assert.Equal(membership.RevokedAtUtc, unchanged.RevokedAtUtc);
            return;
        }

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var invitation = (await createResponse.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationCreatedResponse>())!;
        var acceptPath = AcceptancePath(GetToken(invitation.AcceptanceUrl));
        using var inviteeClient = CreateClient(_factory);
        await LoginAsync(inviteeClient, invitee.Email, invitee.Password);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendMutationAsync(
                inviteeClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest("Ignored-Password1!"))).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var restored = await verifyDb.OrganizationMemberships.SingleAsync(
            item => item.MembershipId == membership.MembershipId);
        Assert.Equal(OrganizationMembershipStatus.Active, restored.Status);
        Assert.Null(restored.RevokedAtUtc);
        Assert.Empty(await verifyDb.MembershipRoleAssignments
            .Where(item => item.MembershipId == membership.MembershipId)
            .ToListAsync());
        Assert.NotNull((await verifyDb.OrganizationStaffInvitations.SingleAsync(
            item => item.OrganizationStaffInvitationId == invitation.InvitationId)).AcceptedAtUtc);
        Assert.Single(await verifyDb.OrganizationAuditEvents
            .Where(item => item.SubjectId == membership.MembershipId
                && item.ActionCode == "organization.membership.reactivated-by-invitation")
            .ToListAsync());
    }

    [Fact]
    public async Task ConcurrentAcceptanceCanCreateOnlyOneIdentityAndMembership()
    {
        var organization = await CreateOrganizationAsync();
        var manager = await CreateManagerAsync(organization.OrganizationId);
        using var managerClient = CreateClient(_factory);
        await LoginAsync(managerClient, manager.Email, manager.Password);
        var invitation = await CreateInvitationAsync(
            managerClient,
            organization.OrganizationId,
            "race.staff@example.test",
            "Race Staff");
        var acceptPath = AcceptancePath(GetToken(invitation.AcceptanceUrl));

        using var firstClient = CreateClient(_factory);
        using var secondClient = CreateClient(_factory);
        var responses = await Task.WhenAll(
            SendMutationAsync(
                firstClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest("NaacTest-RaceStaff1!")),
            SendMutationAsync(
                secondClient,
                HttpMethod.Post,
                acceptPath,
                new OrganizationStaffInvitationAcceptRequest("NaacTest-RaceStaff1!")));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.All(
            responses.Where(response => response.StatusCode != HttpStatusCode.NoContent),
            response => Assert.Contains(
                response.StatusCode,
                new[] { HttpStatusCode.NotFound, HttpStatusCode.Conflict }));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var invitedUsers = await db.Users
            .Where(item => item.NormalizedEmail == "RACE.STAFF@EXAMPLE.TEST")
            .ToListAsync();
        Assert.Single(invitedUsers);
        Assert.Single(await db.OrganizationMemberships
            .Where(item => item.OrganizationId == organization.OrganizationId
                && item.UserId == invitedUsers[0].Id)
            .ToListAsync());
        Assert.NotNull((await db.OrganizationStaffInvitations.SingleAsync(
            item => item.OrganizationStaffInvitationId == invitation.InvitationId)).AcceptedAtUtc);
        Assert.Single(await db.OrganizationAuditEvents
            .Where(item => item.SubjectId == invitation.InvitationId
                && item.ActionCode == "organization.staff-invitation.accepted")
            .ToListAsync());
    }

    private async Task<Organization> CreateOrganizationAsync()
    {
        var now = DateTime.UtcNow;
        var organization = new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = "Staff invitation organization",
            TimeZoneId = "UTC",
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        return organization;
    }

    private async Task<(Guid UserId, string Email, string Password)> CreateManagerAsync(
        Guid organizationId)
    {
        var manager = await CreateUserAsync($"staff-manager-{Guid.NewGuid():N}@example.test");
        await AssignOrganizationMembershipAsync(
            manager.UserId,
            organizationId,
            hasMembershipsManage: true);
        return manager;
    }

    private async Task AssignOrganizationMembershipAsync(
        Guid userId,
        Guid organizationId,
        bool hasMembershipsManage)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        var permissionKey = hasMembershipsManage ? "memberships.manage" : "restaurants.manage";
        if (!await db.Permissions.AnyAsync(item => item.PermissionKey == permissionKey))
        {
            db.Permissions.Add(new Permission
            {
                PermissionKey = permissionKey,
                ModuleCode = "organization",
                Description = "Organization-scoped test permission"
            });
        }

        var now = DateTime.UtcNow;
        var membershipId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        db.OrganizationRoles.Add(new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = organizationId,
            Code = $"staff-test-role-{roleId:N}",
            Name = "Staff invitation test role",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = permissionKey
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

    private async Task<OrganizationStaffInvitationCreatedResponse> CreateInvitationAsync(
        HttpClient client,
        Guid organizationId,
        string email,
        string displayName)
    {
        var response = await SendMutationAsync(
            client,
            HttpMethod.Post,
            InvitationsPath(organizationId),
            new OrganizationStaffInvitationRequest(email, displayName));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content
            .ReadFromJsonAsync<OrganizationStaffInvitationCreatedResponse>())!;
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
        object? body = null)
    {
        var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        request.Headers.Add("X-XSRF-TOKEN", token!.RequestToken);
        return await client.SendAsync(request);
    }

    private static string InvitationsPath(Guid organizationId) =>
        $"/api/organizations/{organizationId}/staff-invitations";

    private static string AcceptancePath(string token) =>
        $"/api/auth/organization-staff-invitations/{Uri.EscapeDataString(token)}/accept";

    private static string GetToken(string acceptanceUrl) =>
        QueryHelpers.ParseQuery(new Uri(acceptanceUrl).Query)["token"].ToString();
}
