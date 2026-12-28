using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Naac.Api.Authentication;
using Naac.Api.Authorization;
using Naac.Api.Platform;
using Naac.Api.Rbac;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Naac.SqlServer.Tests;

/// <summary>Exercises the real API pipeline and registration against a database with RLS enabled.</summary>
[Collection(TenantCollection.Name)]
public sealed class TenantApiTests(TenantFixture fixture) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task SelectorAndTenantRoutesOnlyReturnAuthorizedOrganizations()
    {
        using var anonymous = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Roles(fixture.A))).StatusCode);

        using var administrator = await LoginAsync(fixture.Administrator);
        Assert.Equal(
            [fixture.A.OrganizationId, fixture.B.OrganizationId],
            await GetOrganizationsAsync(administrator));

        using var member = await LoginAsync(fixture.MemberOfB);
        Assert.Equal([fixture.B.OrganizationId], await GetOrganizationsAsync(member));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Roles(fixture.A))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Permissions(fixture.A))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(Permissions(fixture.B))).StatusCode);

        using var suspended = await LoginAsync(fixture.SuspendedInA);
        Assert.Empty(await GetOrganizationsAsync(suspended));
        Assert.Equal(HttpStatusCode.Forbidden, (await suspended.GetAsync(Permissions(fixture.A))).StatusCode);
    }

    [Fact]
    public async Task AlternatingAndConcurrentRequestsKeepTheirOwnTenant()
    {
        using var client = await LoginAsync(fixture.Administrator);
        for (var iteration = 0; iteration < 10; iteration++)
        {
            await AssertTenantAsync(client, fixture.A);
            await AssertTenantAsync(client, fixture.B);
            Assert.Equal(2, (await GetOrganizationsAsync(client)).Length);
            await AssertTenantAsync(client, fixture.A);
        }

        await Task.WhenAll(Enumerable.Range(0, 40).Select(index =>
            AssertTenantAsync(client, index % 2 == 0 ? fixture.A : fixture.B)));
    }

    [Fact]
    public async Task RoleAdministrationWorksWithRowLevelSecurity()
    {
        using var client = await LoginAsync(fixture.Administrator);
        var organization = $"/api/organizations/{fixture.B.OrganizationId}";
        var context = await client.GetFromJsonAsync<RoleAdminContextResponse>($"{organization}/role-admin-context");
        Assert.Equal(2, context!.Memberships.Count);
        Assert.Equal(fixture.B.BranchId, Assert.Single(context.Branches).BranchId);

        var created = await client.PostAsJsonAsync(
            $"{organization}/roles",
            new CreateOrganizationRoleRequest("cashier-test", "Cashier", null, 8, ["orders.create"]));
        var role = await ReadAsync<OrganizationRoleResponse>(created);
        var updated = await client.PutAsJsonAsync(
            $"{organization}/roles/{role.RoleId}",
            new UpdateOrganizationRoleRequest("cashier-test", "Cashier", null, 8, ["orders.create", "orders.read"]));
        Assert.Equal(2, (await ReadAsync<OrganizationRoleResponse>(updated)).PermissionKeys.Count());

        var assignments = $"{organization}/memberships/{fixture.B.OtherMembershipId}/role-assignments";
        var granted = await ReadAsync<MembershipRoleAssignmentResponse>(await client.PostAsJsonAsync(
            assignments,
            new GrantMembershipRoleRequest(role.RoleId, "Branch", null, fixture.B.BranchId)));

        using (var member = await LoginAsync(fixture.MemberOfB))
        {
            var grants = await member.GetFromJsonAsync<List<EffectivePermissionGrant>>(Permissions(fixture.B));
            Assert.Equal(2, grants!.Count);
        }

        // Resources of another organization are unavailable even to someone who administers both.
        var foreignMembership = await client.GetAsync(
            $"{organization}/memberships/{fixture.A.OtherMembershipId}/role-assignments");
        Assert.Equal(HttpStatusCode.NotFound, foreignMembership.StatusCode);

        var revoked = await client.DeleteAsync($"{assignments}/{granted.AssignmentId}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<MembershipRoleAssignmentResponse>>(assignments))!);

        var ownAssignments = $"{organization}/memberships/{fixture.B.AdministratorMembershipId}/role-assignments";
        var own = Assert.Single(
            (await client.GetFromJsonAsync<List<MembershipRoleAssignmentResponse>>(ownAssignments))!);
        var lastAdministrator = await client.DeleteAsync($"{ownAssignments}/{own.AssignmentId}");
        Assert.Equal(HttpStatusCode.Conflict, lastAdministrator.StatusCode);

        await RemoveRoleAsync(role.RoleId);
    }

    [Fact]
    public async Task ConcurrentInvitationAcceptanceCreatesOneGlobalAdministrator()
    {
        using var firstClient = await LoginAsync(fixture.WithoutMemberships);
        using var secondClient = await LoginAsync(fixture.WithoutMemberships);

        var creation = await firstClient.PostAsJsonAsync(
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest(
                "concurrent-platform-admin@example.test",
                "Concurrent Admin"));
        Assert.Equal(HttpStatusCode.Created, creation.StatusCode);
        var invitation = await creation.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        var token = Uri.UnescapeDataString(
            new Uri(invitation!.AcceptanceUrl).Query["?token=".Length..]);
        var acceptancePath =
            $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(token)}/accept";
        var acceptanceRequest = new PlatformAdminInvitationAcceptRequest("NaacRls-Test-1!");

        var responses = await Task.WhenAll(
            firstClient.PostAsJsonAsync(acceptancePath, acceptanceRequest),
            secondClient.PostAsJsonAsync(acceptancePath, acceptanceRequest));

        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses)
        {
            response.Dispose();
        }

        await using var scope = fixture.CreateScope();
        var user = await scope.Db.Users.SingleAsync(
            item => item.NormalizedEmail == "CONCURRENT-PLATFORM-ADMIN@EXAMPLE.TEST");
        Assert.Single(await scope.Db.UserPlatformRoleTemplateAssignments
            .Where(item => item.UserId == user.Id
                && item.RoleTemplate.Code == "platform-admin")
            .ToListAsync());
        Assert.Empty(await scope.Db.OrganizationMemberships
            .Where(item => item.UserId == user.Id)
            .ToListAsync());
        var savedInvitation = await scope.Db.PlatformAdminInvitations
            .SingleAsync(item => item.PlatformAdminInvitationId == invitation.InvitationId);
        Assert.Equal(user.Id, savedInvitation.AcceptedByUserId);
    }

    [Fact]
    public async Task InvitationAcceptanceRollsBackUserAndAssignmentWhenAuditFails()
    {
        using var client = await LoginAsync(fixture.WithoutMemberships);
        const string invitedEmail = "atomic-platform-admin@example.test";
        var creation = await client.PostAsJsonAsync(
            "/api/platform/admin-invitations",
            new PlatformAdminInvitationRequest(invitedEmail, "Atomic Admin"));
        Assert.Equal(HttpStatusCode.Created, creation.StatusCode);
        var invitation = await creation.Content
            .ReadFromJsonAsync<PlatformAdminInvitationCreatedResponse>();
        var token = Uri.UnescapeDataString(
            new Uri(invitation!.AcceptanceUrl).Query["?token=".Length..]);

        await using (var scope = fixture.CreateScope())
        {
            await scope.Db.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER dbo.TR_TestRejectPlatformAdminInvitationAudit
                ON dbo.PlatformAuditEvent
                AFTER INSERT
                AS
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM inserted
                        WHERE ActionCode = 'platform.admin-invitation.accepted'
                    )
                    BEGIN
                        THROW 51000, 'Reject invitation acceptance audit for test.', 1;
                    END
                END
                """);
        }

        try
        {
            var failure = await Record.ExceptionAsync(() => client.PostAsJsonAsync(
                $"/api/auth/platform/admin-invitations/{Uri.EscapeDataString(token)}/accept",
                new PlatformAdminInvitationAcceptRequest("NaacRls-Test-1!")));
            Assert.NotNull(failure);
            Assert.Contains(
                "Reject invitation acceptance audit for test.",
                failure!.ToString(),
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await using var scope = fixture.CreateScope();
            await scope.Db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER dbo.TR_TestRejectPlatformAdminInvitationAudit");
        }

        await using var verification = fixture.CreateScope();
        Assert.False(await verification.Db.Users.AnyAsync(
            user => user.NormalizedEmail == "ATOMIC-PLATFORM-ADMIN@EXAMPLE.TEST"));
        Assert.Empty(await verification.Db.UserPlatformRoleTemplateAssignments
            .Where(item => item.User.NormalizedEmail == "ATOMIC-PLATFORM-ADMIN@EXAMPLE.TEST")
            .ToListAsync());
        var savedInvitation = await verification.Db.PlatformAdminInvitations
            .SingleAsync(item => item.PlatformAdminInvitationId == invitation.InvitationId);
        Assert.Null(savedInvitation.AcceptedAtUtc);
        Assert.Null(savedInvitation.AcceptedByUserId);
        Assert.False(await verification.Db.PlatformAuditEvents.AnyAsync(item =>
            item.SubjectId == invitation.InvitationId
            && item.ActionCode == "platform.admin-invitation.accepted"));
    }

    // The fixture is shared and expects one role per organization; the API cannot delete roles.
    private async Task RemoveRoleAsync(Guid roleId)
    {
        await using var scope = fixture.CreateScope(fixture.B);
        var role = await scope.Db.OrganizationRoles.FindAsync(roleId);
        await scope.Db.Entry(role!).Collection(item => item.Permissions).LoadAsync();
        scope.Db.RemoveRange(role!.Permissions);
        scope.Db.Remove(role);
        scope.Db.RemoveRange(scope.Db.OrganizationAuditEvents.Where(item => item.ActionCode != "test.seeded"));
        await scope.Db.SaveChangesAsync();
    }

    private static async Task AssertTenantAsync(HttpClient client, SeededTenant tenant)
    {
        var roles = await client.GetFromJsonAsync<List<OrganizationRoleResponse>>(Roles(tenant));
        var role = Assert.Single(roles!);
        Assert.Equal(tenant.RoleId, role.RoleId);
        Assert.Equal(["roles.manage"], role.PermissionKeys);
    }

    private static async Task<Guid[]> GetOrganizationsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<OrganizationSummaryResponse>>("/api/auth/organizations"))!
            .Select(organization => organization.OrganizationId)
            .ToArray();

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static string Roles(SeededTenant tenant) => $"/api/organizations/{tenant.OrganizationId}/roles";

    private static string Permissions(SeededTenant tenant) =>
        $"/api/auth/organizations/{tenant.OrganizationId}/effective-permissions";

    private HttpClient CreateClient() => _factory.CreateHttpsClient();

    private Task<HttpClient> LoginAsync(NaacUser user) => _factory.LoginAsync(user);
}

internal sealed class SqlServerApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    public HttpClient CreateHttpsClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost")
    });

    public async Task<HttpClient> LoginAsync(NaacUser user)
    {
        var client = CreateHttpsClient();
        await SignInAsync(client, user);
        return client;
    }

    public static async Task SignInAsync(HttpClient client, NaacUser user)
    {
        await RefreshAntiforgeryAsync(client);
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(user.Email, TenantFixture.Password));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await RefreshAntiforgeryAsync(client);
    }

    private static async Task RefreshAntiforgeryAsync(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token!.RequestToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Cors:AngularOrigin", "http://localhost:4200");
        builder.UseSetting("ConnectionStrings:Naac", connectionString);
    }
}
