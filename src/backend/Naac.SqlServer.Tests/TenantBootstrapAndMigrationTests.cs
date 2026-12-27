extern alias bootstrapper;

using bootstrapper::Naac.Bootstrapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class TenantBootstrapAndMigrationTests
{
    [Fact]
    public async Task InitialOrganizationSetupSerializesConcurrentRequestsAcrossSqlServerTransactions()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNaacSqlServer(database.ConnectionString);
        services.AddScoped<TenantContext>();
        services.AddScoped<RbacRoleService>();
        services.AddScoped<InitialOrganizationSetupService>();
        services
            .AddIdentityCore<NaacUser>(options => options.User.RequireUniqueEmail = true)
            .AddEntityFrameworkStores<NaacDbContext>();
        await using var provider = services.BuildServiceProvider();

        async Task<string> AttemptAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider.GetRequiredService<InitialOrganizationSetupService>()
                    .ProvisionAsync(new InitialOrganizationSetupRequest(
                        "concurrent-owner@example.test",
                        "Concurrent Owner",
                        TenantFixture.Password,
                        "Concurrent Organization",
                        null));
                return "completed";
            }
            catch (InitialOrganizationSetupConflictException exception)
            {
                return exception.Message;
            }
        }

        var completed = await Task.WhenAll(AttemptAsync(), AttemptAsync());
        Assert.True(
            completed.Count(value => value == "completed") == 1,
            $"Expected exactly one setup to complete; results: {string.Join(" | ", completed)}");

        await using var verification = database.CreateMigrationContext();
        Assert.Equal(1, await verification.Users.CountAsync());
        var organizationId = await verification.Organizations
            .Select(organization => organization.OrganizationId)
            .SingleAsync();
        await verification.Database.OpenConnectionAsync();
        try
        {
            await verification.Database.ExecuteSqlInterpolatedAsync(
                $"EXEC sys.sp_set_session_context @key=N'NaacOrganizationId', @value={organizationId};");
            Assert.Equal(1, await verification.OrganizationMemberships.CountAsync());
            Assert.Equal(1, await verification.OrganizationRoles.CountAsync());
            Assert.Equal(1, await verification.MembershipRoleAssignments.CountAsync());
        }
        finally
        {
            await verification.Database.ExecuteSqlRawAsync(
                "EXEC sys.sp_set_session_context @key=N'NaacOrganizationId', @value=NULL;");
            await verification.Database.CloseConnectionAsync();
        }
    }

    [Fact]
    public async Task BootstrapWorksWithRowLevelSecurityAndTheMigrationIsReversible()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNaacSqlServer(database.ConnectionString);
        services.AddScoped<RbacRoleService>();
        services.AddScoped<BootstrapProvisioner>();
        services.AddIdentityCore<NaacUser>().AddEntityFrameworkStores<NaacDbContext>();
        await using var provider = services.BuildServiceProvider();

        const string email = "owner@example.test";
        Guid organizationId;
        await using (var scope = provider.CreateAsyncScope())
        {
            var provisioner = scope.ServiceProvider.GetRequiredService<BootstrapProvisioner>();
            await provisioner.ValidateDatabaseAsync();
            await provisioner.ProvisionAsync(
                new BootstrapRequest(email, "Owner", "First organization", null, TenantFixture.Password));
            organizationId = await scope.ServiceProvider.GetRequiredService<NaacDbContext>()
                .Organizations.Select(item => item.OrganizationId).SingleAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var provisioner = scope.ServiceProvider.GetRequiredService<BootstrapProvisioner>();
            await provisioner.PreviewOrganizationAdminBootstrapAsync(email, organizationId);
            await provisioner.BootstrapOrganizationAdminAsync(email, organizationId);
        }

        // The guard against a second bootstrap must still see the existing assignment.
        await using (var scope = provider.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BootstrapperException>(() =>
                scope.ServiceProvider.GetRequiredService<BootstrapProvisioner>()
                    .BootstrapOrganizationAdminAsync(email, organizationId));
        }

        await using var migrationContext = database.CreateMigrationContext();
        var migrator = migrationContext.GetService<IMigrator>();
        Assert.Equal(0, await migrationContext.MembershipRoleAssignments.CountAsync());

        await migrator.MigrateAsync("NAAC012D_AccessAudit");
        Assert.Equal(1, await migrationContext.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await CountSecurityObjectsAsync(migrationContext));

        await migrator.MigrateAsync();
        Assert.Equal(0, await migrationContext.MembershipRoleAssignments.CountAsync());
        Assert.Equal(4, await CountSecurityObjectsAsync(migrationContext));
    }

    private static Task<int> CountSecurityObjectsAsync(NaacDbContext context) =>
        context.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.objects WHERE schema_id = SCHEMA_ID(N'Security')")
            .SingleAsync();
}
