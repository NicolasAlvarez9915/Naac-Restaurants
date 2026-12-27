using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrderSqlTests(OrderSqlFixture orders) : IClassFixture<OrderSqlFixture>
{
    private TenantFixture Tenants => orders.Tenants;
    private IReadOnlyDictionary<Guid, OrderSqlFixture.SeededOrder> Orders => orders.Orders;
    private static readonly Dictionary<string, string> OrganizationSelects = new()
    {
        ["Customer"] = "SELECT OrganizationId AS Value FROM dbo.Customer",
        ["CustomerConsent"] = "SELECT OrganizationId AS Value FROM dbo.CustomerConsent",
        ["BranchOrderCounter"] = "SELECT OrganizationId AS Value FROM dbo.BranchOrderCounter",
        ["Order"] = "SELECT OrganizationId AS Value FROM dbo.[Order]",
        ["OrderLine"] = "SELECT OrganizationId AS Value FROM dbo.OrderLine",
        ["OrderLineModifier"] = "SELECT OrganizationId AS Value FROM dbo.OrderLineModifier",
        ["OrderStatusHistory"] = "SELECT OrganizationId AS Value FROM dbo.OrderStatusHistory",
        ["OrderLineStatusHistory"] = "SELECT OrganizationId AS Value FROM dbo.OrderLineStatusHistory",
        ["OrderDeliveryCorrection"] = "SELECT OrganizationId AS Value FROM dbo.OrderDeliveryCorrection",
        ["OrderDiscount"] = "SELECT OrganizationId AS Value FROM dbo.OrderDiscount",
        ["OrderDiscountHistory"] = "SELECT OrganizationId AS Value FROM dbo.OrderDiscountHistory"
    };
    private static readonly Dictionary<string, string> OrganizationUpdates = new()
    {
        ["Customer"] = "UPDATE dbo.Customer SET OrganizationId=@next WHERE OrganizationId=@current",
        ["CustomerConsent"] = "UPDATE dbo.CustomerConsent SET OrganizationId=@next WHERE OrganizationId=@current",
        ["BranchOrderCounter"] = "UPDATE dbo.BranchOrderCounter SET OrganizationId=@next WHERE OrganizationId=@current",
        ["Order"] = "UPDATE dbo.[Order] SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderLine"] = "UPDATE dbo.OrderLine SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderLineModifier"] = "UPDATE dbo.OrderLineModifier SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderStatusHistory"] = "UPDATE dbo.OrderStatusHistory SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderLineStatusHistory"] = "UPDATE dbo.OrderLineStatusHistory SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderDeliveryCorrection"] = "UPDATE dbo.OrderDeliveryCorrection SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderDiscount"] = "UPDATE dbo.OrderDiscount SET OrganizationId=@next WHERE OrganizationId=@current",
        ["OrderDiscountHistory"] = "UPDATE dbo.OrderDiscountHistory SET OrganizationId=@next WHERE OrganizationId=@current"
    };

    public static string[] TenantTables =>
    [
        "Customer", "CustomerConsent", "BranchOrderCounter", "Order", "OrderLine",
        "OrderLineModifier", "OrderStatusHistory", "OrderLineStatusHistory", "OrderDeliveryCorrection",
        "OrderDiscount", "OrderDiscountHistory"
    ];

    [Fact]
    public async Task AllOrderTablesAreIsolatedByTenantForReadsAndWrites()
    {
        await using (var noTenant = Tenants.CreateScope())
        {
            foreach (var table in TenantTables)
            {
                Assert.Empty(await ReadOrganizations(noTenant, table));
                Assert.Equal(0, await UpdateRows(noTenant, table, Tenants.A.OrganizationId));
            }
        }

        foreach (var tenant in new[] { Tenants.A, Tenants.B })
        {
            await using var owner = Tenants.CreateScope(tenant);
            foreach (var table in TenantTables)
            {
                var rows = await ReadOrganizations(owner, table);
                var expectedRows = table == "OrderLine" ? 2 : 1;
                Assert.Equal(Enumerable.Repeat(tenant.OrganizationId, expectedRows), rows);
            }
        }

        await using var a = Tenants.CreateScope(Tenants.A);
        foreach (var table in TenantTables)
        {
            Assert.Equal(0, await UpdateRows(a, table, Tenants.B.OrganizationId));
            Assert.DoesNotContain(Tenants.B.OrganizationId, await ReadOrganizations(a, table));
        }
    }

    [Fact]
    public async Task DefaultsChecksAndHistoricalReferencesAreEnforced()
    {
        await using var scope = Tenants.CreateScope(Tenants.A);
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var order = Orders[Tenants.A.OrganizationId];

        Assert.Equal(CustomerStatus.Active,
            await db.Customers.Where(customer => customer.CustomerId == order.CustomerId)
                .Select(customer => customer.Status).SingleAsync());
        Assert.Equal(2L, await db.BranchOrderCounters.Where(counter => counter.BranchId == Tenants.A.BranchId)
            .Select(counter => counter.NextOrderNumber).SingleAsync());
        Assert.Equal(OrderStatus.Open,
            await db.Orders.Where(row => row.OrderId == order.OrderId).Select(row => row.Status).SingleAsync());
        Assert.Equal(OrderPaymentStatus.Unpaid,
            await db.Orders.Where(row => row.OrderId == order.OrderId).Select(row => row.PaymentStatus).SingleAsync());
        Assert.Equal(OrderLineStatus.Open,
            await db.OrderLines.Where(row => row.OrderLineId == order.OrderLineId)
                .Select(row => row.Status).SingleAsync());

        await Reject(db, $"UPDATE dbo.Customer SET Status=3 WHERE CustomerId={order.CustomerId}");
        await Reject(db, $"UPDATE dbo.CustomerConsent SET Purpose=3");
        await Reject(db, $"UPDATE dbo.BranchOrderCounter SET NextOrderNumber=0");
        await Reject(db, $"UPDATE dbo.[Order] SET Channel=3 WHERE OrderId={order.OrderId}");
        await Reject(db, $"UPDATE dbo.[Order] SET Status=5 WHERE OrderId={order.OrderId}");
        await Reject(db, $"UPDATE dbo.[Order] SET SubtotalAmount=-1 WHERE OrderId={order.OrderId}");
        await Reject(db, $"UPDATE dbo.OrderLine SET Quantity=1000 WHERE OrderLineId={order.OrderLineId}");
        await Reject(db, $"UPDATE dbo.OrderLine SET UnitAmount=-1 WHERE OrderLineId={order.OrderLineId}");
        await Reject(db, $"UPDATE dbo.OrderLineModifier SET UnitAmount=-0.01");
        await Reject(db, $"UPDATE dbo.OrderStatusHistory SET ToStatus=5");
        await Reject(db, $"UPDATE dbo.OrderLineStatusHistory SET ToStatus=7");
        await Reject(db, $"UPDATE dbo.OrderStatusHistory SET ToStatus=2");
        await Reject(db, $"UPDATE dbo.OrderLineStatusHistory SET ToStatus=3");
        await Reject(db, $"UPDATE dbo.OrderStatusHistory SET ToStatus=4,ReasonCode=NULL");
        await Reject(db, $"UPDATE dbo.OrderLineStatusHistory SET ToStatus=6,ReasonCode='OTHER',ReasonText=' '");

        Assert.True(await db.OrderStatusHistory.AnyAsync(row =>
            row.OrderId == order.OrderId && row.FromStatus == null && row.ToStatus == OrderStatus.Open));
        Assert.True(await db.OrderLineStatusHistory.AnyAsync(row =>
            row.OrderLineId == order.OrderLineId && row.FromStatus == null && row.ToStatus == OrderLineStatus.Open));

        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            INSERT dbo.[Order] (OrderId,OrganizationId,RestaurantId,BranchId,OrderNumber,Channel,CustomerId,
                CurrencyCode,SubtotalAmount,TotalAmount,IdempotencyKey,RequestHash,CreatedAtUtc,UpdatedAtUtc,CreatedByUserId)
            VALUES (NEWID(),{Tenants.A.OrganizationId},{Tenants.A.RestaurantId},{Tenants.A.BranchId},2,1,NULL,
                DEFAULT,DEFAULT,DEFAULT,NEWID(),0x0000000000000000000000000000000000000000000000000000000000000000,
                SYSUTCDATETIME(),SYSUTCDATETIME(),{Tenants.Administrator.Id})
            """));
        var guest = await db.Orders.OrderByDescending(row => row.OrderNumber).FirstAsync();
        Assert.Null(guest.CustomerId);
        Assert.Equal("COP", guest.CurrencyCode);
        Assert.Equal(0m, guest.SubtotalAmount);
        Assert.Equal(0m, guest.TotalAmount);
        Assert.Equal(OrderChannel.Counter, guest.Channel);
        Assert.Equal(OrderPaymentStatus.Unpaid, guest.PaymentStatus);
    }

    [Fact]
    public async Task DeliveryCorrectionsAreTenantIsolatedAndInventoryCannotReferenceAnotherTenantCorrection()
    {
        var correctionA = Orders[Tenants.A.OrganizationId].OrderDeliveryCorrectionId;
        var correctionB = Orders[Tenants.B.OrganizationId].OrderDeliveryCorrectionId;
        var foreignOrder = Orders[Tenants.B.OrganizationId];
        var foreignReplacementLineId = Guid.NewGuid();
        await using (var foreignScope = Tenants.CreateScope(Tenants.B))
        {
            foreignScope.Db.OrderLines.Add(new OrderLine
            {
                OrderLineId = foreignReplacementLineId,
                OrganizationId = Tenants.B.OrganizationId,
                RestaurantId = Tenants.B.RestaurantId,
                BranchId = Tenants.B.BranchId,
                OrderId = foreignOrder.OrderId,
                ProductId = Tenants.B.ProductId,
                ProductVariantId = Tenants.B.VariantId,
                ProductNameSnapshot = "Foreign replacement",
                VariantNameSnapshot = "Large",
                Quantity = 1,
                UnitAmount = 0,
                LineTotalAmount = 0,
                CreatedAtUtc = DateTime.UtcNow
            });
            await foreignScope.Db.SaveChangesAsync();
        }

        await using var scope = Tenants.CreateScope(Tenants.A);
        Assert.Equal(
            [correctionA],
            await scope.Db.OrderDeliveryCorrections.Select(row => row.OrderDeliveryCorrectionId).ToArrayAsync());
        Assert.DoesNotContain(
            correctionB,
            await scope.Db.OrderDeliveryCorrections.Select(row => row.OrderDeliveryCorrectionId).ToArrayAsync());

        await RlsAssert.BlockedAsync(() => scope.Db.Database.ExecuteSqlAsync($"""
            INSERT dbo.OrderDeliveryCorrection
                (OrderDeliveryCorrectionId, OrganizationId, RestaurantId, BranchId, OrderId,
                 OriginalOrderLineId, ReplacementOrderLineId, ActualDeliveredProductId,
                 ActualDeliveredProductNameSnapshot, Quantity, ReasonCode, IdempotencyKey,
                 RequestHash, CreatedAtUtc, CreatedByUserId)
            VALUES
                (NEWID(), {Tenants.B.OrganizationId}, {Tenants.B.RestaurantId}, {Tenants.B.BranchId},
                 {foreignOrder.OrderId}, {foreignOrder.OrderLineId}, {foreignReplacementLineId},
                 {Tenants.B.SpareProductId}, N'Unexpected product', 1, 'RESTAURANT_DELIVERY_ERROR',
                 NEWID(), {new byte[32]}, SYSUTCDATETIME(), {Tenants.Administrator.Id})
            """));

        var unit = await scope.Db.UnitsOfMeasure.SingleAsync(item => item.Code == "EA");
        var inventoryItemId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        scope.Db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = Tenants.A.OrganizationId,
            InventoryItemId = inventoryItemId,
            Name = "Correction fixture",
            ItemKind = InventoryItemKind.Ingredient,
            BaseUnitOfMeasureId = unit.UnitOfMeasureId,
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = Tenants.Administrator.Id,
            UpdatedByUserId = Tenants.Administrator.Id
        });
        scope.Db.InventoryMovements.Add(new InventoryMovement
        {
            OrganizationId = Tenants.A.OrganizationId,
            InventoryMovementId = Guid.NewGuid(),
            BranchId = Tenants.A.BranchId,
            InventoryItemId = inventoryItemId,
            MovementType = InventoryMovementType.SaleConsumption,
            EnteredQuantity = 1,
            EnteredUnitOfMeasureId = unit.UnitOfMeasureId,
            BaseQuantity = 1,
            Direction = InventoryDirection.Outbound,
            ReasonCode = "SALE_CONSUMPTION",
            OccurredAtUtc = now,
            ActorUserId = Tenants.Administrator.Id,
            IdempotencyKey = Guid.NewGuid(),
            OrderDeliveryCorrectionId = correctionA,
            CorrectionMovementPurpose = CorrectionMovementPurpose.ReverseExpectedConsumption
        });
        await scope.Db.SaveChangesAsync();

        var rejected = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            scope.Db.Database.ExecuteSqlAsync($"""
                INSERT dbo.InventoryMovement
                    (OrganizationId, InventoryMovementId, BranchId, InventoryItemId, MovementType,
                     EnteredQuantity, EnteredUnitOfMeasureId, BaseQuantity, Direction, ReasonCode,
                     OccurredAtUtc, ActorUserId, IdempotencyKey, OrderDeliveryCorrectionId,
                     CorrectionMovementPurpose)
                VALUES
                    ({Tenants.A.OrganizationId}, NEWID(), {Tenants.A.BranchId}, {inventoryItemId}, 3,
                     1, {unit.UnitOfMeasureId}, 1, 2, 'SALE_CONSUMPTION', SYSUTCDATETIME(),
                     {Tenants.Administrator.Id}, NEWID(), {correctionB}, 1)
                """));
        Assert.Equal(547, rejected.Number);
    }

    [Fact]
    public async Task DeliveryCorrectionCannotUseOneOrderLineAsBothOriginalAndReplacement()
    {
        var seededOrder = Orders[Tenants.A.OrganizationId];
        await using var scope = Tenants.CreateScope(Tenants.A);
        scope.Db.OrderDeliveryCorrections.Add(new OrderDeliveryCorrection
        {
            OrderDeliveryCorrectionId = Guid.NewGuid(),
            OrganizationId = Tenants.A.OrganizationId,
            RestaurantId = Tenants.A.RestaurantId,
            BranchId = Tenants.A.BranchId,
            OrderId = seededOrder.OrderId,
            OriginalOrderLineId = seededOrder.OrderLineId,
            ReplacementOrderLineId = seededOrder.OrderLineId,
            ActualDeliveredProductId = Tenants.A.SpareProductId,
            ActualDeliveredProductNameSnapshot = "Unexpected product",
            Quantity = 1,
            ReasonCode = "RESTAURANT_DELIVERY_ERROR",
            IdempotencyKey = Guid.NewGuid(),
            RequestHash = new byte[32],
            CreatedAtUtc = DateTime.UtcNow,
            CreatedByUserId = Tenants.Administrator.Id
        });

        var exception = await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(
            () => scope.Db.SaveChangesAsync());
        var sqlException = Assert.IsType<Microsoft.Data.SqlClient.SqlException>(exception.InnerException);
        Assert.Equal(547, sqlException.Number);
        Assert.Contains("CK_OrderDeliveryCorrection_DistinctLines", sqlException.Message);
    }

    private static Task<Guid[]> ReadOrganizations(TenantScope scope, string table) =>
        scope.Db.Database.SqlQueryRaw<Guid>(OrganizationSelects[table]).ToArrayAsync();

    private static Task<int> UpdateRows(
        TenantScope scope,
        string table,
        Guid organizationId) =>
        scope.Db.Database.ExecuteSqlRawAsync(
            OrganizationUpdates[table],
            new Microsoft.Data.SqlClient.SqlParameter("@next", organizationId),
            new Microsoft.Data.SqlClient.SqlParameter("@current", organizationId));

    private static async Task Reject(Naac.Persistence.NaacDbContext db, FormattableString sql)
    {
        var exception = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(
            () => db.Database.ExecuteSqlAsync(sql));
        Assert.Equal(547, exception.Number);
    }

}

public sealed class OrderSqlFixture : IAsyncLifetime
{
    public TenantFixture Tenants { get; } = new();
    public Dictionary<Guid, SeededOrder> Orders { get; } = [];

    public async Task InitializeAsync()
    {
        await Tenants.InitializeAsync();
        foreach (var tenant in new[] { Tenants.A, Tenants.B })
        {
            var customer = new Customer
            {
                CustomerId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                DisplayName = "Customer",
                Email = "customer@example.test",
                Status = CustomerStatus.Active,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            };
            var order = new Order
            {
                OrderId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderNumber = 1,
                Channel = OrderChannel.Counter,
                CustomerId = customer.CustomerId,
                IdempotencyKey = Guid.NewGuid(),
                RequestHash = new byte[32],
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
                CreatedByUserId = Tenants.Administrator.Id
            };
            var line = new OrderLine
            {
                OrderLineId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderId = order.OrderId,
                ProductId = tenant.ProductId,
                ProductVariantId = tenant.VariantId,
                ProductNameSnapshot = "Soup",
                VariantNameSnapshot = "Large",
                Quantity = 1,
                UnitAmount = 12000.50m,
                LineTotalAmount = 12000.50m,
                CreatedAtUtc = DateTime.UtcNow
            };
            var replacementLine = new OrderLine
            {
                OrderLineId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderId = order.OrderId,
                ProductId = tenant.ProductId,
                ProductVariantId = tenant.VariantId,
                ProductNameSnapshot = "Soup replacement",
                VariantNameSnapshot = "Large",
                Quantity = 1,
                UnitAmount = 0,
                LineTotalAmount = 0,
                CreatedAtUtc = DateTime.UtcNow
            };
            var consent = new CustomerConsent
            {
                CustomerConsentId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                CustomerId = customer.CustomerId,
                Purpose = CustomerConsentPurpose.Profile,
                PolicyVersion = "privacy-1",
                Action = CustomerConsentAction.Granted,
                Channel = CustomerConsentChannel.Web,
                RecordedAtUtc = DateTime.UtcNow
            };
            var counter = new BranchOrderCounter
            {
                OrganizationId = tenant.OrganizationId,
                BranchId = tenant.BranchId,
                NextOrderNumber = 2
            };
            var modifier = new OrderLineModifier
            {
                OrderLineModifierId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                OrderId = order.OrderId,
                OrderLineId = line.OrderLineId,
                ProductId = tenant.ProductId,
                ModifierGroupId = tenant.GroupId,
                ModifierOptionId = tenant.OptionId,
                GroupNameSnapshot = "Sides",
                OptionNameSnapshot = "Bread",
                UnitAmount = 0
            };
            var orderHistory = new OrderStatusHistory
            {
                OrderStatusHistoryId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                OrderId = order.OrderId,
                FromStatus = null,
                ToStatus = OrderStatus.Open,
                ChangedByUserId = Tenants.Administrator.Id,
                ChangedAtUtc = DateTime.UtcNow
            };
            var lineHistory = new OrderLineStatusHistory
            {
                OrderLineStatusHistoryId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                OrderId = order.OrderId,
                OrderLineId = line.OrderLineId,
                FromStatus = null,
                ToStatus = OrderLineStatus.Open,
                ChangedByUserId = Tenants.Administrator.Id,
                ChangedAtUtc = DateTime.UtcNow
            };
            var correction = new OrderDeliveryCorrection
            {
                OrderDeliveryCorrectionId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderId = order.OrderId,
                OriginalOrderLineId = line.OrderLineId,
                ReplacementOrderLineId = replacementLine.OrderLineId,
                ActualDeliveredProductId = tenant.SpareProductId,
                ActualDeliveredProductNameSnapshot = "Unexpected product",
                Quantity = line.Quantity,
                ReasonCode = "RESTAURANT_DELIVERY_ERROR",
                IdempotencyKey = Guid.NewGuid(),
                RequestHash = new byte[32],
                CreatedAtUtc = DateTime.UtcNow,
                CreatedByUserId = Tenants.Administrator.Id
            };
            var discount = new OrderDiscount
            {
                OrderDiscountId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderId = order.OrderId,
                Percentage = 5m,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
                CreatedByUserId = Tenants.Administrator.Id,
                UpdatedByUserId = Tenants.Administrator.Id
            };
            var discountHistory = new OrderDiscountHistory
            {
                OrderDiscountHistoryId = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                RestaurantId = tenant.RestaurantId,
                BranchId = tenant.BranchId,
                OrderId = order.OrderId,
                OrderDiscountId = discount.OrderDiscountId,
                EventType = OrderDiscountHistoryEventType.Applied,
                NewPercentage = discount.Percentage,
                DiscountAmountDelta = 0m,
                OccurredAtUtc = DateTime.UtcNow,
                ActorUserId = Tenants.Administrator.Id
            };

            await using var scope = Tenants.CreateScope(tenant);
            scope.Db.AddRange(
                customer, consent, counter, order, line, replacementLine, modifier, orderHistory, lineHistory,
                correction, discount, discountHistory);
            await scope.Db.SaveChangesAsync();
            Assert.Equal(1, await scope.Db.OrderDeliveryCorrections.CountAsync());
            Orders[tenant.OrganizationId] = new(
                customer.CustomerId,
                order.OrderId,
                line.OrderLineId,
                replacementLine.OrderLineId,
                correction.OrderDeliveryCorrectionId);
        }
    }

    public Task DisposeAsync() => Tenants.DisposeAsync();

    public sealed record SeededOrder(
        Guid CustomerId,
        Guid OrderId,
        Guid OrderLineId,
        Guid ReplacementOrderLineId,
        Guid OrderDeliveryCorrectionId);
}
