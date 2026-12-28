using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Tenancy;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class TenantRowLevelSecurityTests(TenantFixture fixture)
{
    // Every statement satisfies the foreign keys of its target tenant, so only RLS can reject it.
    private static readonly Dictionary<string, TableSql> Tables = new()
    {
        ["Restaurant"] = new(
            1,
            "INSERT dbo.Restaurant (RestaurantId, OrganizationId, Name) VALUES (@id, @org, N'New')",
            "UPDATE dbo.Restaurant SET OrganizationId = @org WHERE RestaurantId = @id"),
        ["Branch"] = new(
            1,
            "INSERT dbo.Branch (BranchId, OrganizationId, RestaurantId, CityId, Name, Address) "
                + "VALUES (@id, @org, @restaurant, @city, N'New', N'Address')",
            "UPDATE dbo.Branch SET OrganizationId = @org, RestaurantId = @restaurant WHERE BranchId = @id"),
        ["BranchCityHistory"] = new(
            1,
            "INSERT dbo.BranchCityHistory (BranchCityHistoryId, OrganizationId, BranchId, CityId, "
                + "ValidFromUtc, ValidToUtc, Reason) "
                + "VALUES (@id, @org, @branch, @city, '2020-01-01', '2020-02-01', N'New')",
            "UPDATE dbo.BranchCityHistory SET OrganizationId = @org, BranchId = @branch "
                + "WHERE BranchCityHistoryId = @id"),
        ["OrganizationRole"] = new(
            1,
            "INSERT dbo.OrganizationRole (RoleId, OrganizationId, Code, Name, AllowedScopeMask) "
                + "VALUES (@id, @org, 'new', N'New', 2)",
            "UPDATE dbo.OrganizationRole SET OrganizationId = @org WHERE RoleId = @id"),
        ["OrganizationRolePermission"] = new(
            1,
            "INSERT dbo.OrganizationRolePermission (RoleId, PermissionKey) VALUES (@role, 'orders.create')",
            "UPDATE dbo.OrganizationRolePermission SET RoleId = @role WHERE PermissionKey = 'orders.create'",
            "RoleId = @role"),
        ["OrganizationMembership"] = new(
            2,
            "INSERT dbo.OrganizationMembership (MembershipId, UserId, OrganizationId) "
                + "VALUES (@id, @newUser, @org)",
            "UPDATE dbo.OrganizationMembership SET OrganizationId = @org WHERE MembershipId = @id"),
        ["MembershipRoleAssignment"] = new(
            1,
            "INSERT dbo.MembershipRoleAssignment (AssignmentId, MembershipId, OrganizationId, RoleId, ScopeType) "
                + "VALUES (@id, @membership, @org, @role, 2)",
            "UPDATE dbo.MembershipRoleAssignment SET MembershipId = @membership, OrganizationId = @org, "
                + "RoleId = @role WHERE AssignmentId = @id"),
        ["OrganizationAuditEvent"] = new(
            1,
            "INSERT dbo.OrganizationAuditEvent (AuditEventId, OrganizationId, ActionCode, SubjectType, SubjectId) "
                + "VALUES (@id, @org, 'test.new', 'OrganizationRole', @role)",
            "UPDATE dbo.OrganizationAuditEvent SET OrganizationId = @org WHERE AuditEventId = @id"),
        ["Category"] = new(1,
            "INSERT dbo.Category (CategoryId, OrganizationId, RestaurantId, Name) VALUES (@id, @org, @restaurant, 'New')",
            "UPDATE dbo.Category SET OrganizationId=@org, RestaurantId=@restaurant WHERE CategoryId=@id"),
        ["Product"] = new(2,
            "INSERT dbo.Product (ProductId, OrganizationId, RestaurantId, CategoryId, Name) VALUES (@id, @org, @restaurant, @category, 'New')",
            "UPDATE dbo.Product SET OrganizationId=@org, RestaurantId=@restaurant, CategoryId=@category WHERE ProductId=@id"),
        ["ProductVariant"] = new(1,
            "INSERT dbo.ProductVariant (ProductVariantId, OrganizationId, RestaurantId, ProductId, Name, Status) "
                + "VALUES (@id, @org, @restaurant, @product, 'New', 1)",
            "UPDATE dbo.ProductVariant SET OrganizationId=@org, RestaurantId=@restaurant, ProductId=@product WHERE ProductVariantId=@id"),
        ["ModifierGroup"] = new(1,
            "INSERT dbo.ModifierGroup (ModifierGroupId, OrganizationId, RestaurantId, Name, CreatedAtUtc, UpdatedAtUtc) "
                + "VALUES (@id, @org, @restaurant, 'New', SYSUTCDATETIME(), SYSUTCDATETIME())",
            "UPDATE dbo.ModifierGroup SET OrganizationId=@org, RestaurantId=@restaurant WHERE ModifierGroupId=@id"),
        ["ModifierOption"] = new(1,
            "INSERT dbo.ModifierOption (ModifierOptionId, OrganizationId, RestaurantId, ModifierGroupId, Name, CreatedAtUtc, UpdatedAtUtc) "
                + "VALUES (@id, @org, @restaurant, @group, 'New', SYSUTCDATETIME(), SYSUTCDATETIME())",
            "UPDATE dbo.ModifierOption SET OrganizationId=@org, RestaurantId=@restaurant, ModifierGroupId=@group WHERE ModifierOptionId=@id"),
        ["ProductModifierGroup"] = new(1,
            "INSERT dbo.ProductModifierGroup (OrganizationId, RestaurantId, ProductId, ModifierGroupId, DisplayOrder) "
                + "VALUES (@org, @restaurant, @spare, @group, 7)",
            "UPDATE dbo.ProductModifierGroup SET OrganizationId=@org, RestaurantId=@restaurant, ProductId=@spare, ModifierGroupId=@group "
                + "WHERE DisplayOrder=7"),
        ["BranchProduct"] = new(1,
            "INSERT dbo.BranchProduct (BranchProductId, OrganizationId, RestaurantId, BranchId, ProductId, UpdatedAtUtc) "
                + "VALUES (@id, @org, @restaurant, @branch, @spare, SYSUTCDATETIME())",
            "UPDATE dbo.BranchProduct SET OrganizationId=@org, RestaurantId=@restaurant, BranchId=@branch, ProductId=@spare "
                + "WHERE BranchProductId=@id"),
        ["BranchPrice"] = new(1,
            "INSERT dbo.BranchPrice (BranchPriceId, OrganizationId, RestaurantId, BranchId, ProductId, Amount, ValidFromUtc) "
                + "VALUES (@id, @org, @restaurant, @branch, @product, 100, SYSUTCDATETIME())",
            "UPDATE dbo.BranchPrice SET OrganizationId=@org, RestaurantId=@restaurant, BranchId=@branch, ProductId=@product "
                + "WHERE BranchPriceId=@id"),
        ["BranchModifierOptionPrice"] = new(1,
            "INSERT dbo.BranchModifierOptionPrice (BranchModifierOptionPriceId, OrganizationId, RestaurantId, BranchId, ProductId, "
                + "ModifierGroupId, ModifierOptionId, Amount, ValidFromUtc, ValidToUtc) "
                + "VALUES (@id, @org, @restaurant, @branch, @product, @group, @option, 0, '20200101', '20200201')",
            "UPDATE dbo.BranchModifierOptionPrice SET OrganizationId=@org, RestaurantId=@restaurant, BranchId=@branch, "
                + "ProductId=@product, ModifierGroupId=@group, ModifierOptionId=@option WHERE BranchModifierOptionPriceId=@id")
    };

    public static TheoryData<string> TableNames => new(Tables.Keys);

    [Fact]
    public async Task EveryTenantTableIsCoveredByTheEnabledPolicy()
    {
        await using var scope = fixture.CreateScope();
        var unprotected = await scope.Db.Database.SqlQueryRaw<string>(
            """
            SELECT t.name AS Value
            FROM sys.tables AS t
            WHERE EXISTS (
                    SELECT 1 FROM sys.columns AS c
                    WHERE c.object_id = t.object_id AND c.name = N'OrganizationId')
                AND (SELECT COUNT(DISTINCT CONCAT(p.predicate_type_desc, p.operation_desc))
                    FROM sys.security_predicates AS p
                    JOIN sys.security_policies AS s ON s.object_id = p.object_id AND s.is_enabled = 1
                    WHERE p.target_object_id = t.object_id
                        AND (p.predicate_type_desc = 'FILTER'
                            OR p.operation_desc IN ('AFTER INSERT', 'AFTER UPDATE'))) < 3
            """).ToListAsync();

        // Organization is the control table behind the selector. A new name here means a tenant
        // table was added without RLS.
        Assert.Equal(["Organization"], unprotected);
        var covered = await scope.Db.Database.SqlQueryRaw<string>(
            """
            SELECT OBJECT_NAME(p.target_object_id) AS Value FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.is_enabled = 1 AND s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
            """).ToListAsync();
        Assert.Equal(176, covered.Count);
        Assert.Equal(
            Tables.Keys.Concat(InventorySqlTests.TenantTables).Concat(OrderSqlTests.TenantTables)
                .Concat(KitchenSqlTests.TenantTables).Concat(TableSessionMigrationTests.TenantTables)
                .Concat(PaymentsAndCashMigrationTests.TenantTables).Order(),
            covered.Distinct().Order());
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public async Task ReadsAreLimitedToTheContextOrganization(string table)
    {
        await using (var withoutSession = fixture.CreateScope())
        {
            Assert.Equal(0, await CountAsync(withoutSession, table));
        }

        await using (var withoutOrganization = fixture.CreateScope(fixture.WithoutMemberships.Id))
        {
            Assert.Equal(0, await CountAsync(withoutOrganization, table));
        }

        foreach (var (tenant, foreign) in new[] { (fixture.A, fixture.B), (fixture.B, fixture.A) })
        {
            await using var scope = fixture.CreateScope(tenant);
            Assert.Equal(Tables[table].RowsPerTenant, await CountAsync(scope, table));
            Assert.Equal(Tables[table].RowsPerTenant, await CountAsync(scope, table, tenant));
            Assert.Equal(0, await CountAsync(scope, table, foreign));
        }
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public async Task MalformedOrganizationRevealsNothingEvenToAMember(string table)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        foreach (var malformed in new object[] { "", "not-a-guid", new byte[] { 1, 2, 3 } })
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                EXEC sys.sp_set_session_context N'NaacUserId', @userId;
                EXEC sys.sp_set_session_context N'NaacOrganizationId', @organizationId;
                SELECT COUNT(*) FROM dbo.[{table}];
                """;
            command.Parameters.AddWithValue("@userId", fixture.Administrator.Id);
            command.Parameters.AddWithValue("@organizationId", malformed);
            Assert.Equal(0, await command.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task SelectorModeReadsOnlyOwnMembershipsAndCannotChangeThem()
    {
        await using var scope = fixture.CreateScope(fixture.Administrator.Id);
        var memberships = await scope.Db.OrganizationMemberships.AsNoTracking().ToListAsync();
        Assert.Equal(
            new[] { fixture.A.AdministratorMembershipId, fixture.B.AdministratorMembershipId }.Order(),
            memberships.Select(item => item.MembershipId).Order());

        await RlsAssert.BlockedAsync(() => scope.Db.Database.ExecuteSqlAsync(
            $"UPDATE dbo.OrganizationMembership SET UpdatedAtUtc = SYSUTCDATETIME() WHERE UserId = {fixture.Administrator.Id}"));
        // This membership has no assignments, so no foreign key can reject the deletion first.
        await using var member = fixture.CreateScope(fixture.MemberOfB.Id);
        await RlsAssert.BlockedAsync(() => member.Db.Database.ExecuteSqlAsync(
            $"DELETE dbo.OrganizationMembership WHERE MembershipId = {fixture.B.OtherMembershipId}"));

        await using var outsider = fixture.CreateScope(fixture.WithoutMemberships.Id);
        await RlsAssert.BlockedAsync(() => outsider.Db.Database.ExecuteSqlAsync(
            $"INSERT dbo.OrganizationMembership (UserId, OrganizationId) VALUES ({fixture.WithoutMemberships.Id}, {fixture.A.OrganizationId})"));
    }

    [Fact]
    public async Task PlatformAdminWithoutMembershipIsLimitedToTheValidatedRouteTenantByRls()
    {
        await using var scope = fixture.CreateScope(fixture.WithoutMemberships.Id);
        Assert.Empty(await scope.Db.OrganizationMemberships.AsNoTracking().ToListAsync());

        var tenantContext = scope.TenantContext;
        var request = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        request.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.WithoutMemberships.Id.ToString())],
            authenticationType: "test"));
        request.Request.RouteValues["organizationId"] = fixture.A.OrganizationId.ToString();

        await new TenantContextMiddleware(_ => Task.CompletedTask).InvokeAsync(
            request,
            tenantContext,
            new PermissionResolver(scope.Db));

        Assert.Equal(StatusCodes.Status200OK, request.Response.StatusCode);
        Assert.Equal(fixture.WithoutMemberships.Id, tenantContext.UserId);
        Assert.Equal(fixture.A.OrganizationId, tenantContext.OrganizationId);
        Assert.Equal(1, await scope.Db.Restaurants.CountAsync(
            restaurant => restaurant.RestaurantId == fixture.A.RestaurantId));
        Assert.Equal(0, await scope.Db.Restaurants.CountAsync(
            restaurant => restaurant.RestaurantId == fixture.B.RestaurantId));
        Assert.Equal(0, await scope.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.Restaurant SET Name = N'Cross tenant changed' WHERE OrganizationId = {fixture.B.OrganizationId}"));

        await RlsAssert.BlockedAsync(() => scope.Db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT dbo.Restaurant (RestaurantId, OrganizationId, Name) VALUES ({Guid.NewGuid()}, {fixture.B.OrganizationId}, N'Cross tenant')"));
        Assert.Equal(1, await scope.Db.Restaurants.CountAsync(
            restaurant => restaurant.RestaurantId == fixture.A.RestaurantId));

        await using var otherTenant = fixture.CreateScope(fixture.WithoutMemberships.Id, fixture.B.OrganizationId);
        Assert.Equal("Restaurant", await otherTenant.Db.Restaurants
            .Where(restaurant => restaurant.RestaurantId == fixture.B.RestaurantId)
            .Select(restaurant => restaurant.Name)
            .SingleAsync());
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public async Task InsertsRequireTheContextOrganization(string table)
    {
        var insert = Tables[table].Insert;
        await using (var withoutOrganization = fixture.CreateScope(fixture.Administrator.Id))
        {
            await RlsAssert.BlockedAsync(() => ExecuteAsync(withoutOrganization, insert, fixture.B));
        }

        await using (var foreign = fixture.CreateScope(fixture.A))
        {
            await RlsAssert.BlockedAsync(() => ExecuteAsync(foreign, insert, fixture.B));
        }

        // The same statement succeeds with the right context.
        await using var owner = fixture.CreateScope(fixture.B);
        await using var transaction = await owner.Db.Database.BeginTransactionAsync();
        Assert.Equal(1, await ExecuteAsync(owner, insert, fixture.B));
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public async Task RowsCannotBeMovedToAnotherOrganization(string table)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        await using var transaction = await scope.Db.Database.BeginTransactionAsync();
        var id = Guid.NewGuid();
        Assert.Equal(1, await ExecuteAsync(scope, Tables[table].Insert, fixture.A, id));

        await RlsAssert.BlockedAsync(() => ExecuteAsync(scope, Tables[table].Move, fixture.B, id));
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public async Task ForeignRowsAreInvisibleToUpdatesAndDeletes(string table)
    {
        var filter = Tables[table].TenantFilter;
        var column = filter.Split(' ')[0];
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            // SQL Server does not raise an error here: filtered rows simply do not match.
            Assert.Equal(0, await ExecuteAsync(
                scope, $"UPDATE dbo.[{table}] SET {column} = {column} WHERE {filter}", fixture.B));
            Assert.Equal(0, await ExecuteAsync(
                scope, $"DELETE dbo.[{table}] WHERE {filter}", fixture.B));
        }

        await using var owner = fixture.CreateScope(fixture.B);
        Assert.Equal(Tables[table].RowsPerTenant, await CountAsync(owner, table));
    }

    [Fact]
    public async Task EntityFrameworkReportsForeignUpdatesAsConcurrencyFailures()
    {
        Restaurant foreign;
        await using (var owner = fixture.CreateScope(fixture.B))
        {
            foreign = await owner.Db.Restaurants.AsNoTracking().SingleAsync();
        }

        await using var scope = fixture.CreateScope(fixture.A);
        scope.Db.Attach(foreign);
        foreign.Name = "Changed from another organization";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => scope.Db.SaveChangesAsync());
    }

    [Fact]
    public async Task ReusedPooledConnectionNeverKeepsThePreviousTenant()
    {
        var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            MaxPoolSize = 1,
            ApplicationName = "Naac single connection pool"
        }.ConnectionString;
        await using var services = TenantFixture.CreateServices(connectionString);
        var userId = fixture.Administrator.Id;
        var sessions = new HashSet<short>();

        for (var iteration = 0; iteration < 25; iteration++)
        {
            foreach (var (user, tenant) in new (Guid?, SeededTenant?)[]
            {
                (userId, fixture.A), (userId, fixture.B), (null, null), (userId, fixture.A), (userId, null)
            })
            {
                await using var scope = new TenantScope(services, user, tenant?.OrganizationId);
                Assert.Equal(
                    tenant is null ? [] : new[] { tenant.RestaurantId },
                    await scope.Db.Restaurants.Select(item => item.RestaurantId).ToArrayAsync());
                Assert.Equal((user, tenant?.OrganizationId), await ReadContextAsync(scope.Db));
                sessions.Add(await scope.Db.Database
                    .SqlQueryRaw<short>("SELECT @@SPID AS Value")
                    .SingleAsync());

                // A failed command must not leave its context behind either.
                await RlsAssert.BlockedAsync(() =>
                    ExecuteAsync(scope, Tables["Restaurant"].Insert, tenant == fixture.A ? fixture.B : fixture.A));
            }
        }

        // One session proves that every step really reused the same physical connection.
        Assert.Single(sessions);
    }

    [Fact]
    public async Task ConcurrentScopesSharingAPoolStayIsolated()
    {
        var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            MaxPoolSize = 4,
            ApplicationName = "Naac shared pool"
        }.ConnectionString;
        await using var services = TenantFixture.CreateServices(connectionString);

        await Parallel.ForEachAsync(Enumerable.Range(0, 300), async (index, _) =>
        {
            var tenant = (index % 3) switch { 0 => fixture.A, 1 => fixture.B, _ => null };
            await using var scope = new TenantScope(
                services, fixture.Administrator.Id, tenant?.OrganizationId);
            Assert.Equal(
                tenant is null ? [] : new[] { tenant.RestaurantId },
                await scope.Db.Restaurants.Select(item => item.RestaurantId).ToArrayAsync(CancellationToken.None));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterceptorClearsAContextLeftOnTheConnection(bool asynchronous)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var dirtyContext = new TenantContext();
        dirtyContext.SetUser(fixture.Administrator.Id);
        dirtyContext.SetValidatedOrganization(fixture.A.OrganizationId);
        await new TenantSessionContextInterceptor(dirtyContext).ConnectionOpenedAsync(connection, null!);
        await using var db = new NaacDbContext(
            new DbContextOptionsBuilder<NaacDbContext>().UseSqlServer(connection).Options);
        Assert.Equal(1, await db.Restaurants.CountAsync());

        var clean = new TenantSessionContextInterceptor(new TenantContext());
        if (asynchronous)
        {
            await clean.ConnectionOpenedAsync(connection, null!);
        }
        else
        {
            clean.ConnectionOpened(connection, null!);
        }

        Assert.Equal((null, null), await ReadContextAsync(db));
        Assert.Equal(0, await db.Restaurants.CountAsync());
    }

    [Fact]
    public async Task ConnectionIsClosedWhenTheContextCannotBeSet()
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var interceptor = new TenantSessionContextInterceptor(new TenantContext());

        await Assert.ThrowsAnyAsync<Exception>(() => interceptor.ConnectionOpenedAsync(
            connection, null!, new CancellationToken(canceled: true)));

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void MultipleActiveResultSetsAreRejected()
    {
        var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            MultipleActiveResultSets = true
        }.ConnectionString;

        Assert.Throws<InvalidOperationException>(() => TenantFixture.CreateServices(connectionString));
    }

    private static async Task<(Guid? UserId, Guid? OrganizationId)> ReadContextAsync(NaacDbContext db)
    {
        var values = await db.Database.SqlQueryRaw<Guid?>(
            """
            SELECT CAST(SESSION_CONTEXT(N'NaacUserId') AS uniqueidentifier) AS Value
            UNION ALL
            SELECT CAST(SESSION_CONTEXT(N'NaacOrganizationId') AS uniqueidentifier)
            """).ToListAsync();
        return (values[0], values[1]);
    }

    private async Task<int> CountAsync(TenantScope scope, string table, SeededTenant? tenant = null)
    {
        var where = tenant is null ? string.Empty : $" WHERE {Tables[table].TenantFilter}";
        var sql = $"SELECT COUNT(*) AS Value FROM dbo.[{table}]{where}";
        return await scope.Db.Database
            .SqlQueryRaw<int>(sql, Parameters(tenant ?? fixture.A, Guid.Empty))
            .SingleAsync();
    }

    private Task<int> ExecuteAsync(TenantScope scope, string sql, SeededTenant target, Guid? id = null) =>
        scope.Db.Database.ExecuteSqlRawAsync(sql, Parameters(target, id ?? Guid.NewGuid()));

    private object[] Parameters(SeededTenant tenant, Guid id) =>
    [
        new SqlParameter("@id", id),
        new SqlParameter("@org", tenant.OrganizationId),
        new SqlParameter("@restaurant", tenant.RestaurantId),
        new SqlParameter("@branch", tenant.BranchId),
        new SqlParameter("@category", tenant.CategoryId),
        new SqlParameter("@product", tenant.ProductId),
        new SqlParameter("@spare", tenant.SpareProductId),
        new SqlParameter("@group", tenant.GroupId),
        new SqlParameter("@option", tenant.OptionId),
        new SqlParameter("@role", tenant.RoleId),
        new SqlParameter("@membership", tenant.OtherMembershipId),
        new SqlParameter("@city", fixture.CityId),
        new SqlParameter("@newUser", fixture.WithoutMemberships.Id)
    ];

    private sealed record TableSql(
        int RowsPerTenant,
        string Insert,
        string Move,
        string TenantFilter = "OrganizationId = @org");
}
