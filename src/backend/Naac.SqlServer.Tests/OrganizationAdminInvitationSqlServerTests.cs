using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Naac.Api.Authentication;
using Naac.Api.Platform;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class OrganizationAdminInvitationSqlServerTests(TenantFixture fixture)
{
    [Fact]
    public async Task TokenLookupSetsTheRlsTenantAndCannotReadOrWriteOtherTenantInvitations()
    {
        var invitation = NewInvitation(fixture.A.OrganizationId, fixture.Administrator.Id);
        var hash = invitation.TokenHash;
        await using (var tenant = fixture.CreateScope(fixture.Administrator.Id, fixture.A.OrganizationId))
        {
            tenant.Db.OrganizationAdminInvitations.Add(invitation);
            tenant.Db.OrganizationAdminInvitationTokenLookups.Add(
                new OrganizationAdminInvitationTokenLookup
                {
                    TokenHash = hash,
                    OrganizationId = fixture.A.OrganizationId,
                    OrganizationAdminInvitationId = invitation.OrganizationAdminInvitationId
                });
            await tenant.Db.SaveChangesAsync();
        }

        await using (var anonymous = fixture.CreateScope())
        {
            var lookup = await anonymous.Db.OrganizationAdminInvitationTokenLookups
                .SingleAsync(item => item.TokenHash.SequenceEqual(hash));
            Assert.Equal(fixture.A.OrganizationId, lookup.OrganizationId);
            Assert.Null(await anonymous.Db.OrganizationAdminInvitations
                .SingleOrDefaultAsync(item =>
                    item.OrganizationId == lookup.OrganizationId
                    && item.OrganizationAdminInvitationId == lookup.OrganizationAdminInvitationId));
        }

        await using (var matchingTenant = fixture.CreateScope(
                         fixture.Administrator.Id,
                         fixture.A.OrganizationId))
        {
            Assert.NotNull(await matchingTenant.Db.OrganizationAdminInvitations.SingleOrDefaultAsync(
                item => item.OrganizationId == fixture.A.OrganizationId
                    && item.OrganizationAdminInvitationId == invitation.OrganizationAdminInvitationId));
        }

        await using (var otherTenant = fixture.CreateScope(
                         fixture.Administrator.Id,
                         fixture.B.OrganizationId))
        {
            Assert.Null(await otherTenant.Db.OrganizationAdminInvitations.SingleOrDefaultAsync(
                item => item.OrganizationId == fixture.A.OrganizationId
                    && item.OrganizationAdminInvitationId == invitation.OrganizationAdminInvitationId));
            var crossTenantInvitation = NewInvitation(
                fixture.A.OrganizationId,
                fixture.Administrator.Id);
            crossTenantInvitation.RevokedAtUtc = DateTime.UtcNow;
            otherTenant.Db.OrganizationAdminInvitations.Add(crossTenantInvitation);
            await RlsAssert.BlockedAsync(() => otherTenant.Db.SaveChangesAsync());

            var predicateCount = await otherTenant.Db.Database.SqlQueryRaw<int>(
                """
                SELECT COUNT(*) AS Value
                FROM sys.security_predicates AS predicate
                JOIN sys.security_policies AS policy ON policy.object_id = predicate.object_id
                WHERE policy.is_enabled = 1
                    AND predicate.target_object_id = OBJECT_ID(N'dbo.OrganizationAdminInvitation')
                    AND (predicate.predicate_type_desc = 'FILTER'
                        OR predicate.operation_desc IN ('AFTER INSERT', 'AFTER UPDATE'))
                """).SingleAsync();
            Assert.Equal(3, predicateCount);
            var lookupPredicateCount = await otherTenant.Db.Database.SqlQueryRaw<int>(
                """
                SELECT COUNT(*) AS Value
                FROM sys.security_predicates AS predicate
                WHERE predicate.target_object_id =
                    OBJECT_ID(N'dbo.OrganizationAdminInvitationTokenLookup')
                """).SingleAsync();
            Assert.Equal(0, lookupPredicateCount);
        }
    }

    [Fact]
    public async Task InvitationAndOpaqueLookupRollbackTogether()
    {
        var organizationId = Guid.NewGuid();
        var tokenHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32));
        var invitation = NewInvitation(
            organizationId,
            fixture.Administrator.Id,
            tokenHash);
        await using (var scope = fixture.CreateScope(
                         fixture.Administrator.Id,
                         organizationId))
        {
            scope.TenantContext.SetValidatedOrganization(organizationId);
            await using var transaction = await scope.Db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable);
            scope.Db.Organizations.Add(new Organization
            {
                OrganizationId = organizationId,
                LegalName = "Rolled back invitation tenant",
                TimeZoneId = "UTC",
                Status = OrganizationStatus.PendingSetup,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            scope.Db.OrganizationAdminInvitations.Add(invitation);
            scope.Db.OrganizationAdminInvitationTokenLookups.Add(
                new OrganizationAdminInvitationTokenLookup
                {
                    TokenHash = tokenHash,
                    OrganizationId = organizationId,
                    OrganizationAdminInvitationId = invitation.OrganizationAdminInvitationId
                });
            await scope.Db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        await using (var verify = fixture.CreateScope())
        {
            Assert.False(await verify.Db.Organizations.AnyAsync(
                item => item.OrganizationId == organizationId));
            Assert.False(await verify.Db.OrganizationAdminInvitationTokenLookups.AnyAsync(
                item => item.TokenHash.SequenceEqual(tokenHash)));
        }
        await using var tenantVerify = fixture.CreateScope(
            fixture.Administrator.Id,
            organizationId);
        Assert.False(await tenantVerify.Db.OrganizationAdminInvitations.AnyAsync(
            item => item.OrganizationId == organizationId));
    }

    [Fact]
    public async Task SqlServerApiAcceptsOwnerInvitationWithAnonymousRlsContext()
    {
        await using var factory = new SqlServerApiFactory(fixture.ConnectionString);
        using var platformClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        await LoginAsPlatformAdministratorAsync(platformClient);
        var organization = await CreatePendingOrganizationAsync(platformClient);
        var invitation = await CreateOwnerInvitationAsync(
            platformClient,
            organization.OrganizationId,
            $"sql-owner-{Guid.NewGuid():N}@example.test",
            "SQL Owner");
        var token = TokenFromUrl(invitation.AcceptanceUrl);

        using var anonymousClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var preview = await anonymousClient.GetFromJsonAsync<OrganizationAdminInvitationDetailsResponse>(
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}");
        Assert.True(preview!.IsValid);

        var acceptResponse = await SendMutationAsync(
            anonymousClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
            new OrganizationAdminInvitationAcceptRequest("NaacTest-SqlOwner1!"));
        Assert.Equal(HttpStatusCode.NoContent, acceptResponse.StatusCode);

        await using var verify = fixture.CreateScope(
            fixture.Administrator.Id,
            organization.OrganizationId);
        var invitationRow = await verify.Db.OrganizationAdminInvitations.SingleAsync(
            item => item.OrganizationId == organization.OrganizationId
                && item.OrganizationAdminInvitationId == invitation.InvitationId);
        Assert.NotNull(invitationRow.AcceptedAtUtc);
        Assert.Equal(OrganizationStatus.Active,
            (await verify.Db.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId)).Status);
        var user = await verify.Db.Users.SingleAsync(
            item => item.NormalizedEmail == preview.Email.ToUpperInvariant());
        var membership = await verify.Db.OrganizationMemberships.SingleAsync(
            item => item.UserId == user.Id
                && item.OrganizationId == organization.OrganizationId);
        var assignment = await verify.Db.MembershipRoleAssignments.SingleAsync(
            item => item.MembershipId == membership.MembershipId);
        Assert.Equal(fixture.WithoutMemberships.Id, assignment.AssignedByUserId);
        Assert.Equal("organization-admin", await verify.Db.OrganizationRoles
            .Where(item => item.RoleId == assignment.RoleId)
            .Select(item => item.Code)
            .SingleAsync());
    }

    [Fact]
    public async Task ConcurrentSqlServerAcceptancesConsumeOneOwnerTokenOnce()
    {
        await using var factory = new SqlServerApiFactory(fixture.ConnectionString);
        using var platformClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        await LoginAsPlatformAdministratorAsync(platformClient);
        var organization = await CreatePendingOrganizationAsync(platformClient);
        var invitation = await CreateOwnerInvitationAsync(
            platformClient,
            organization.OrganizationId,
            $"concurrent-owner-{Guid.NewGuid():N}@example.test",
            "Concurrent Owner");
        var token = TokenFromUrl(invitation.AcceptanceUrl);
        using var firstClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var secondClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var firstRequest = SendMutationAsync(
            firstClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
            new OrganizationAdminInvitationAcceptRequest("NaacTest-Concurrent1!"));
        var secondRequest = SendMutationAsync(
            secondClient,
            HttpMethod.Post,
            $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(token)}/accept",
            new OrganizationAdminInvitationAcceptRequest("NaacTest-Concurrent1!"));
        var responses = await Task.WhenAll(firstRequest, secondRequest);

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        await using var verify = fixture.CreateScope(
            fixture.Administrator.Id,
            organization.OrganizationId);
        Assert.Equal(1, await verify.Db.OrganizationMemberships.CountAsync(
            item => item.OrganizationId == organization.OrganizationId));
        Assert.Equal(1, await verify.Db.MembershipRoleAssignments.CountAsync(
            item => item.OrganizationId == organization.OrganizationId));
        Assert.Equal(1, await verify.Db.OrganizationAdminInvitations.CountAsync(
            item => item.OrganizationId == organization.OrganizationId
                && item.AcceptedAtUtc != null));
    }

    [Theory]
    [InlineData("invitation")]
    [InlineData("membership")]
    [InlineData("role")]
    [InlineData("accepted-audit")]
    public async Task SqlServerAcceptanceFailureLeavesNoPartialTenantOrIdentityState(string stage)
    {
        var interceptor = new FailInvitationStageInterceptor(stage);
        await using var factory = new SqlServerApiFactory(fixture.ConnectionString, interceptor);
        using var platformClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        await LoginAsPlatformAdministratorAsync(platformClient);
        var organization = await CreatePendingOrganizationAsync(platformClient);
        var email = $"rollback-{stage}-{Guid.NewGuid():N}@example.test";

        if (stage == "invitation")
        {
            await Assert.ThrowsAsync<InvitationStageFailureException>(() =>
                SendMutationAsync(
                    platformClient,
                    HttpMethod.Post,
                    $"/api/platform/organizations/{organization.OrganizationId}/owner-invitations",
                    new OrganizationAdminInvitationRequest(email, "Rollback Owner")));
        }
        else
        {
            var invitation = await CreateOwnerInvitationAsync(
                platformClient,
                organization.OrganizationId,
                email,
                "Rollback Owner");
            using var anonymousClient = factory.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
            await Assert.ThrowsAsync<InvitationStageFailureException>(() =>
                SendMutationAsync(
                    anonymousClient,
                    HttpMethod.Post,
                    $"/api/auth/organization-owner-invitations/{Uri.EscapeDataString(TokenFromUrl(invitation.AcceptanceUrl))}/accept",
                    new OrganizationAdminInvitationAcceptRequest("NaacTest-Rollback1!")));
        }

        await using var verify = fixture.CreateScope(
            fixture.Administrator.Id,
            organization.OrganizationId);
        Assert.Equal(OrganizationStatus.PendingSetup,
            (await verify.Db.Organizations.SingleAsync(
                item => item.OrganizationId == organization.OrganizationId)).Status);
        Assert.False(await verify.Db.Users.AnyAsync(
            item => item.NormalizedEmail == email.ToUpperInvariant()));
        Assert.Empty(await verify.Db.OrganizationMemberships
            .Where(item => item.OrganizationId == organization.OrganizationId)
            .ToListAsync());
        Assert.Empty(await verify.Db.OrganizationRoles
            .Where(item => item.OrganizationId == organization.OrganizationId)
            .ToListAsync());
        Assert.Empty(await verify.Db.MembershipRoleAssignments
            .Where(item => item.OrganizationId == organization.OrganizationId)
            .ToListAsync());
        Assert.Empty(await verify.Db.OrganizationAdminInvitations
            .Where(item => item.OrganizationId == organization.OrganizationId
                && item.AcceptedAtUtc != null)
            .ToListAsync());
        Assert.Empty(await verify.Db.OrganizationAuditEvents
            .Where(item => item.OrganizationId == organization.OrganizationId
                && (item.ActionCode == "organization.owner-invitation.accepted"
                    || item.ActionCode == "rbac.bootstrap.organization_admin"))
            .ToListAsync());

        if (stage == "invitation")
        {
            Assert.Empty(await verify.Db.OrganizationAdminInvitations
                .Where(item => item.OrganizationId == organization.OrganizationId)
                .ToListAsync());
            Assert.Empty(await verify.Db.OrganizationAdminInvitationTokenLookups
                .Where(item => item.OrganizationId == organization.OrganizationId)
                .ToListAsync());
        }
    }

    private async Task LoginAsPlatformAdministratorAsync(HttpClient client) =>
        await LoginAsync(client, fixture.WithoutMemberships.Email!, TenantFixture.Password);

    private async Task<PlatformOrganizationResponse> CreatePendingOrganizationAsync(
        HttpClient client)
    {
        var response = await SendMutationAsync(
            client,
            HttpMethod.Post,
            "/api/platform/organizations",
            new PlatformOrganizationRequest(
                $"SQL owner setup {Guid.NewGuid():N}",
                null,
                null,
                "America/Bogota"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlatformOrganizationResponse>())!;
    }

    private async Task<OrganizationAdminInvitationCreatedResponse> CreateOwnerInvitationAsync(
        HttpClient client,
        Guid organizationId,
        string email,
        string displayName)
    {
        var response = await SendMutationAsync(
            client,
            HttpMethod.Post,
            $"/api/platform/organizations/{organizationId}/owner-invitations",
            new OrganizationAdminInvitationRequest(email, displayName));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content
            .ReadFromJsonAsync<OrganizationAdminInvitationCreatedResponse>())!;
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

    private static OrganizationAdminInvitation NewInvitation(
        Guid organizationId,
        Guid createdByUserId,
        byte[]? tokenHash = null)
    {
        var now = DateTime.UtcNow;
        var email = $"owner-{Guid.NewGuid():N}@example.test";
        return new OrganizationAdminInvitation
        {
            OrganizationId = organizationId,
            OrganizationAdminInvitationId = Guid.NewGuid(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Test Owner",
            TokenHash = tokenHash ?? SHA256.HashData(RandomNumberGenerator.GetBytes(32)),
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(48)
        };
    }

    private static string TokenFromUrl(string url) =>
        Uri.UnescapeDataString(new Uri(url).Query["?token=".Length..]);

    private sealed class SqlServerApiFactory(
        string connectionString,
        SaveChangesInterceptor? saveChangesInterceptor = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Naac", connectionString);
            builder.UseSetting("Cors:AngularOrigin", "http://localhost:4200");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Naac"] = connectionString,
                    ["Cors:AngularOrigin"] = "http://localhost:4200"
                }));
            if (saveChangesInterceptor is not null)
            {
                builder.ConfigureServices(services =>
                    services.AddDbContext<NaacDbContext>(options =>
                        options.AddInterceptors(saveChangesInterceptor)));
            }
        }
    }

    private sealed class FailInvitationStageInterceptor(string stage) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var entries = eventData.Context?.ChangeTracker.Entries()
                .Where(entry => entry.State == EntityState.Added)
                .ToArray() ?? [];
            var shouldFail = stage switch
            {
                "invitation" => entries.Any(entry =>
                    entry.Entity is OrganizationAdminInvitation
                        or OrganizationAdminInvitationTokenLookup),
                "membership" => entries.Any(entry =>
                    entry.Entity is OrganizationMembership),
                "role" => entries.Any(entry =>
                    entry.Entity is OrganizationRole or MembershipRoleAssignment),
                "accepted-audit" => entries.Any(entry =>
                    entry.Entity is OrganizationAuditEvent audit
                        && audit.ActionCode == "organization.owner-invitation.accepted"),
                _ => false
            };
            if (shouldFail)
            {
                throw new InvitationStageFailureException(stage);
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class InvitationStageFailureException(string stage)
        : Exception($"The {stage} invitation stage was rejected by the SQL test interceptor.");
}
