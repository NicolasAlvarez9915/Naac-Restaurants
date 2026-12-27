using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Naac.Bootstrapper;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;
using System.Text.Json;
using Xunit;

namespace Naac.Bootstrapper.Tests;

public sealed class BootstrapProvisionerTests
{
    [Fact]
    public void ConnectionTargetDisplaysOnlyServerAndDatabaseAndRequiresExactConfirmation()
    {
        const string secret = "not-for-output";
        var target = BootstrapDatabaseTarget.FromConnectionString(
            $"Server=localhost;Initial Catalog=NaacRestaurants;User ID=bootstrap-user;Password={secret}");

        Assert.Equal("localhost", target.Server);
        Assert.Equal("NaacRestaurants", target.Database);
        Assert.True(target.IsConfirmed("CONFIRM localhost/NaacRestaurants"));
        Assert.False(target.IsConfirmed("confirm localhost/NaacRestaurants"));
        Assert.DoesNotContain(secret, target.ConfirmationPhrase, StringComparison.Ordinal);
    }

    private static async Task<Guid> SeedOrganizationAdminTemplateAsync(NaacDbContext dbContext)
    {
        var template = await dbContext.RoleTemplates
            .AsNoTracking()
            .SingleAsync(item => item.Code == "organization-admin");
        return template.RoleTemplateId;
    }

    [Fact]
    public void MissingOrIncompleteConnectionStringIsRejectedWithoutExposingIt()
    {
        Assert.Throws<BootstrapperException>(() => BootstrapDatabaseTarget.FromConnectionString(null));
        Assert.Throws<BootstrapperException>(() =>
            BootstrapDatabaseTarget.FromConnectionString("Server=localhost;Password=private-value"));
    }

    private sealed class FailOrganizationAuditWriteInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<OrganizationAuditEvent>()
                .Any(entry => entry.State == EntityState.Added) == true)
            {
                throw new InjectedWriteException();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExistingUserOrOrganizationStopsWithoutChangingDatabase(bool seedUser, bool seedOrganization)
    {
        await using var host = await TestHost.CreateAsync();
        if (seedUser)
        {
            host.DbContext.Users.Add(new NaacUser
            {
                Id = Guid.NewGuid(),
                UserName = "existing@example.test",
                NormalizedUserName = "EXISTING@EXAMPLE.TEST",
                Email = "existing@example.test",
                NormalizedEmail = "EXISTING@EXAMPLE.TEST",
                DisplayName = "Existing User",
                Status = NaacUserStatus.Active,
                LockoutEnabled = true,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }

        if (seedOrganization)
        {
            host.DbContext.Organizations.Add(NewOrganization("Existing Organization"));
        }

        await host.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<BootstrapperException>(() =>
            host.Provisioner.ProvisionAsync(NewRequest()));

        Assert.Equal(seedUser ? 1 : 0, await host.DbContext.Users.CountAsync());
        Assert.Equal(seedOrganization ? 1 : 0, await host.DbContext.Organizations.CountAsync());
        Assert.Equal(0, await host.DbContext.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task SuccessfulBootstrapCreatesActiveUserOrganizationAndMembershipWithIdentityPasswordHash()
    {
        await using var host = await TestHost.CreateAsync();

        var result = await host.Provisioner.ProvisionAsync(NewRequest());

        var user = await host.DbContext.Users.SingleAsync();
        var organization = await host.DbContext.Organizations.SingleAsync();
        var membership = await host.DbContext.OrganizationMemberships.SingleAsync();
        var userManager = host.Scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();

        Assert.Equal("owner@example.test", result.Email);
        Assert.Equal("Initial Organization", result.OrganizationName);
        Assert.Equal(NaacUserStatus.Active, user.Status);
        Assert.True(user.LockoutEnabled);
        Assert.NotNull(user.PasswordHash);
        Assert.True(await userManager.CheckPasswordAsync(user, "NaacTest-password1!"));
        Assert.Equal(OrganizationStatus.Active, organization.Status);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        Assert.Equal(user.Id, membership.UserId);
        Assert.Equal(organization.OrganizationId, membership.OrganizationId);
        Assert.Equal(1, await host.DbContext.Users.CountAsync());
        Assert.Equal(1, await host.DbContext.Organizations.CountAsync());
        Assert.Equal(1, await host.DbContext.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task InitialOrganizationSetupCreatesOwnerAndOrganizationAdminAtomically()
    {
        await using var host = await TestHost.CreateAsync();
        var templateId = await SeedOrganizationAdminTemplateAsync(host.DbContext);

        var result = await host.InitialSetup.ProvisionAsync(new InitialOrganizationSetupRequest(
            "owner@example.test",
            "Initial Owner",
            "NaacTest-password1!",
            "Initial Organization",
            "Initial Group"));

        var user = await host.DbContext.Users.SingleAsync();
        var organization = await host.DbContext.Organizations.SingleAsync();
        var membership = await host.DbContext.OrganizationMemberships.SingleAsync();
        var role = await host.DbContext.OrganizationRoles.SingleAsync();
        var assignment = await host.DbContext.MembershipRoleAssignments.SingleAsync();
        var userManager = host.Scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>();

        Assert.Equal(user.Id, result.User.Id);
        Assert.Equal(organization.OrganizationId, result.OrganizationId);
        Assert.True(await userManager.CheckPasswordAsync(user, "NaacTest-password1!"));
        Assert.Equal(NaacUserStatus.Active, user.Status);
        Assert.Equal(OrganizationStatus.Active, organization.Status);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        Assert.Equal("organization-admin", role.Code);
        Assert.Equal(templateId, role.ClonedFromTemplateId);
        Assert.Equal(MembershipRoleScopeType.Organization, assignment.ScopeType);
        Assert.Equal(membership.MembershipId, assignment.MembershipId);
        Assert.Equal("rbac.bootstrap.organization_admin",
            (await host.DbContext.OrganizationAuditEvents.SingleAsync()).ActionCode);
        Assert.Equal(1, await host.DbContext.Users.CountAsync());
        Assert.Equal(1, await host.DbContext.Organizations.CountAsync());
        Assert.Equal(1, await host.DbContext.OrganizationMemberships.CountAsync());
        Assert.Equal(1, await host.DbContext.OrganizationRoles.CountAsync());
        Assert.Equal(1, await host.DbContext.MembershipRoleAssignments.CountAsync());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task InitialOrganizationSetupConflictsWhenUsersOrOrganizationsExist(
        bool seedUser,
        bool seedOrganization)
    {
        await using var host = await TestHost.CreateAsync();
        if (seedUser) host.DbContext.Users.Add(NewExistingUser("existing@example.test"));
        if (seedOrganization) host.DbContext.Organizations.Add(NewOrganization("Existing Organization"));
        await host.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InitialOrganizationSetupConflictException>(() =>
            host.InitialSetup.ProvisionAsync(new InitialOrganizationSetupRequest(
                "owner@example.test",
                "Initial Owner",
                "NaacTest-password1!",
                "Initial Organization",
                null)));

        Assert.Equal(seedUser ? 1 : 0, await host.DbContext.Users.CountAsync());
        Assert.Equal(seedOrganization ? 1 : 0, await host.DbContext.Organizations.CountAsync());
        Assert.Empty(await host.DbContext.OrganizationMemberships.ToListAsync());
    }

    [Fact]
    public async Task InitialOrganizationSetupRollsBackIdentityAndTenantRecordsWhenRbacAuditFails()
    {
        await using var host = await TestHost.CreateAsync(new FailOrganizationAuditWriteInterceptor());
        await SeedOrganizationAdminTemplateAsync(host.DbContext);

        await Assert.ThrowsAsync<InjectedWriteException>(() =>
            host.InitialSetup.ProvisionAsync(new InitialOrganizationSetupRequest(
                "owner@example.test",
                "Initial Owner",
                "NaacTest-password1!",
                "Initial Organization",
                null)));

        await using var verificationContext = new NaacDbContext(host.Options);
        Assert.Empty(await verificationContext.Users.ToListAsync());
        Assert.Empty(await verificationContext.Organizations.ToListAsync());
        Assert.Empty(await verificationContext.OrganizationMemberships.ToListAsync());
        Assert.Empty(await verificationContext.OrganizationRoles.ToListAsync());
        Assert.Empty(await verificationContext.MembershipRoleAssignments.ToListAsync());
        Assert.Empty(await verificationContext.OrganizationAuditEvents.ToListAsync());
    }

    [Fact]
    public async Task FailureAfterIdentityUserSaveRollsBackAllBootstrapRecords()
    {
        await using var host = await TestHost.CreateAsync(new FailOrganizationWriteInterceptor());

        await Assert.ThrowsAsync<InjectedWriteException>(() =>
            host.Provisioner.ProvisionAsync(NewRequest()));

        await using var verificationContext = new NaacDbContext(host.Options);
        Assert.Equal(0, await verificationContext.Users.CountAsync());
        Assert.Equal(0, await verificationContext.Organizations.CountAsync());
        Assert.Equal(0, await verificationContext.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task IdentityPasswordPolicyFailureDoesNotCreateAnyRecords()
    {
        await using var host = await TestHost.CreateAsync();
        var request = NewRequest() with { Password = "short" };

        await Assert.ThrowsAsync<BootstrapperException>(() =>
            host.Provisioner.ProvisionAsync(request));

        Assert.Equal(0, await host.DbContext.Users.CountAsync());
        Assert.Equal(0, await host.DbContext.Organizations.CountAsync());
        Assert.Equal(0, await host.DbContext.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task OrganizationAdminBootstrapPreviewStopsWhenOrganizationAlreadyHasAssignments()
    {
        await using var host = await TestHost.CreateAsync();
        var user = NewExistingUser("owner@example.test");
        var organization = NewOrganization("Existing Organization");
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        var role = new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organization.OrganizationId,
            Code = "existing-role",
            Name = "Existing role",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Organization,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        var assignment = new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = membership.MembershipId,
            OrganizationId = organization.OrganizationId,
            RoleId = role.RoleId,
            ScopeType = MembershipRoleScopeType.Organization,
            AssignedAtUtc = DateTime.UtcNow
        };
        host.DbContext.AddRange(user, organization, membership, role, assignment);
        await host.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<BootstrapperException>(() =>
            host.Provisioner.PreviewOrganizationAdminBootstrapAsync(
                user.Email!,
                organization.OrganizationId));

        Assert.Equal(1, await host.DbContext.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await host.DbContext.OrganizationAuditEvents.CountAsync());
        Assert.Equal(1, await host.DbContext.OrganizationRoles.CountAsync());
    }

    [Fact]
    public async Task OrganizationAdminBootstrapPreviewRequiresActiveMembershipAndDoesNotMutate()
    {
        await using var host = await TestHost.CreateAsync();
        var user = NewExistingUser("owner@example.test");
        var organization = NewOrganization("Existing Organization");
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Suspended,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        host.DbContext.AddRange(user, organization, membership);
        await host.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<BootstrapperException>(() =>
            host.Provisioner.PreviewOrganizationAdminBootstrapAsync(
                user.Email!,
                organization.OrganizationId));

        Assert.Equal(0, await host.DbContext.OrganizationRoles.CountAsync());
        Assert.Equal(0, await host.DbContext.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await host.DbContext.OrganizationAuditEvents.CountAsync());
    }

    private static BootstrapRequest NewRequest() => new(
        " owner@example.test ",
        " Initial Owner ",
        " Initial Organization ",
        " Initial Restaurant Group ",
        "NaacTest-password1!");

    private static Organization NewOrganization(string legalName)
    {
        var now = DateTime.UtcNow;
        return new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = legalName,
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static NaacUser NewExistingUser(string email)
    {
        var now = DateTime.UtcNow;
        return new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Existing User",
            Status = NaacUserStatus.Active,
            LockoutEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _serviceProvider;

        private TestHost(
            SqliteConnection connection,
            ServiceProvider serviceProvider,
            AsyncServiceScope scope,
            DbContextOptions<NaacDbContext> options)
        {
            _connection = connection;
            _serviceProvider = serviceProvider;
            Scope = scope;
            Options = options;
            DbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            Provisioner = new BootstrapProvisioner(
                DbContext,
                scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>(),
                scope.ServiceProvider.GetRequiredService<RbacRoleService>(),
                new TenantContext());
            InitialSetup = new InitialOrganizationSetupService(
                DbContext,
                scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>(),
                scope.ServiceProvider.GetRequiredService<RbacRoleService>(),
                new TenantContext());
        }

        public AsyncServiceScope Scope { get; }
        public DbContextOptions<NaacDbContext> Options { get; }
        public NaacDbContext DbContext { get; }
        public BootstrapProvisioner Provisioner { get; }
        public InitialOrganizationSetupService InitialSetup { get; }

        public static async Task<TestHost> CreateAsync(SaveChangesInterceptor? interceptor = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("NEWSEQUENTIALID", () => Guid.NewGuid().ToString("D"));
            connection.CreateFunction<string?, long>(
                "ISJSON",
                json =>
                {
                    if (json is null)
                    {
                        return 0;
                    }

                    try
                    {
                        using var document = JsonDocument.Parse(json);
                        return 1;
                    }
                    catch (JsonException)
                    {
                        return 0;
                    }
                });
            connection.CreateFunction("NEWSEQUENTIALID", () => Guid.NewGuid().ToString("D"));
            var optionsBuilder = new DbContextOptionsBuilder<NaacDbContext>().UseSqlite(connection);
            if (interceptor is not null)
            {
                optionsBuilder.AddInterceptors(interceptor);
            }

            var options = optionsBuilder.Options;

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<NaacDbContext>(builder =>
            {
                builder.UseSqlite(connection);
                if (interceptor is not null)
                {
                    builder.AddInterceptors(interceptor);
                }
            });
            services.AddScoped<RbacRoleService>();
            services
                .AddIdentityCore<NaacUser>(identityOptions =>
                {
                    identityOptions.User.RequireUniqueEmail = true;
                    identityOptions.Lockout.AllowedForNewUsers = true;
                })
                .AddEntityFrameworkStores<NaacDbContext>();
            var provider = services.BuildServiceProvider();
            var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
            await context.Database.EnsureCreatedAsync();
            return new TestHost(connection, provider, scope, options);
        }

        public async ValueTask DisposeAsync()
        {
            await Scope.DisposeAsync();
            await _serviceProvider.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class FailOrganizationWriteInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<Organization>()
                .Any(entry => entry.State == EntityState.Added) == true)
            {
                throw new InjectedWriteException();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class InjectedWriteException : Exception
    {
    }
}
