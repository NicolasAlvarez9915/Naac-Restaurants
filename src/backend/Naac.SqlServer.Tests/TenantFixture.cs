using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;
using Xunit;

// Deleting a database makes EF call SqlConnection.ClearAllPools(), which affects the whole process
// and can starve the connections that another test is waiting for.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Naac.SqlServer.Tests;

[CollectionDefinition(Name)]
public sealed class TenantCollection : ICollectionFixture<TenantFixture>
{
    public const string Name = "SQL Server tenants";
}

public sealed record SeededTenant(
    Guid OrganizationId,
    Guid RestaurantId,
    Guid BranchId,
    Guid RoleId,
    Guid AdministratorMembershipId,
    Guid OtherMembershipId)
{
    public Guid CategoryId { get; } = Guid.NewGuid();
    public Guid ProductId { get; } = Guid.NewGuid();
    public Guid SpareProductId { get; } = Guid.NewGuid();
    public Guid VariantId { get; } = Guid.NewGuid();
    public Guid GroupId { get; } = Guid.NewGuid();
    public Guid OptionId { get; } = Guid.NewGuid();
}

/// <summary>
/// Two organizations with two products and two memberships each. One user administers
/// both; every row is inserted through the interceptor with its organization's context.
/// </summary>
public sealed class TenantFixture : IAsyncLifetime
{
    public const string Password = "NaacRls-Test-1!";

    private SqlServerTestDatabase _database = null!;
    private ServiceProvider _services = null!;

