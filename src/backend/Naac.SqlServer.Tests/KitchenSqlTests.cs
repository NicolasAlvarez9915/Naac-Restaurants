using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class KitchenSqlTests(TenantFixture fixture)
{
    internal static readonly string[] TenantTables =
    [
        "KitchenStation", "KitchenRoute", "KitchenRound", "KitchenTicket", "KitchenTicketLine",
        "OrderLineInventoryReservation", "OrderLineInventoryReservationHistory"
    ];

    [Fact]
    public async Task KitchenStationUsesTenantFiltersAndBlocksForeignTenantWrites()
    {
        var stationA = Guid.NewGuid();
        var stationB = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.KitchenStations.Add(NewStation(fixture.A, stationA, "A-LINE"));
            await scope.Db.SaveChangesAsync();
        }
        await using (var scope = fixture.CreateScope(fixture.B))
        {
            scope.Db.KitchenStations.Add(NewStation(fixture.B, stationB, "B-LINE"));
            await scope.Db.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal([stationA], await scope.Db.KitchenStations.AsNoTracking()
                .Select(station => station.KitchenStationId).ToArrayAsync());
            await RlsAssert.BlockedAsync(() => scope.Db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.KitchenStation (KitchenStationId,OrganizationId,RestaurantId,BranchId,Code,Name,
                    IsActive,IsDefault,DisplayOrder,CreatedAtUtc,UpdatedAtUtc,CreatedByUserId,UpdatedByUserId)
                VALUES (@id,@org,@restaurant,@branch,'CROSS','Cross tenant',1,0,0,
                    SYSUTCDATETIME(),SYSUTCDATETIME(),@actor,@actor)
                """,
                new SqlParameter("@id", Guid.NewGuid()),
                new SqlParameter("@org", fixture.B.OrganizationId),
                new SqlParameter("@restaurant", fixture.B.RestaurantId),
                new SqlParameter("@branch", fixture.B.BranchId),
                new SqlParameter("@actor", fixture.Administrator.Id)));
        }
        await using (var scope = fixture.CreateScope(fixture.B))
        {
            Assert.Equal([stationB], await scope.Db.KitchenStations.AsNoTracking()
                .Select(station => station.KitchenStationId).ToArrayAsync());
        }
        await using (var scope = fixture.CreateScope())
        {
            Assert.Empty(await scope.Db.KitchenStations.AsNoTracking().ToArrayAsync());
        }
    }

    [Fact]
    public async Task InventoryReservationQuantityCannotExceedOnHandOrBecomeNegative()
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;
        var itemId = Guid.NewGuid();
        db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = itemId,
            Name = "Reservation range test",
            ItemKind = InventoryItemKind.Ingredient,
            BaseUnitOfMeasureId = Guid.Parse("00000000-0000-0000-0000-000000030001"),
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        db.InventoryBalances.Add(new InventoryBalance
        {
            OrganizationId = fixture.A.OrganizationId,
            BranchId = fixture.A.BranchId,
            InventoryItemId = itemId,
            OnHandBaseQuantity = 5,
            UpdatedAtUtc = now
        });
        await db.SaveChangesAsync();
        Assert.Equal(0m, await db.InventoryBalances.AsNoTracking()
            .Where(balance => balance.InventoryItemId == itemId)
            .Select(balance => balance.ReservedBaseQuantity).SingleAsync());

        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.InventoryBalance SET ReservedBaseQuantity=5
            WHERE OrganizationId={fixture.A.OrganizationId} AND BranchId={fixture.A.BranchId}
                AND InventoryItemId={itemId}
            """));
        await RejectAsync(db, $"""
            UPDATE dbo.InventoryBalance SET ReservedBaseQuantity=5.000001
            WHERE OrganizationId={fixture.A.OrganizationId} AND BranchId={fixture.A.BranchId}
                AND InventoryItemId={itemId}
            """);
        await RejectAsync(db, $"""
            UPDATE dbo.InventoryBalance SET ReservedBaseQuantity=-0.000001
            WHERE OrganizationId={fixture.A.OrganizationId} AND BranchId={fixture.A.BranchId}
                AND InventoryItemId={itemId}
            """);
        await transaction.RollbackAsync();
    }

    private KitchenStation NewStation(SeededTenant tenant, Guid stationId, string code)
    {
        var now = DateTime.UtcNow;
        return new KitchenStation
        {
            KitchenStationId = stationId,
            OrganizationId = tenant.OrganizationId,
            RestaurantId = tenant.RestaurantId,
            BranchId = tenant.BranchId,
            Code = code,
            Name = code,
            IsActive = true,
            IsDefault = false,
            DisplayOrder = 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        };
    }

    private static async Task RejectAsync(Naac.Persistence.NaacDbContext db, FormattableString sql)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlAsync(sql));
        Assert.Equal(547, exception.Number);
    }
}
