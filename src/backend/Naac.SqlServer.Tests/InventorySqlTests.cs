using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class InventoryFixture : IAsyncLifetime
{
    public TenantFixture Tenants { get; } = new();
    public Guid Gram { get; private set; }
    public Guid Kilo { get; private set; }

    public async Task InitializeAsync()
    {
        await Tenants.InitializeAsync();
        await using (var global = Tenants.CreateScope())
        {
            var units = await global.Db.UnitsOfMeasure.ToDictionaryAsync(x => x.Code, x => x.UnitOfMeasureId);
            Gram = units["G"];
            Kilo = units["KG"];
        }

        foreach (var t in new[] { Tenants.A, Tenants.B })
        {
            await using var scope = Tenants.CreateScope(t);
            var restaurant = new Restaurant { OrganizationId = t.OrganizationId, Name = "Destination" };
            scope.Db.Restaurants.Add(restaurant);
            await scope.Db.SaveChangesAsync();
            scope.Db.Branches.Add(new Branch
            {
                OrganizationId = t.OrganizationId, RestaurantId = restaurant.RestaurantId, BranchId = t.SpareProductId,
                CityId = Tenants.CityId, Name = "Destination", Address = "Test"
            });
            await scope.Db.SaveChangesAsync();
            foreach (var (table, statement) in InventorySqlTests.Statements)
            {
                await Execute(scope, statement.Insert, t, t.ProductId);
                if (table == "InventoryItem") await Execute(scope, statement.Insert, t, t.SpareProductId);
            }
        }
    }

    public Task DisposeAsync() => Tenants.DisposeAsync();

    // Reuse fixture GUIDs in independent key spaces so every cross-tenant statement has valid parents.
    public Task<int> Execute(TenantScope scope, string sql, SeededTenant t, Guid id) =>
        scope.Db.Database.ExecuteSqlRawAsync(sql,
            new SqlParameter("@org", t.OrganizationId), new SqlParameter("@restaurant", t.RestaurantId),
            new SqlParameter("@branch", t.BranchId), new SqlParameter("@destination", t.SpareProductId),
            new SqlParameter("@product", t.ProductId), new SqlParameter("@id", id),
            new SqlParameter("@actor", Tenants.Administrator.Id), new SqlParameter("@g", Gram),
            new SqlParameter("@kg", Kilo));
}

