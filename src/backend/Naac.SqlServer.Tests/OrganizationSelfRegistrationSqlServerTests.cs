using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Naac.Api.Authentication;
using Naac.Api.Platform;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrganizationSelfRegistrationMigrationTests
{
    [Fact]
    public async Task RemovalMigrationIsReversibleAndLeavesUnrelatedDataUntouched()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var sentinelUser = new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = "migration-sentinel@example.test",
            NormalizedUserName = "MIGRATION-SENTINEL@EXAMPLE.TEST",
            Email = "migration-sentinel@example.test",
            NormalizedEmail = "MIGRATION-SENTINEL@EXAMPLE.TEST",
            DisplayName = "Migration Sentinel",
            Status = NaacUserStatus.Active,
            LockoutEnabled = true
        };
        db.Users.Add(sentinelUser);
        await db.SaveChangesAsync();

        Assert.Equal(0, await RegistrationTableCountAsync(db));
        Assert.Equal(1, await db.Users.CountAsync());

        await migrator.MigrateAsync("20261227222146_NAAC080C1_OrganizationSelfRegistration");
        Assert.Equal(1, await RegistrationTableCountAsync(db));
        Assert.Equal(0, await RegistrationRowCountAsync(db));
        Assert.Equal(13, await RegistrationColumnCountAsync(db));
        Assert.Equal(1, await db.Users.CountAsync(item => item.Id == sentinelUser.Id));

        await migrator.MigrateAsync();
        Assert.Equal(0, await RegistrationTableCountAsync(db));
        Assert.Equal(1, await db.Users.CountAsync(item => item.Id == sentinelUser.Id));
        Assert.True(await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.tables WHERE name = N'Organization'")
            .SingleAsync() > 0);
    }

    private static Task<int> RegistrationTableCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.tables WHERE name = N'OrganizationSelfRegistration'")
            .SingleAsync();

    private static Task<int> RegistrationRowCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM dbo.OrganizationSelfRegistration")
            .SingleAsync();

    private static Task<int> RegistrationColumnCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.OrganizationSelfRegistration')
            """).SingleAsync();
}

[Collection(TenantCollection.Name)]
public sealed class OrganizationSelfRegistrationSqlServerTests(TenantFixture fixture)
{
    [Fact]
    public async Task SqlServerCreatesOwnerAndTenantRowsWithValidatedRlsContext()
    {
        await using var factory = new SqlServerSelfRegistrationApiFactory(fixture.ConnectionString);
        using var client = CreateClient(factory);
        var email = $"sql-owner-{Guid.NewGuid():N}@example.test";
        var legalName = $"SQL Self Registration {Guid.NewGuid():N}";
        using var response = await SendMutationAsync(
            client,
            Registration(email, legalName));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        var session = await client.GetFromJsonAsync<SessionResponse>("/api/auth/session");
        Assert.NotNull(session);
        Assert.Equal(email, session.Email);

        await using (var unscoped = fixture.CreateScope())
        {
            var organization = await unscoped.Db.Organizations.SingleAsync(
                item => item.OrganizationId == created.OrganizationId);
            Assert.Equal(OrganizationStatus.Active, organization.Status);
            Assert.Equal(legalName, organization.LegalName);
            Assert.Empty(await unscoped.Db.OrganizationMemberships
                .Where(item => item.OrganizationId == organization.OrganizationId)
                .ToListAsync());
        }

        await using var tenant = fixture.CreateScope(session!.UserId, created.OrganizationId);
        var membership = await tenant.Db.OrganizationMemberships.SingleAsync(
            item => item.OrganizationId == created.OrganizationId && item.UserId == session.UserId);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        var roleAssignment = await tenant.Db.MembershipRoleAssignments.SingleAsync(
            item => item.MembershipId == membership.MembershipId);
        Assert.Equal(MembershipRoleScopeType.Organization, roleAssignment.ScopeType);
        Assert.Equal("organization-admin", await tenant.Db.OrganizationRoles
            .Where(item => item.RoleId == roleAssignment.RoleId)
            .Select(item => item.Code)
            .SingleAsync());
        Assert.Equal(1, await tenant.Db.OrganizationAuditEvents.CountAsync(
            item => item.OrganizationId == created.OrganizationId
                && item.ActionCode == "organization.self-registered"));
        Assert.False((await tenant.Db.Users.SingleAsync(item => item.Id == session.UserId))
            .EmailConfirmed);
    }

    [Fact]
    public async Task ExistingAnonymousIdentityCanCreateAnotherOrganizationWithoutChangingCredentials()
    {
        await using var factory = new SqlServerSelfRegistrationApiFactory(fixture.ConnectionString);
        using var client = CreateClient(factory);
        var originalHash = fixture.Administrator.PasswordHash;
        var originalName = fixture.Administrator.DisplayName;

        using var response = await SendMutationAsync(
            client,
            Registration(
                fixture.Administrator.Email!,
                $"SQL Additional Organization {Guid.NewGuid():N}",
                TenantFixture.Password,
                "Different Submitted Name"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        var session = await client.GetFromJsonAsync<SessionResponse>("/api/auth/session");
        Assert.Equal(fixture.Administrator.Id, session!.UserId);
        await using var scope = fixture.CreateScope(session.UserId, created.OrganizationId);
        var owner = await scope.Db.Users.SingleAsync(item => item.Id == session.UserId);
        Assert.Equal(originalName, owner.DisplayName);
        Assert.Equal(originalHash, owner.PasswordHash);
        Assert.True(await scope.Db.OrganizationMemberships.AnyAsync(
            item => item.OrganizationId == created.OrganizationId && item.UserId == session.UserId));
    }

    [Fact]
    public async Task AuthenticatedCookieCreatesOrganizationWithoutSelectingOrChangingIdentity()
    {
        await using var factory = new SqlServerSelfRegistrationApiFactory(fixture.ConnectionString);
        using var client = CreateClient(factory);
        await LoginAsync(client, fixture.Administrator.Email!, TenantFixture.Password);
        var legalName = $"SQL Cookie Organization {Guid.NewGuid():N}";
        using var response = await SendMutationAsync(
            client,
            new OrganizationSelfRegistrationRequest(
                null,
                null,
                null,
                legalName,
                null,
                null,
                "America/Bogota"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        var session = await client.GetFromJsonAsync<SessionResponse>("/api/auth/session");
        Assert.Equal(fixture.Administrator.Id, session!.UserId);
        await using var tenant = fixture.CreateScope(session.UserId, created.OrganizationId);
        Assert.True(await tenant.Db.OrganizationMemberships.AnyAsync(
            item => item.OrganizationId == created.OrganizationId
                && item.UserId == fixture.Administrator.Id));
        Assert.Equal(legalName, (await tenant.Db.Organizations.SingleAsync(
            item => item.OrganizationId == created.OrganizationId)).LegalName);
    }

    [Fact]
    public async Task ConcurrentDuplicateAnonymousRequestsCreateOneIdentityAndAllowASeparateAdditionalOrganization()
    {
        await using var factory = new SqlServerSelfRegistrationApiFactory(fixture.ConnectionString);
        var email = $"sql-concurrent-{Guid.NewGuid():N}@example.test";
        var legalName = $"SQL Concurrent Registration {Guid.NewGuid():N}";
        using var firstClient = CreateClient(factory);
        using var secondClient = CreateClient(factory);

        var firstTask = SendMutationAsync(firstClient, Registration(email, legalName));
        var secondTask = SendMutationAsync(secondClient, Registration(email, legalName));
        using var first = await firstTask;
        using var second = await secondTask;
        var responses = new[] { first, second };
        Assert.Single(responses, item => item.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, item => item.StatusCode != HttpStatusCode.Created);

        await using (var scope = fixture.CreateScope())
        {
            Assert.Equal(1, await scope.Db.Users.CountAsync(item =>
                item.NormalizedEmail == email.ToUpperInvariant()));
            Assert.Equal(1, await scope.Db.Organizations.CountAsync(item => item.LegalName == legalName));
        }

        using var retryClient = CreateClient(factory);
        using var retryResponse = await SendMutationAsync(
            retryClient,
            Registration(
                email,
                $"SQL Concurrent Additional Organization {Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, retryResponse.StatusCode);
        var retry = (await retryResponse.Content.ReadFromJsonAsync<OrganizationSelfRegistrationCreatedResponse>())!;
        var retrySession = await retryClient.GetFromJsonAsync<SessionResponse>("/api/auth/session");
        var organizations = await retryClient.GetFromJsonAsync<OrganizationSummaryResponse[]>(
            "/api/auth/organizations");
        Assert.Equal(2, organizations!.Length);
        Assert.Contains(organizations, item => item.OrganizationId == retry.OrganizationId);
        Assert.NotNull(retrySession);
        await using var verify = fixture.CreateScope(retrySession!.UserId, retry.OrganizationId);
        Assert.True(await verify.Db.Organizations.AnyAsync(item =>
            item.OrganizationId == retry.OrganizationId));
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("organization")]
    [InlineData("membership")]
    [InlineData("role")]
    [InlineData("audit")]
    public async Task SqlServerFailuresRollbackEveryDirectRegistrationStage(string stage)
    {
        var interceptor = new FailRegistrationStageInterceptor(stage);
        await using var factory = new SqlServerSelfRegistrationApiFactory(
            fixture.ConnectionString,
            interceptor,
            "Testing");
        using var client = CreateClient(factory);
        var email = $"rollback-{stage}-{Guid.NewGuid():N}@example.test";
        var legalName = $"Rollback SQL Registration {stage} {Guid.NewGuid():N}";

        int platformAuditsBefore;
        int organizationAuditsBefore;
        await using (var before = fixture.CreateScope())
        {
            platformAuditsBefore = await before.Db.PlatformAuditEvents.CountAsync(
                item => item.ActionCode == "platform.organization.self-registered");
            organizationAuditsBefore = await before.Db.OrganizationAuditEvents.CountAsync(
                item => item.ActionCode == "organization.self-registered");
        }

        await Assert.ThrowsAsync<RegistrationStageFailureException>(() =>
            SendMutationAsync(client, Registration(email, legalName)));

        await using var verify = fixture.CreateScope();
        Assert.False(await verify.Db.Users.AnyAsync(
            item => item.NormalizedEmail == email.ToUpperInvariant()));
        Assert.False(await verify.Db.Organizations.AnyAsync(item => item.LegalName == legalName));
        Assert.Equal(platformAuditsBefore, await verify.Db.PlatformAuditEvents.CountAsync(
            item => item.ActionCode == "platform.organization.self-registered"));
        Assert.Equal(organizationAuditsBefore, await verify.Db.OrganizationAuditEvents.CountAsync(
            item => item.ActionCode == "organization.self-registered"));
    }

    private static OrganizationSelfRegistrationRequest Registration(
        string email,
        string legalName,
        string? password = "NaacTest-SqlOwner1!",
        string? displayName = "SQL Owner") =>
        new(email, displayName, password, legalName, null, null, "America/Bogota");

    private static async Task<HttpResponseMessage> SendMutationAsync(
        HttpClient client,
        OrganizationSelfRegistrationRequest request)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/auth/organization-registrations")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);
        return await client.SendAsync(message);
    }

    private static async Task LoginAsync(HttpClient client, string email, string password)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryTokenResponse>(
            "/api/auth/antiforgery");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        message.Headers.Add("X-XSRF-TOKEN", antiforgery!.RequestToken);
        using var response = await client.SendAsync(message);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static HttpClient CreateClient(SqlServerSelfRegistrationApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

    private sealed record SessionResponse(Guid UserId, string Email);

    private sealed class SqlServerSelfRegistrationApiFactory(
        string connectionString,
        SaveChangesInterceptor? saveChangesInterceptor = null,
        string environment = "Development")
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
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

    private sealed class FailRegistrationStageInterceptor(string stage) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var added = eventData.Context?.ChangeTracker.Entries()
                .Where(entry => entry.State == EntityState.Added)
                .Select(entry => entry.Entity)
                .ToArray() ?? [];
            var shouldFail = stage switch
            {
                "identity" => added.Any(entity => entity is NaacUser),
                "organization" => added.Any(entity => entity is Organization),
                "membership" => added.Any(entity => entity is OrganizationMembership),
                "role" => added.Any(entity => entity is OrganizationRole or MembershipRoleAssignment),
                "audit" => added.Any(entity =>
                    entity is OrganizationAuditEvent audit
                    && audit.ActionCode == "organization.self-registered"),
                _ => false
            };
            if (shouldFail)
            {
                throw new RegistrationStageFailureException(stage);
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class RegistrationStageFailureException(string stage)
        : Exception($"Injected direct-registration failure at {stage}.");
}
