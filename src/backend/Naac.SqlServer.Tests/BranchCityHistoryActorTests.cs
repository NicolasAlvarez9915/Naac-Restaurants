using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class BranchCityHistoryActorTests : IAsyncLifetime
{
    private const string Constraint = "FK_BranchCityHistory_AspNetUsers_ChangedByUserId";
    private readonly TenantFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();

    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task HistoryAllowsNullOrExistingActorAndBlocksInvalidReferencesAndDeletion()
    {
        await using var scope = _fixture.CreateScope(_fixture.A);
        var db = scope.Db;
        var history = db.BranchCityHistory.Where(h => h.BranchId == _fixture.A.BranchId);
        Assert.Null((await history.AsNoTracking().SingleAsync()).ChangedByUserId);

        // This identity has no memberships or other dependent rows that could block deletion.
        var actor = _fixture.WithoutMemberships.Id;
        Assert.Equal(1, await history.ExecuteUpdateAsync(s => s.SetProperty(h => h.ChangedByUserId, actor)));
        var missing = Guid.NewGuid();
        await AssertActorViolationAsync(() =>
            history.ExecuteUpdateAsync(s => s.SetProperty(h => h.ChangedByUserId, missing)));
        await AssertActorViolationAsync(() => db.Users.Where(u => u.Id == actor).ExecuteDeleteAsync());
        Assert.True(await db.Users.AnyAsync(u => u.Id == actor));
        Assert.Equal(actor, (await history.AsNoTracking().SingleAsync()).ChangedByUserId);
    }

    [Fact]
    public async Task ReapplyingConstraintRejectsPreexistingOrphanWithoutChangingHistoryOrRls()
    {
        await using var migrationScope = _fixture.CreateScope();
        var database = migrationScope.Db.Database;
        var migrator = migrationScope.Db.GetService<IMigrator>();
        const string previous = "20261224080003_NAAC013A_TenantRowLevelSecurity";
        await migrator.MigrateAsync(previous);

        await using var scope = _fixture.CreateScope(_fixture.B);
        var history = scope.Db.BranchCityHistory.Where(h => h.BranchId == _fixture.B.BranchId);
        var orphan = Guid.NewGuid();
        Assert.Equal(1, await history.ExecuteUpdateAsync(s => s.SetProperty(h => h.ChangedByUserId, orphan)));
        Assert.Empty(await migrationScope.Db.BranchCityHistory.AsNoTracking().ToListAsync());

        await AssertActorViolationAsync(() => migrator.MigrateAsync("NAAC020AFix01_BranchCityHistoryActor"));
        Assert.Equal(previous, (await database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(0, await database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM sys.foreign_keys WHERE name = {Constraint}").SingleAsync());
        Assert.Equal(1, await history.CountAsync(h => h.ChangedByUserId == orphan));
        // Downgraded to NAAC-013A: neither the actor fix nor the catalog is installed.
        Assert.Equal(26, await database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.security_predicates p " +
            "JOIN sys.security_policies s ON s.object_id = p.object_id WHERE s.is_enabled = 1").SingleAsync());
    }

    private static async Task AssertActorViolationAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<SqlException>(action);
        Assert.Equal(547, error.Number);
        Assert.Contains(Constraint, error.Message);
    }
}