public sealed class InventorySqlTests(InventoryFixture fixture) : IClassFixture<InventoryFixture>
{
    private TenantFixture Tenants => fixture.Tenants;
    internal static readonly Dictionary<string, (string Insert, string Move)> Statements = new()
    {
        ["InventoryItem"] = ("""
            INSERT dbo.InventoryItem (OrganizationId,InventoryItemId,Name,ItemKind,BaseUnitOfMeasureId,Status,
                CreatedAtUtc,UpdatedAtUtc,CreatedByUserId,UpdatedByUserId)
            VALUES (@org,@id,'Item',1,@g,1,SYSUTCDATETIME(),SYSUTCDATETIME(),@actor,@actor)
            """, "OrganizationId=@org WHERE InventoryItemId=@id"),
        ["InventoryItemUnit"] = ("""
            INSERT dbo.InventoryItemUnit (OrganizationId,InventoryItemId,UnitOfMeasureId,BaseQuantityPerUnit,CreatedAtUtc,UpdatedAtUtc)
            VALUES (@org,@id,@kg,1000.000000001,SYSUTCDATETIME(),SYSUTCDATETIME())
            """, "OrganizationId=@org, InventoryItemId=@destination WHERE InventoryItemId=@id"),
        ["ProductInventoryTracking"] = ("""
            INSERT dbo.ProductInventoryTracking (OrganizationId,RestaurantId,ProductId,TrackingMode,UpdatedAtUtc,UpdatedByUserId)
            VALUES (@org,@restaurant,@id,1,SYSUTCDATETIME(),@actor)
            """, "OrganizationId=@org, RestaurantId=@restaurant, ProductId=@destination WHERE ProductId=@id"),
        ["InventoryRecipe"] = ("""
            INSERT dbo.InventoryRecipe (OrganizationId,RestaurantId,InventoryRecipeId,ProductId,VersionNumber,Status,Name,
                CreatedAtUtc,CreatedByUserId)
            VALUES (@org,@restaurant,@id,@id,1,1,'Recipe',SYSUTCDATETIME(),@actor)
            """, "OrganizationId=@org, RestaurantId=@restaurant, ProductId=@destination WHERE InventoryRecipeId=@id"),
        ["InventoryRecipeLine"] = ("""
            INSERT dbo.InventoryRecipeLine (OrganizationId,InventoryRecipeId,InventoryRecipeLineId,InventoryItemId,
                UnitOfMeasureId,Quantity,DisplayOrder)
            VALUES (@org,@product,@id,@id,@g,0.000001,0)
            """, "OrganizationId=@org, InventoryRecipeId=@product, InventoryItemId=@destination WHERE InventoryRecipeLineId=@id"),
        ["InventoryBalance"] = ("""
            INSERT dbo.InventoryBalance (OrganizationId,BranchId,InventoryItemId,UpdatedAtUtc)
            VALUES (@org,@branch,@id,SYSUTCDATETIME())
            """, "OrganizationId=@org, BranchId=@branch, InventoryItemId=@destination WHERE InventoryItemId=@id"),
        ["InventoryTransfer"] = ("""
            INSERT dbo.InventoryTransfer (OrganizationId,InventoryTransferId,SourceBranchId,DestinationBranchId,Status,
                ReasonCode,CreatedAtUtc,CreatedByUserId)
            VALUES (@org,@id,@branch,@destination,1,'RESTOCK',SYSUTCDATETIME(),@actor)
            """, "OrganizationId=@org, SourceBranchId=@branch, DestinationBranchId=@destination WHERE InventoryTransferId=@id"),
        ["InventoryTransferLine"] = ("""
            INSERT dbo.InventoryTransferLine (OrganizationId,InventoryTransferId,InventoryTransferLineId,
                InventoryItemId,RequestedBaseQuantity)
            VALUES (@org,@product,@id,@id,1)
            """, "OrganizationId=@org, InventoryTransferId=@product, InventoryItemId=@destination WHERE InventoryTransferLineId=@id"),
        ["InventoryTransferStatusHistory"] = ("""
            INSERT dbo.InventoryTransferStatusHistory (OrganizationId,InventoryTransferStatusHistoryId,InventoryTransferId,
                ToStatus,ChangedAtUtc,ChangedByUserId)
            VALUES (@org,@id,@product,1,SYSUTCDATETIME(),@actor)
            """, "OrganizationId=@org, InventoryTransferId=@product WHERE InventoryTransferStatusHistoryId=@id"),
        ["InventoryMovement"] = ("""
            INSERT dbo.InventoryMovement (OrganizationId,InventoryMovementId,BranchId,InventoryItemId,MovementType,
                EnteredQuantity,EnteredUnitOfMeasureId,BaseQuantity,Direction,ReasonCode,OccurredAtUtc,ActorUserId,IdempotencyKey)
            VALUES (@org,@id,@branch,@id,1,1,@g,1,1,'INITIAL_STOCK',SYSUTCDATETIME(),@actor,@id)
            """, "OrganizationId=@org, BranchId=@branch, InventoryItemId=@destination WHERE InventoryMovementId=@id")
    };

    public static IEnumerable<string> TenantTables => Statements.Keys;
    public static TheoryData<string> Tables => new(TenantTables);

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task InventoryRequiresTheCorrectContextForReadsAndWrites(string table)
    {
        var a = Tenants.A;
        var b = Tenants.B;
        var (insert, move) = Statements[table];
        Guid NewId(SeededTenant tenant) => table == "InventoryItem" ? Guid.NewGuid() : tenant.SpareProductId;
        var select = $"SELECT OrganizationId AS Value FROM dbo.[{table}]";
        var update = $"UPDATE dbo.[{table}] SET OrganizationId=OrganizationId";
        await using (var empty = Tenants.CreateScope())
        {
            Assert.Empty(await empty.Db.Database.SqlQueryRaw<Guid>(select).ToListAsync());
            Assert.Equal(0, await empty.Db.Database.ExecuteSqlRawAsync(update));
            await RlsAssert.BlockedAsync(() => fixture.Execute(empty, insert, b, NewId(b)));
        }
        foreach (var t in new[] { a, b })
        {
            await using var owner = Tenants.CreateScope(t);
            var rows = await owner.Db.Database.SqlQueryRaw<Guid>(select).ToListAsync();
            Assert.Equal(table == "InventoryItem" ? 2 : 1, rows.Count);
            Assert.All(rows, id => Assert.Equal(t.OrganizationId, id));
        }
        await using var scope = Tenants.CreateScope(a);
        Assert.Equal(0, await fixture.Execute(scope, update + " WHERE OrganizationId=@org", b, Guid.Empty));
        Assert.Equal(0, await fixture.Execute(scope, $"DELETE dbo.[{table}] WHERE OrganizationId=@org", b, Guid.Empty));
        await RlsAssert.BlockedAsync(() => fixture.Execute(scope, insert, b, NewId(b)));
        await using var transaction = await scope.Db.Database.BeginTransactionAsync();
        var id = NewId(a);
        Assert.Equal(1, await fixture.Execute(scope, insert, a, id));
        await RlsAssert.BlockedAsync(() => fixture.Execute(scope, $"UPDATE dbo.[{table}] SET {move}", b, id));
    }