    public string ConnectionString => _database.ConnectionString;
    public NaacUser Administrator { get; } = NewUser("administrator");
    public NaacUser SuspendedInA { get; } = NewUser("suspended-in-a");
    public NaacUser MemberOfB { get; } = NewUser("member-of-b");
    public NaacUser WithoutMemberships { get; } = NewUser("without-memberships");
    public Guid CityId { get; } = Guid.NewGuid();
    public SeededTenant A { get; private set; } = null!;
    public SeededTenant B { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _database = await SqlServerTestDatabase.CreateAsync();
        _services = CreateServices(ConnectionString);

        var organizationA = NewOrganization("Organization A");
        var organizationB = NewOrganization("Organization B");
        await using (var scope = CreateScope())
        {
            scope.Db.AddRange(Administrator, SuspendedInA, MemberOfB, WithoutMemberships);
            scope.Db.AddRange(organizationA, organizationB);
            scope.Db.PlatformCities.Add(new PlatformCity
            {
                CityId = CityId,
                DepartmentName = "La Guajira",
                Name = "Fonseca"
            });
            var platformAdmin = await scope.Db.RoleTemplates
                .SingleAsync(item => item.Code == "platform-admin");
            scope.Db.UserPlatformRoleTemplateAssignments.Add(new UserPlatformRoleTemplateAssignment
            {
                UserId = WithoutMemberships.Id,
                RoleTemplateId = platformAdmin.RoleTemplateId,
                AssignedAtUtc = DateTime.UtcNow
            });
            await scope.Db.SaveChangesAsync();
        }

        A = await SeedTenantAsync(
            organizationA.OrganizationId,
            SuspendedInA.Id,
            OrganizationMembershipStatus.Suspended);
        B = await SeedTenantAsync(
            organizationB.OrganizationId,
            MemberOfB.Id,
            OrganizationMembershipStatus.Active);
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    public TenantScope CreateScope(Guid? userId = null, Guid? organizationId = null) =>
        new(_services, userId, organizationId);

    public TenantScope CreateScope(SeededTenant tenant) =>
        CreateScope(Administrator.Id, tenant.OrganizationId);

    public static ServiceProvider CreateServices(string connectionString) =>
        new ServiceCollection().AddNaacSqlServer(connectionString).BuildServiceProvider();

    private async Task<SeededTenant> SeedTenantAsync(
        Guid organizationId,
        Guid otherUserId,
        OrganizationMembershipStatus otherStatus)
    {
        var now = DateTime.UtcNow;
        var administrator = NewMembership(Administrator.Id, organizationId);
        var other = NewMembership(otherUserId, organizationId);
        other.Status = otherStatus;
        var restaurant = new Restaurant
        {
            RestaurantId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Name = "Restaurant"
        };
        var branch = new Branch
        {
            BranchId = Guid.NewGuid(),
            OrganizationId = organizationId,
            RestaurantId = restaurant.RestaurantId,
            CityId = CityId,
            Name = "Branch",
            Address = "Test address"
        };
        var role = new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = "role-admin",
            Name = "Role administrator",
            AllowedScopeMask = 14
        };
        role.Permissions.Add(new OrganizationRolePermission
        {
            RoleId = role.RoleId,
            PermissionKey = "roles.manage"
        });

        await using var scope = CreateScope(Administrator.Id, organizationId);
        scope.Db.AddRange(
            administrator,
            other,
            restaurant,
            branch,
            role,
            new BranchCityHistory
            {
                BranchCityHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                BranchId = branch.BranchId,
                CityId = CityId,
                ValidFromUtc = now,
                Reason = "Initial city"
            },
            new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = administrator.MembershipId,
                OrganizationId = organizationId,
                RoleId = role.RoleId,
                ScopeType = MembershipRoleScopeType.Organization
            },
            new OrganizationAuditEvent
            {
                OrganizationId = organizationId,
                ActionCode = "test.seeded",
                SubjectType = "OrganizationRole",
                SubjectId = role.RoleId
            });
        await scope.Db.SaveChangesAsync();
        var tenant = new SeededTenant(
            organizationId,
            restaurant.RestaurantId,
            branch.BranchId,
            role.RoleId,
            administrator.MembershipId,
            other.MembershipId);
        await SeedCatalogAsync(scope.Db, tenant);
        return tenant;
    }

    private static async Task SeedCatalogAsync(NaacDbContext db, SeededTenant tenant)
    {
        var now = DateTime.UtcNow;
        ICatalogEntry[] entries =
        [
            new Category { CategoryId = tenant.CategoryId, Name = "Lunch" },
            new Product { ProductId = tenant.ProductId, CategoryId = tenant.CategoryId, Name = "Soup" },
            new Product { ProductId = tenant.SpareProductId, CategoryId = tenant.CategoryId, Name = "Soup" },
            new ProductVariant
            {
                ProductVariantId = tenant.VariantId, ProductId = tenant.ProductId,
                Name = "Large", Status = CatalogStatus.Active
            },
            new ModifierGroup
            {
                ModifierGroupId = tenant.GroupId, Name = "Sides", CreatedAtUtc = now, UpdatedAtUtc = now
            },
            new ModifierOption
            {
                ModifierGroupId = tenant.GroupId, ModifierOptionId = tenant.OptionId,
                Name = "Bread", CreatedAtUtc = now, UpdatedAtUtc = now
            },
            new ProductModifierGroup { ProductId = tenant.ProductId, ModifierGroupId = tenant.GroupId },
            new BranchProduct { BranchId = tenant.BranchId, ProductId = tenant.ProductId, UpdatedAtUtc = now },
            new BranchPrice
            {
                BranchId = tenant.BranchId, ProductId = tenant.ProductId,
                ProductVariantId = tenant.VariantId, Amount = 12000.50m, ValidFromUtc = now
            },
            new BranchModifierOptionPrice
            {
                BranchId = tenant.BranchId, ProductId = tenant.ProductId, ModifierGroupId = tenant.GroupId,
                ModifierOptionId = tenant.OptionId, Amount = 0, ValidFromUtc = now
            }
        ];
        foreach (var entry in entries)
        {
            entry.OrganizationId = tenant.OrganizationId;
            entry.RestaurantId = tenant.RestaurantId;
            db.Add(entry);
        }

        await db.SaveChangesAsync();
    }

    private static Organization NewOrganization(string name) => new()
    {
        OrganizationId = Guid.NewGuid(),
        LegalName = name,
        Status = OrganizationStatus.Active
    };

    private static OrganizationMembership NewMembership(Guid userId, Guid organizationId) => new()
    {
        MembershipId = Guid.NewGuid(),
        UserId = userId,
        OrganizationId = organizationId
    };

    private static NaacUser NewUser(string name)
    {
        var email = $"{name}@example.test";
        var user = new NaacUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = name,
            LockoutEnabled = true,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        user.PasswordHash = new PasswordHasher<NaacUser>().HashPassword(user, Password);
        return user;
    }
}

public sealed class TenantScope : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    public TenantScope(IServiceProvider services, Guid? userId, Guid? organizationId)
    {
        _scope = services.CreateAsyncScope();
        TenantContext = _scope.ServiceProvider.GetRequiredService<TenantContext>();
        if (userId is not null)
        {
            TenantContext.SetUser(userId.Value);
        }

        if (organizationId is not null)
        {
            TenantContext.SetValidatedOrganization(organizationId.Value);
        }

        Db = _scope.ServiceProvider.GetRequiredService<NaacDbContext>();
    }

    public NaacDbContext Db { get; }
    public TenantContext TenantContext { get; }
    public IServiceProvider ServiceProvider => _scope.ServiceProvider;

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

public static class RlsAssert
{
    private const int BlockPredicateViolation = 33504;

    public static async Task BlockedAsync(Func<Task> action)
    {
        var exception = await Record.ExceptionAsync(action);
        var sqlException = Assert.IsType<SqlException>(exception?.InnerException ?? exception);
        Assert.Equal(BlockPredicateViolation, sqlException.Number);
    }
}