    [Fact]
    public async Task ForeignKeysRejectMismatchedResourcesAndProtectHistory()
    {
        await using var scope = Tenants.CreateScope(Tenants.A);
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var other = Tenants.B.ProductId;
        var restaurant = await db.Branches.Where(x => x.BranchId == Tenants.A.SpareProductId)
            .Select(x => x.RestaurantId).SingleAsync();
        await Reject(db, $"UPDATE dbo.InventoryRecipe SET RestaurantId={restaurant}");
        await Reject(db, $"UPDATE dbo.ProductInventoryTracking SET RestaurantId={restaurant}");
        await Reject(db, $"UPDATE dbo.ProductInventoryTracking SET TrackingMode=2, DirectInventoryItemId={other}");
        await Reject(db, $"UPDATE dbo.InventoryRecipeLine SET InventoryRecipeId={other}");
        await Reject(db, $"UPDATE dbo.InventoryRecipeLine SET InventoryItemId={other}");
        await Reject(db, $"UPDATE dbo.InventoryBalance SET BranchId={Tenants.B.BranchId}");
        await Reject(db, $"UPDATE dbo.InventoryBalance SET InventoryItemId={other}");
        await Reject(db, $"UPDATE dbo.InventoryTransfer SET DestinationBranchId={Tenants.B.BranchId}");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET InventoryTransferId={other}");
        await Reject(db, $"UPDATE dbo.InventoryTransferStatusHistory SET InventoryTransferId={other}");
        await Reject(db, $"UPDATE dbo.InventoryMovement SET ActorUserId={Guid.NewGuid()}");
        await Reject(db, $"UPDATE dbo.InventoryMovement SET InventoryTransferLineId={other}");
        Assert.Null((await db.InventoryMovements.AsNoTracking().SingleAsync()).InventoryTransferLineId);
        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            UPDATE dbo.InventoryMovement SET MovementType=6,Direction=2,ReasonCode='TRANSFER_OUT',
                InventoryTransferLineId={Tenants.A.ProductId}
            """));
        await Reject(db, $"DELETE dbo.InventoryTransferLine");
        await Reject(db, $"DELETE dbo.InventoryTransfer");
        await Reject(db, $"DELETE dbo.InventoryRecipe");
        await Reject(db, $"DELETE dbo.InventoryItem WHERE InventoryItemId={Tenants.A.ProductId}");
    }

    [Fact]
    public async Task QuantitiesReasonsTransitionsAndDefaultsAreEnforced()
    {
        await using var scope = Tenants.CreateScope(Tenants.A);
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var unit = await db.InventoryItemUnits.SingleAsync();
        Assert.True(unit.IsActive);
        Assert.Equal(1000.000000001m, unit.BaseQuantityPerUnit);
        Assert.Equal(0.000001m, (await db.InventoryRecipeLines.SingleAsync()).Quantity);
        Assert.Equal(0m, (await db.InventoryBalances.SingleAsync()).OnHandBaseQuantity);
        await Reject(db, $"UPDATE dbo.InventoryItemUnit SET BaseQuantityPerUnit=0");
        await Reject(db, $"UPDATE dbo.ProductInventoryTracking SET TrackingMode=2");
        await Reject(db, $"UPDATE dbo.ProductInventoryTracking SET DirectInventoryItemId={Tenants.A.ProductId}");
        await Reject(db, $"UPDATE dbo.InventoryRecipe SET VersionNumber=0");
        await Reject(db, $"UPDATE dbo.InventoryRecipe SET Status=2");
        await Reject(db, $"UPDATE dbo.InventoryRecipeLine SET Quantity=0");
        await Reject(db, $"UPDATE dbo.InventoryRecipeLine SET DisplayOrder=-1");
        await Reject(db, $"UPDATE dbo.InventoryBalance SET OnHandBaseQuantity=-0.000001");
        await Reject(db, $"UPDATE dbo.InventoryMovement SET EnteredQuantity=0");
        await Reject(db, $"UPDATE dbo.InventoryMovement SET BaseQuantity=-1");
        await Reject(db, $"UPDATE dbo.InventoryMovement SET ReasonCode='DAMAGE',ReasonText=' '");
        await Reject(db, $"UPDATE dbo.InventoryTransfer SET SourceBranchId=DestinationBranchId");
        await Reject(db, $"UPDATE dbo.InventoryTransfer SET Status=2");
        await Reject(db, $"UPDATE dbo.InventoryTransfer SET ReasonCode='OTHER'");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET RequestedBaseQuantity=0");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET DispatchedBaseQuantity=0");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET ReceivedBaseQuantity=1");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET DispatchedBaseQuantity=2,ReceivedBaseQuantity=0");
        await Reject(db, $"UPDATE dbo.InventoryTransferLine SET DiscrepancyCode='OTHER'");
        await Reject(db, $"UPDATE dbo.InventoryTransferStatusHistory SET FromStatus=2,ToStatus=4");
        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            UPDATE dbo.InventoryTransferLine SET DispatchedBaseQuantity=2,ReceivedBaseQuantity=0,DiscrepancyCode='SHORTAGE'
            """));
    }

    [Fact]
    public async Task VersionsAndIdempotencyAreUniqueWithinTheirScope()
    {
        await using var scope = Tenants.CreateScope(Tenants.A);
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var t = Tenants.A;
        var actor = Tenants.Administrator.Id;
        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            UPDATE dbo.InventoryRecipe SET Status=2,ActivatedAtUtc=SYSUTCDATETIME(),ActivatedByUserId={actor}
            """));
        FormattableString Recipe(int version, int status) => $"""
            INSERT dbo.InventoryRecipe (OrganizationId,RestaurantId,InventoryRecipeId,ProductId,VersionNumber,
                Status,Name,CreatedAtUtc,CreatedByUserId,ActivatedAtUtc,ActivatedByUserId)
            VALUES ({t.OrganizationId},{t.RestaurantId},NEWID(),{t.ProductId},{version},{status},'Next',
                SYSUTCDATETIME(),{actor},CASE WHEN {status}=2 THEN SYSUTCDATETIME() END,
                CASE WHEN {status}=2 THEN {actor} END)
            """;
        await Reject(db, Recipe(1, 1), 2601);
        await Reject(db, Recipe(2, 2), 2601);
        Assert.Equal(1, await db.Database.ExecuteSqlAsync(Recipe(2, 1)));
        await Reject(db, $"""
            INSERT dbo.InventoryMovement (OrganizationId,InventoryMovementId,BranchId,InventoryItemId,MovementType,
                EnteredQuantity,EnteredUnitOfMeasureId,BaseQuantity,Direction,ReasonCode,OccurredAtUtc,ActorUserId,IdempotencyKey)
            SELECT OrganizationId,NEWID(),BranchId,InventoryItemId,MovementType,EnteredQuantity,EnteredUnitOfMeasureId,
                BaseQuantity,Direction,ReasonCode,OccurredAtUtc,ActorUserId,IdempotencyKey FROM dbo.InventoryMovement
            """, 2601);
        await Reject(db, $"""
            INSERT dbo.InventoryTransferLine (OrganizationId,InventoryTransferId,InventoryTransferLineId,InventoryItemId,RequestedBaseQuantity)
            SELECT OrganizationId,InventoryTransferId,NEWID(),InventoryItemId,1 FROM dbo.InventoryTransferLine
            """, 2601);
        await Reject(db, $"""
            INSERT dbo.InventoryRecipeLine (OrganizationId,InventoryRecipeId,InventoryRecipeLineId,InventoryItemId,UnitOfMeasureId,Quantity,DisplayOrder)
            SELECT OrganizationId,InventoryRecipeId,NEWID(),InventoryItemId,UnitOfMeasureId,1,1 FROM dbo.InventoryRecipeLine
            """, 2601);
    }

    private static async Task Reject(Naac.Persistence.NaacDbContext db, FormattableString sql, int number = 547)
    {
        var ex = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlAsync(sql));
        Assert.Equal(number, ex.Number);
    }
}
