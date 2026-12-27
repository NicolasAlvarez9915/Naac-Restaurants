using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class TableSessionApiTests(TenantFixture fixture) : IAsyncLifetime
{
    private static readonly string[] Permissions =
    [
        "tables.read", "tables.manage", "tables.open_session", "tables.move_session",
        "tables.request_bill", "tables.close_session", "tables.mark_clean", "tables.split_bill",
        "orders.read", "orders.create", "orders.cancel_unserved_lines", "orders.correct_delivery_error",
        "payments.record", "discounts.apply"
    ];

    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);
    private readonly List<string> _addedPermissions = [];
    private readonly HashSet<Guid> _tableIds = [];
    private readonly HashSet<Guid> _sessionIds = [];
    private readonly HashSet<Guid> _orderKeys = [];
    private readonly HashSet<Guid> _correctionKeys = [];
    private readonly HashSet<Guid> _scopeRoleIds = [];
    private readonly HashSet<Guid> _extraBranchIds = [];
    private readonly HashSet<Guid> _extraRestaurantIds = [];
    private HttpClient _client = null!;
    private Guid _productId;
    private bool _previousPublicationEnabled;
    private AvailabilityStatus _previousAvailability;

    public async Task InitializeAsync()
    {
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var role = await db.OrganizationRoles.SingleAsync(item => item.RoleId == fixture.A.RoleId);
            foreach (var permission in Permissions)
            {
                if (await db.OrganizationRolePermissions.AnyAsync(grant =>
                    grant.RoleId == role.RoleId && grant.PermissionKey == permission))
                    continue;

                db.OrganizationRolePermissions.Add(new OrganizationRolePermission
                {
                    RoleId = role.RoleId,
                    PermissionKey = permission
                });
                _addedPermissions.Add(permission);
            }

            var publication = await db.BranchProducts.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId);
            _previousPublicationEnabled = publication.IsEnabled;
            _previousAvailability = publication.AvailabilityStatus;
            publication.IsEnabled = true;
            publication.AvailabilityStatus = AvailabilityStatus.Available;

            var now = DateTime.UtcNow;
            _productId = Guid.NewGuid();
            db.Products.Add(new Product
            {
                ProductId = _productId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CategoryId = fixture.A.CategoryId,
                Name = "Table test item",
                DisplayOrder = 999,
                Status = CatalogStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            db.BranchProducts.Add(new BranchProduct
            {
                BranchProductId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                ProductId = _productId,
                IsEnabled = true,
                AvailabilityStatus = AvailabilityStatus.Available,
                UpdatedAtUtc = now
            });
            db.BranchPrices.Add(new BranchPrice
            {
                BranchPriceId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                ProductId = _productId,
                Amount = 1500m,
                ValidFromUtc = now.AddMinutes(-1),
                CreatedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        _client = await _factory.LoginAsync(fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var orderKeys = _orderKeys.ToArray();
            var orders = orderKeys.Length == 0
                ? []
                : await db.Orders.Where(order => order.OrganizationId == fixture.A.OrganizationId
                    && order.BranchId == fixture.A.BranchId
                    && order.CreatedByUserId == fixture.Administrator.Id
                    && orderKeys.Contains(order.IdempotencyKey))
                    .ToListAsync();
            var orderIds = orders.Select(order => order.OrderId).ToArray();
            var corrections = _correctionKeys.Count == 0
                ? []
                : await db.OrderDeliveryCorrections.Where(correction =>
                    correction.OrganizationId == fixture.A.OrganizationId
                    && _correctionKeys.Contains(correction.IdempotencyKey))
                    .ToListAsync();
            var correctionIds = corrections.Select(correction => correction.OrderDeliveryCorrectionId).ToArray();
            var correctionMovementIds = correctionIds.Length == 0
                ? []
                : await db.InventoryMovements.Where(movement =>
                    movement.OrganizationId == fixture.A.OrganizationId
                    && movement.OrderDeliveryCorrectionId.HasValue
                    && correctionIds.Contains(movement.OrderDeliveryCorrectionId.Value))
                    .Select(movement => movement.InventoryMovementId)
                    .ToArrayAsync();
            var lineIds = orderIds.Length == 0
                ? []
                : await db.OrderLines.Where(line => line.OrganizationId == fixture.A.OrganizationId
                    && orderIds.Contains(line.OrderId))
                    .Select(line => line.OrderLineId)
                    .ToArrayAsync();
            var paymentAllocations = lineIds.Length == 0
                ? []
                : await db.PaymentAllocations.Where(allocation =>
                    allocation.OrganizationId == fixture.A.OrganizationId
                    && orderIds.Contains(allocation.OrderId)
                    && lineIds.Contains(allocation.OrderLineId))
                    .ToListAsync();
            var paymentIds = paymentAllocations.Select(allocation => allocation.PaymentId).Distinct().ToArray();
            var sessionIds = _sessionIds.ToHashSet();
            if (_tableIds.Count > 0)
            {
                var sessionsForTables = await db.TableSessions.Where(session =>
                        session.OrganizationId == fixture.A.OrganizationId
                        && _tableIds.Contains(session.DiningTableId))
                    .Select(session => session.TableSessionId)
                    .ToArrayAsync();
                sessionIds.UnionWith(sessionsForTables);
            }
            var sessionIdArray = sessionIds.ToArray();
            var tableIds = _tableIds.ToArray();
            var auditSubjectIds = orderIds.Concat(lineIds).Concat(correctionIds)
                .Concat(correctionMovementIds).ToArray();

            var scopeRoleIds = _scopeRoleIds.ToArray();
            if (scopeRoleIds.Length > 0)
            {
                db.MembershipRoleAssignments.RemoveRange(db.MembershipRoleAssignments.Where(assignment =>
                    assignment.OrganizationId == fixture.A.OrganizationId
                    && scopeRoleIds.Contains(assignment.RoleId)));
                db.OrganizationRolePermissions.RemoveRange(db.OrganizationRolePermissions.Where(grant =>
                    scopeRoleIds.Contains(grant.RoleId)));
                db.OrganizationRoles.RemoveRange(db.OrganizationRoles.Where(role =>
                    scopeRoleIds.Contains(role.RoleId)));
            }
            var extraBranchIds = _extraBranchIds.ToArray();
            if (extraBranchIds.Length > 0)
            {
                db.BranchCityHistory.RemoveRange(db.BranchCityHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId
                    && extraBranchIds.Contains(history.BranchId)));
                db.Branches.RemoveRange(db.Branches.Where(branch =>
                    branch.OrganizationId == fixture.A.OrganizationId
                    && extraBranchIds.Contains(branch.BranchId)));
            }
            var extraRestaurantIds = _extraRestaurantIds.ToArray();
            if (extraRestaurantIds.Length > 0)
            {
                db.Restaurants.RemoveRange(db.Restaurants.Where(restaurant =>
                    restaurant.OrganizationId == fixture.A.OrganizationId
                    && extraRestaurantIds.Contains(restaurant.RestaurantId)));
            }

            if (auditSubjectIds.Length > 0)
            {
                db.OrganizationAuditEvents.RemoveRange(db.OrganizationAuditEvents.Where(audit =>
                    audit.OrganizationId == fixture.A.OrganizationId
                    && auditSubjectIds.Contains(audit.SubjectId)));
            }
            if (correctionMovementIds.Length > 0)
            {
                db.InventoryMovements.RemoveRange(db.InventoryMovements.Where(movement =>
                    correctionMovementIds.Contains(movement.InventoryMovementId)));
            }
            db.OrderDeliveryCorrections.RemoveRange(corrections);
            db.PaymentAllocations.RemoveRange(paymentAllocations);
            db.CashMovements.RemoveRange(db.CashMovements.Where(movement =>
                movement.OrganizationId == fixture.A.OrganizationId
                && movement.PaymentId.HasValue
                && paymentIds.Contains(movement.PaymentId.Value)));
            db.Payments.RemoveRange(db.Payments.Where(payment =>
                payment.OrganizationId == fixture.A.OrganizationId
                && paymentIds.Contains(payment.PaymentId)));
            if (orderIds.Length > 0)
            {
                db.OrderLineModifiers.RemoveRange(db.OrderLineModifiers.Where(modifier =>
                    modifier.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(modifier.OrderId)));
                db.OrderLineStatusHistory.RemoveRange(db.OrderLineStatusHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(history.OrderId)));
                db.OrderStatusHistory.RemoveRange(db.OrderStatusHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(history.OrderId)));
                db.OrderDiscountHistory.RemoveRange(db.OrderDiscountHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(history.OrderId)));
                db.OrderDiscounts.RemoveRange(db.OrderDiscounts.Where(discount =>
                    discount.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(discount.OrderId)));
                db.OrderLines.RemoveRange(db.OrderLines.Where(line => orderIds.Contains(line.OrderId)));
                db.Orders.RemoveRange(orders);
            }
            if (sessionIdArray.Length > 0)
            {
                db.TableBillLineHistory.RemoveRange(db.TableBillLineHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId
                    && sessionIdArray.Contains(history.TableSessionId)));
                db.TableBillLines.RemoveRange(db.TableBillLines.Where(line =>
                    line.OrganizationId == fixture.A.OrganizationId
                    && sessionIdArray.Contains(line.TableSessionId)));
                db.TableSessionOrders.RemoveRange(db.TableSessionOrders.Where(link =>
                    link.OrganizationId == fixture.A.OrganizationId
                    && sessionIdArray.Contains(link.TableSessionId)));
                db.TableSessionHistory.RemoveRange(db.TableSessionHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId
                    && sessionIdArray.Contains(history.TableSessionId)));
                db.TableBills.RemoveRange(db.TableBills.Where(bill =>
                    bill.OrganizationId == fixture.A.OrganizationId
                    && sessionIdArray.Contains(bill.TableSessionId)));
            }
            if (tableIds.Length > 0)
            {
                db.DiningTableStatusHistory.RemoveRange(db.DiningTableStatusHistory.Where(history =>
                    history.OrganizationId == fixture.A.OrganizationId
                    && tableIds.Contains(history.DiningTableId)));
            }
            db.TableSessions.RemoveRange(db.TableSessions.Where(session =>
                session.OrganizationId == fixture.A.OrganizationId
                && (sessionIdArray.Contains(session.TableSessionId) || tableIds.Contains(session.DiningTableId))));
            db.DiningTables.RemoveRange(db.DiningTables.Where(table =>
                table.OrganizationId == fixture.A.OrganizationId && tableIds.Contains(table.DiningTableId)));
            if (_productId != Guid.Empty)
            {
                db.BranchPrices.RemoveRange(db.BranchPrices.Where(price =>
                    price.OrganizationId == fixture.A.OrganizationId && price.ProductId == _productId));
                db.BranchProducts.RemoveRange(db.BranchProducts.Where(publication =>
                    publication.OrganizationId == fixture.A.OrganizationId
                    && publication.ProductId == _productId));
                db.Products.RemoveRange(db.Products.Where(product =>
                    product.OrganizationId == fixture.A.OrganizationId && product.ProductId == _productId));
            }

            var publication = await db.BranchProducts.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId);
            publication.IsEnabled = _previousPublicationEnabled;
            publication.AvailabilityStatus = _previousAvailability;
            db.OrganizationRolePermissions.RemoveRange(db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && _addedPermissions.Contains(grant.PermissionKey)));
            await db.SaveChangesAsync();
        }

        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task TableLifecycleAndDineInOrdersKeepAssignmentsAtomic()
    {
        var table = await CreateTableAsync();
        var tableId = table.GetProperty("diningTableId").GetGuid();
        _tableIds.Add(tableId);
        var oldVersion = table.GetProperty("version").GetBytesFromBase64();
        using (var updated = await _client.PutAsJsonAsync(
            $"{Tables(fixture.A)}/{table.GetProperty("diningTableId").GetGuid()}",
            new { code = "EDITED", name = " Main ", capacity = 5, expectedVersion = oldVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var json = await JsonDocument.ParseAsync(await updated.Content.ReadAsStreamAsync());
            table = json.RootElement.Clone();
        }

        using (var stale = await _client.PutAsJsonAsync(
            $"{Tables(fixture.A)}/{table.GetProperty("diningTableId").GetGuid()}",
            new { code = "stale", name = "Stale", capacity = 5, expectedVersion = oldVersion }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }

        var currentVersion = table.GetProperty("version").GetBytesFromBase64();
        using (var outOfService = await _client.PostAsJsonAsync(
            $"{Tables(fixture.A)}/{tableId}/out-of-service",
            new { expectedVersion = currentVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, outOfService.StatusCode);
            using var json = await JsonDocument.ParseAsync(await outOfService.Content.ReadAsStreamAsync());
            table = json.RootElement.Clone();
        }
        using (var rejectedClean = await _client.PostAsJsonAsync(
            $"{Tables(fixture.A)}/{tableId}/mark-clean",
            new { expectedVersion = table.GetProperty("version").GetBytesFromBase64() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, rejectedClean.StatusCode);
        }
        using (var rejectedOpen = await _client.PostAsJsonAsync(
            $"{Tables(fixture.A)}/{tableId}/sessions",
            new { expectedVersion = table.GetProperty("version").GetBytesFromBase64() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, rejectedOpen.StatusCode);
        }
        using (var restored = await _client.PostAsJsonAsync(
            $"{Tables(fixture.A)}/{tableId}/restore-service",
            new { expectedVersion = table.GetProperty("version").GetBytesFromBase64() }))
        {
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            using var json = await JsonDocument.ParseAsync(await restored.Content.ReadAsStreamAsync());
            table = json.RootElement.Clone();
        }

        var expectedTableVersion = table.GetProperty("version").GetBytesFromBase64();
        var opens = await Task.WhenAll(
            _client.PostAsJsonAsync($"{Tables(fixture.A)}/{tableId}/sessions",
                new { expectedVersion = expectedTableVersion }),
            _client.PostAsJsonAsync($"{Tables(fixture.A)}/{tableId}/sessions",
                new { expectedVersion = expectedTableVersion }));
        var opened = Assert.Single(opens, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(opens, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in opens.Where(response => response != opened))
            response.Dispose();
        using (opened)
        using (var sessionJson = await JsonDocument.ParseAsync(await opened.Content.ReadAsStreamAsync()))
        {
            var session = sessionJson.RootElement;
            var sessionId = session.GetProperty("tableSessionId").GetGuid();
            _sessionIds.Add(sessionId);
            Assert.Equal("Active", session.GetProperty("status").GetString());
            Assert.Equal((short)1, session.GetProperty("primaryTableBillNumber").GetInt16());

            var sessionVersion = session.GetProperty("version").GetBytesFromBase64();
            using (var requestBill = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/request-bill",
                new { expectedSessionVersion = sessionVersion }))
            {
                Assert.Equal(HttpStatusCode.OK, requestBill.StatusCode);
            }
            using (var repeatedBill = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/request-bill",
                new { expectedSessionVersion = sessionVersion }))
            {
                Assert.Equal(HttpStatusCode.OK, repeatedBill.StatusCode);
            }

            var orderKey = Guid.NewGuid();
            var dineInRequest = DineInOrderRequest(orderKey, sessionId, 2);
            _orderKeys.Add(orderKey);
            using var orderResponse = await _client.PostAsJsonAsync(Orders(fixture.A), dineInRequest);
            Assert.Equal(HttpStatusCode.Created, orderResponse.StatusCode);
            using var orderJson = await JsonDocument.ParseAsync(await orderResponse.Content.ReadAsStreamAsync());
            var order = orderJson.RootElement;
            var orderId = order.GetProperty("orderId").GetGuid();
            var orderLineId = Assert.Single(order.GetProperty("lines").EnumerateArray())
                .GetProperty("orderLineId").GetGuid();
            Assert.Equal("DineIn", order.GetProperty("channel").GetString());
            Assert.Equal(sessionId, order.GetProperty("tableSessionId").GetGuid());
            using (var orderDetail = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}"))
            {
                Assert.Equal(HttpStatusCode.OK, orderDetail.StatusCode);
                using var detailJson = await JsonDocument.ParseAsync(await orderDetail.Content.ReadAsStreamAsync());
                Assert.Equal(sessionId, detailJson.RootElement.GetProperty("tableSessionId").GetGuid());
            }

            using (var replay = await _client.PostAsJsonAsync(Orders(fixture.A), dineInRequest))
            {
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                using var replayJson = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
                Assert.Equal(orderId, replayJson.RootElement.GetProperty("orderId").GetGuid());
            }
            await using (var scope = fixture.CreateScope(fixture.A))
            {
                Assert.Equal(1, await scope.Db.TableSessionOrders.CountAsync(link => link.OrderId == orderId));
                Assert.Equal(1, await scope.Db.TableBillLines.CountAsync(line => line.OrderId == orderId));
            }

            var secondTable = await CreateTableAsync();
            var secondTableId = secondTable.GetProperty("diningTableId").GetGuid();
            _tableIds.Add(secondTableId);
            var secondSession = await OpenSessionAsync(secondTableId, secondTable.GetProperty("version").GetBytesFromBase64());
            using (var conflictingReplay = await _client.PostAsJsonAsync(
                Orders(fixture.A), DineInOrderRequest(orderKey, secondSession.SessionId, 2)))
            {
                Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
            }

            using (var missingSession = await _client.PostAsJsonAsync(
                Orders(fixture.A), DineInOrderRequest(Guid.NewGuid(), null, 1)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, missingSession.StatusCode);
            }
            using (var counterWithSession = await _client.PostAsJsonAsync(
                Orders(fixture.A), new
                {
                    channel = "Counter",
                    tableSessionId = sessionId,
                    idempotencyKey = Guid.NewGuid(),
                    lines = new[]
                    {
                        new { productId = _productId, productVariantId = (Guid?)null, quantity = 1, note = (string?)null, modifierOptionIds = Array.Empty<Guid>() }
                    }
                }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, counterWithSession.StatusCode);
            }

            var counterKey = Guid.NewGuid();
            _orderKeys.Add(counterKey);
            using (var counter = await _client.PostAsJsonAsync(Orders(fixture.A), CounterOrderRequest(counterKey)))
            {
                Assert.Equal(HttpStatusCode.Created, counter.StatusCode);
                using var counterJson = await JsonDocument.ParseAsync(await counter.Content.ReadAsStreamAsync());
                Assert.Equal(JsonValueKind.Null, counterJson.RootElement.GetProperty("tableSessionId").ValueKind);
                Assert.Equal("Counter", counterJson.RootElement.GetProperty("channel").GetString());
                var counterOrderId = counterJson.RootElement.GetProperty("orderId").GetGuid();
                await using var scope = fixture.CreateScope(fixture.A);
                Assert.Empty(await scope.Db.TableSessionOrders.Where(link => link.OrderId == counterOrderId).ToListAsync());
                Assert.Empty(await scope.Db.TableBillLines.Where(line => line.OrderId == counterOrderId).ToListAsync());
            }

            using (var contextResponse = await _client.GetAsync($"{Branch(fixture.A)}/tables/context"))
            {
                Assert.Equal(HttpStatusCode.OK, contextResponse.StatusCode);
                using var contextJson = await JsonDocument.ParseAsync(await contextResponse.Content.ReadAsStreamAsync());
                var tableContext = contextJson.RootElement.GetProperty("tables").EnumerateArray()
                    .Single(item => item.GetProperty("diningTableId").GetGuid() == tableId);
                var activeSession = tableContext.GetProperty("activeSession");
                Assert.Equal("Active", activeSession.GetProperty("status").GetString());
                Assert.Single(activeSession.GetProperty("orders").EnumerateArray());
                var bill = Assert.Single(activeSession.GetProperty("openBills").EnumerateArray());
                Assert.Equal(3000m, bill.GetProperty("totalAmount").GetDecimal());
                Assert.Equal(1, bill.GetProperty("lines").GetArrayLength());
                Assert.False(bill.GetProperty("lines")[0].TryGetProperty("customerId", out _));
                Assert.Equal(2, bill.GetProperty("lines")[0].GetProperty("quantity").GetInt32());
            }

            using (var cancel = await _client.PostAsJsonAsync(
                $"{Orders(fixture.A)}/{orderId}/lines/{orderLineId}/cancel",
                new { reasonCode = "CUSTOMER_REQUEST", reasonText = (string?)null }))
            {
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            }
            await using (var scope = fixture.CreateScope(fixture.A))
            {
                Assert.Empty(await scope.Db.TableBillLines.Where(line => line.OrderId == orderId).ToListAsync());
                var removal = await scope.Db.TableBillLineHistory.SingleAsync(history =>
                    history.OrderId == orderId
                    && history.OrderLineId == orderLineId
                    && history.EventType == TableBillLineHistoryEventType.QuantityReduced);
                Assert.Equal(TableBillLineHistoryEventType.QuantityReduced, removal.EventType);
                Assert.Equal(2, removal.Quantity);
            }

            byte[] latestSessionVersion;
            await using (var scope = fixture.CreateScope(fixture.A))
            {
                var currentSession = await scope.Db.TableSessions.SingleAsync(item =>
                    item.TableSessionId == sessionId);
                latestSessionVersion = currentSession.Version;
            }
            using (var close = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/close",
                new { expectedSessionVersion = latestSessionVersion }))
            {
                Assert.Equal(HttpStatusCode.OK, close.StatusCode);
                using var closeJson = await JsonDocument.ParseAsync(await close.Content.ReadAsStreamAsync());
                Assert.Equal("Closed", closeJson.RootElement.GetProperty("status").GetString());
                Assert.Equal("Cleaning", closeJson.RootElement.GetProperty("diningTableStatus").GetString());
                var cleaningVersion = closeJson.RootElement.GetProperty("diningTableVersion").GetBytesFromBase64();
                using var markClean = await _client.PostAsJsonAsync(
                    $"{Tables(fixture.A)}/{tableId}/mark-clean",
                    new { expectedVersion = cleaningVersion });
                Assert.Equal(HttpStatusCode.OK, markClean.StatusCode);
            }

            await using (var scope = fixture.CreateScope(fixture.A))
            {
                Assert.Equal(1, await scope.Db.TableSessionHistory.CountAsync(history =>
                    history.TableSessionId == sessionId
                    && history.EventType == TableSessionHistoryEventType.BillRequested));
                Assert.Equal(1, await scope.Db.TableSessionHistory.CountAsync(history =>
                    history.TableSessionId == sessionId
                    && history.EventType == TableSessionHistoryEventType.Reactivated));
                Assert.Equal(1, await scope.Db.TableSessionHistory.CountAsync(history =>
                    history.TableSessionId == sessionId
                    && history.EventType == TableSessionHistoryEventType.Closed));
                Assert.Equal(1, await scope.Db.TableBillLineHistory.CountAsync(history =>
                    history.OrderId == orderId
                    && history.EventType == TableBillLineHistoryEventType.Assigned));
            }
        }
    }

    [Fact]
    public async Task MoveUsesExpectedVersionsAndChangesBothTablesTogether()
    {
        var source = await CreateTableAsync();
        var destination = await CreateTableAsync();
        var sourceId = source.GetProperty("diningTableId").GetGuid();
        var destinationId = destination.GetProperty("diningTableId").GetGuid();
        _tableIds.Add(sourceId);
        _tableIds.Add(destinationId);
        var session = await OpenSessionAsync(sourceId, source.GetProperty("version").GetBytesFromBase64());

        using (var move = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{session.SessionId}/move",
            new
            {
                destinationDiningTableId = destinationId,
                expectedSessionVersion = session.Version,
                expectedSourceTableVersion = session.TableVersion,
                expectedDestinationTableVersion = destination.GetProperty("version").GetBytesFromBase64()
            }))
        {
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
            using var moveJson = await JsonDocument.ParseAsync(await move.Content.ReadAsStreamAsync());
            Assert.Equal("Cleaning", moveJson.RootElement.GetProperty("sourceStatus").GetString());
            Assert.Equal("Occupied", moveJson.RootElement.GetProperty("destinationStatus").GetString());
        }

        using (var stale = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{session.SessionId}/move",
            new
            {
                destinationDiningTableId = sourceId,
                expectedSessionVersion = session.Version,
                expectedSourceTableVersion = session.TableVersion,
                expectedDestinationTableVersion = source.GetProperty("version").GetBytesFromBase64()
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        await using var scope = fixture.CreateScope(fixture.A);
        var storedSession = await scope.Db.TableSessions.SingleAsync(item =>
            item.TableSessionId == session.SessionId);
        Assert.Equal(destinationId, storedSession.DiningTableId);
        Assert.Equal(1, await scope.Db.TableSessionHistory.CountAsync(history =>
            history.TableSessionId == session.SessionId
            && history.EventType == TableSessionHistoryEventType.Moved));
    }

    [Fact]
    public async Task TableActionsRequireTheirDedicatedPermissionAndTenantScope()
    {
        var version = new byte[8];
        var tableId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.read", async () =>
        {
            using var response = await _client.GetAsync($"{Branch(fixture.A)}/tables/context");
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.manage", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/tables", new { code = "NoPermission", name = "X", capacity = 2 });
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.open_session", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{Tables(fixture.A)}/{tableId}/sessions", new { expectedVersion = version });
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.move_session", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/move",
                new
                {
                    destinationDiningTableId = tableId,
                    expectedSessionVersion = version,
                    expectedSourceTableVersion = version,
                    expectedDestinationTableVersion = version
                });
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.request_bill", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/request-bill",
                new { expectedSessionVersion = version });
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.close_session", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{sessionId}/close",
                new { expectedSessionVersion = version });
            return response.StatusCode;
        }));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.mark_clean", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                $"{Tables(fixture.A)}/{tableId}/mark-clean", new { expectedVersion = version });
            return response.StatusCode;
        }));

        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.read", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                Orders(fixture.A), DineInOrderRequest(Guid.NewGuid(), Guid.NewGuid(), 1));
            return response.StatusCode;
        }));
        using var foreignTenant = await _client.GetAsync($"{Branch(fixture.B)}/tables/context");
        Assert.Equal(HttpStatusCode.Forbidden, foreignTenant.StatusCode);
    }

    [Fact]
    public async Task TablesReadHonorsOrganizationRestaurantAndBranchGrantScopes()
    {
        var now = DateTime.UtcNow;
        var secondBranchId = Guid.NewGuid();
        var otherRestaurantId = Guid.NewGuid();
        var otherRestaurantBranchId = Guid.NewGuid();
        _extraBranchIds.Add(secondBranchId);
        _extraBranchIds.Add(otherRestaurantBranchId);
        _extraRestaurantIds.Add(otherRestaurantId);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.Branches.AddRange(
                new Branch
                {
                    BranchId = secondBranchId,
                    OrganizationId = fixture.A.OrganizationId,
                    RestaurantId = fixture.A.RestaurantId,
                    CityId = fixture.CityId,
                    Name = $"Second {Guid.NewGuid():N}",
                    Address = "Test address",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new Branch
                {
                    BranchId = otherRestaurantBranchId,
                    OrganizationId = fixture.A.OrganizationId,
                    RestaurantId = otherRestaurantId,
                    CityId = fixture.CityId,
                    Name = $"Other {Guid.NewGuid():N}",
                    Address = "Test address",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            scope.Db.Restaurants.Add(new Restaurant
            {
                RestaurantId = otherRestaurantId,
                OrganizationId = fixture.A.OrganizationId,
                Name = $"Other {Guid.NewGuid():N}"
            });
            scope.Db.BranchCityHistory.AddRange(
                ScopeBranchHistory(secondBranchId, fixture.A.RestaurantId, now),
                ScopeBranchHistory(otherRestaurantBranchId, otherRestaurantId, now));
            await scope.Db.SaveChangesAsync();
        }

        await SetPermissionAsync("tables.read", granted: false);
        try
        {
            await SetScopedReadGrantAsync(MembershipRoleScopeType.Organization, null, null);
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(fixture.A));
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(
                fixture.A.OrganizationId, fixture.A.RestaurantId, secondBranchId));
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(
                fixture.A.OrganizationId, otherRestaurantId, otherRestaurantBranchId));

            await SetScopedReadGrantAsync(
                MembershipRoleScopeType.Restaurant, fixture.A.RestaurantId, null);
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(fixture.A));
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(
                fixture.A.OrganizationId, fixture.A.RestaurantId, secondBranchId));
            Assert.Equal(HttpStatusCode.Forbidden, await GetTableContextStatusAsync(
                fixture.A.OrganizationId, otherRestaurantId, otherRestaurantBranchId));

            await SetScopedReadGrantAsync(
                MembershipRoleScopeType.Branch, null, fixture.A.BranchId);
            Assert.Equal(HttpStatusCode.OK, await GetTableContextStatusAsync(fixture.A));
            Assert.Equal(HttpStatusCode.Forbidden, await GetTableContextStatusAsync(
                fixture.A.OrganizationId, fixture.A.RestaurantId, secondBranchId));
        }
        finally
        {
            await ClearScopedReadGrantsAsync();
            await SetPermissionAsync("tables.read", granted: true);
        }
    }

    [Fact]
    public async Task BillSplitAndTransferPreserveQuantitiesTotalsAndHistory()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 3);
        var totalBefore = await ReadOpenBillsTotalAsync(setup.TableId);
        Assert.Equal(setup.OrderTotalAmount, totalBefore);

        using var split = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, quantity: 1, setup.SourceVersion));
        Assert.Equal(HttpStatusCode.OK, split.StatusCode);
        using var splitJson = await JsonDocument.ParseAsync(await split.Content.ReadAsStreamAsync());
        var splitBills = splitJson.RootElement.GetProperty("bills").EnumerateArray().ToArray();
        Assert.Equal(2, splitBills.Length);
        var sourceAfterSplit = Assert.Single(splitBills, item =>
            item.GetProperty("tableBillId").GetGuid() == setup.SourceBillId);
        var newBill = Assert.Single(splitBills, item =>
            item.GetProperty("tableBillId").GetGuid() != setup.SourceBillId);
        Assert.Equal((short)2, newBill.GetProperty("number").GetInt16());
        Assert.Equal(8, newBill.GetProperty("version").GetBytesFromBase64().Length);
        var sourceAssignment = Assert.Single(sourceAfterSplit.GetProperty("assignments").EnumerateArray());
        Assert.Equal(2, sourceAssignment.GetProperty("quantity").GetInt32());
        Assert.Equal(8, sourceAssignment.GetProperty("version").GetBytesFromBase64().Length);
        var splitAssignment = Assert.Single(newBill.GetProperty("assignments").EnumerateArray());
        Assert.Equal(1, splitAssignment.GetProperty("quantity").GetInt32());
        Assert.Equal(8, splitAssignment.GetProperty("version").GetBytesFromBase64().Length);
        var splitBillId = newBill.GetProperty("tableBillId").GetGuid();
        var sourceVersionAfterSplit = sourceAssignment.GetProperty("version").GetBytesFromBase64();
        var splitVersionAfterSplit = splitAssignment.GetProperty("version").GetBytesFromBase64();

        using (var stale = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, quantity: 1, setup.SourceVersion)))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }

        byte[] sourceVersionAfterTransfer;
        using (var partialTransfer = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup, setup.SourceBillId, splitBillId, quantity: 1, sourceVersionAfterSplit)))
        {
            Assert.Equal(HttpStatusCode.OK, partialTransfer.StatusCode);
            using var json = await JsonDocument.ParseAsync(await partialTransfer.Content.ReadAsStreamAsync());
            var destination = Assert.Single(json.RootElement.GetProperty("bills").EnumerateArray(), item =>
                item.GetProperty("tableBillId").GetGuid() == splitBillId);
            Assert.Equal(8, destination.GetProperty("version").GetBytesFromBase64().Length);
            var destinationAssignment =
                Assert.Single(destination.GetProperty("assignments").EnumerateArray());
            Assert.Equal(2, destinationAssignment.GetProperty("quantity").GetInt32());
            Assert.Equal(8, destinationAssignment.GetProperty("version").GetBytesFromBase64().Length);
            Assert.False(splitVersionAfterSplit.SequenceEqual(
                destinationAssignment.GetProperty("version").GetBytesFromBase64()));
            sourceVersionAfterTransfer = Assert.Single(json.RootElement.GetProperty("bills").EnumerateArray(), item =>
                item.GetProperty("tableBillId").GetGuid() == setup.SourceBillId)
                .GetProperty("assignments")[0].GetProperty("version").GetBytesFromBase64();
        }

        using var fullSplit = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, quantity: 1, sourceVersionAfterTransfer));
        Assert.Equal(HttpStatusCode.OK, fullSplit.StatusCode);
        using var fullSplitJson = await JsonDocument.ParseAsync(await fullSplit.Content.ReadAsStreamAsync());
        var finalSourceBill = Assert.Single(fullSplitJson.RootElement.GetProperty("bills").EnumerateArray(), item =>
            item.GetProperty("tableBillId").GetGuid() == setup.SourceBillId);
        Assert.Empty(finalSourceBill.GetProperty("assignments").EnumerateArray());
        var thirdBill = Assert.Single(fullSplitJson.RootElement.GetProperty("bills").EnumerateArray(), item =>
            item.GetProperty("tableBillId").GetGuid() != setup.SourceBillId
            && item.GetProperty("tableBillId").GetGuid() != splitBillId);
        Assert.Equal((short)3, thirdBill.GetProperty("number").GetInt16());
        var thirdBillId = thirdBill.GetProperty("tableBillId").GetGuid();
        var thirdAssignment = Assert.Single(thirdBill.GetProperty("assignments").EnumerateArray());

        using (var fullTransfer = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup,
                thirdBillId,
                splitBillId,
                quantity: 1,
                thirdAssignment.GetProperty("version").GetBytesFromBase64())))
        {
            Assert.Equal(HttpStatusCode.OK, fullTransfer.StatusCode);
            using var json = await JsonDocument.ParseAsync(await fullTransfer.Content.ReadAsStreamAsync());
            var destination = Assert.Single(json.RootElement.GetProperty("bills").EnumerateArray(), item =>
                item.GetProperty("tableBillId").GetGuid() == splitBillId);
            Assert.Equal(3, Assert.Single(destination.GetProperty("assignments").EnumerateArray())
                .GetProperty("quantity").GetInt32());
            var emptiedSource = Assert.Single(json.RootElement.GetProperty("bills").EnumerateArray(), item =>
                item.GetProperty("tableBillId").GetGuid() == thirdBillId);
            Assert.Empty(emptiedSource.GetProperty("assignments").EnumerateArray());
        }

        Assert.Equal(totalBefore, await ReadOpenBillsTotalAsync(setup.TableId));
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(3, await verify.Db.TableBills.CountAsync(bill =>
            bill.TableSessionId == setup.SessionId && bill.Status == TableBillStatus.Open));
        var assignments = await verify.Db.TableBillLines
            .Where(item => item.TableSessionId == setup.SessionId && item.OrderLineId == setup.OrderLineId)
            .ToArrayAsync();
        var onlyAssignment = Assert.Single(assignments);
        Assert.Equal(splitBillId, onlyAssignment.TableBillId);
        Assert.Equal(3, onlyAssignment.Quantity);
        Assert.Equal(5, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId && history.OrderLineId == setup.OrderLineId));
        Assert.Equal(3, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId
            && history.OrderLineId == setup.OrderLineId
            && history.EventType == TableBillLineHistoryEventType.Split));
        Assert.Equal(1, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId
            && history.OrderLineId == setup.OrderLineId
            && history.EventType == TableBillLineHistoryEventType.Moved));

        using var context = await _client.GetAsync($"{Branch(fixture.A)}/tables/context");
        Assert.Equal(HttpStatusCode.OK, context.StatusCode);
        using var contextJson = await JsonDocument.ParseAsync(await context.Content.ReadAsStreamAsync());
        var table = Assert.Single(contextJson.RootElement.GetProperty("tables").EnumerateArray(), item =>
            item.GetProperty("diningTableId").GetGuid() == setup.TableId);
        var openBills = table.GetProperty("activeSession").GetProperty("openBills").EnumerateArray().ToArray();
        Assert.Equal(3, openBills.Length);
        Assert.Equal(
            setup.OrderTotalAmount,
            openBills.Sum(bill => bill.GetProperty("totalAmount").GetDecimal()));
        var splitLine = Assert.Single(openBills, bill =>
            bill.GetProperty("tableBillId").GetGuid() == splitBillId)
            .GetProperty("lines")[0];
        Assert.Equal(3, splitLine.GetProperty("quantity").GetInt32());
        Assert.NotEqual(Guid.Empty, splitLine.GetProperty("tableBillLineId").GetGuid());
        Assert.Equal(8, Convert.FromBase64String(splitLine.GetProperty("version").GetString()!).Length);
    }

    [Fact]
    public async Task BillSplitAndTransferRejectLinesWithPaymentAllocations()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 2);
        var now = DateTime.UtcNow;
        var paymentId = Guid.NewGuid();
        var destinationBillId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var line = await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(item => item.OrderLineId == setup.OrderLineId);
            Assert.True(line.LineTotalAmount > 0.01m);
            scope.Db.Payments.Add(new Payment
            {
                PaymentId = paymentId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = setup.SessionId,
                TableBillId = setup.SourceBillId,
                Method = PaymentMethod.Card,
                Amount = 0.01m,
                IdempotencyKey = Guid.NewGuid(),
                RecordedAtUtc = now,
                RecordedByUserId = fixture.Administrator.Id
            });
            scope.Db.PaymentAllocations.Add(new PaymentAllocation
            {
                PaymentAllocationId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                PaymentId = paymentId,
                OrderId = setup.OrderId,
                OrderLineId = setup.OrderLineId,
                Amount = 0.01m,
                CreatedAtUtc = now,
                CreatedByUserId = fixture.Administrator.Id
            });
            scope.Db.TableBills.Add(new TableBill
            {
                TableBillId = destinationBillId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = setup.SessionId,
                Number = 2,
                Status = TableBillStatus.Open,
                CreatedAtUtc = now,
                CreatedByUserId = fixture.Administrator.Id
            });
            await scope.Db.SaveChangesAsync();
        }

        using (var split = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1, setup.SourceVersion)))
        {
            Assert.Equal(HttpStatusCode.Conflict, split.StatusCode);
        }
        using (var transfer = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup, setup.SourceBillId, destinationBillId, 1, setup.SourceVersion)))
        {
            Assert.Equal(HttpStatusCode.Conflict, transfer.StatusCode);
        }

        await using var verify = fixture.CreateScope(fixture.A);
        var assignment = await verify.Db.TableBillLines.SingleAsync(item =>
            item.TableBillLineId == setup.SourceAssignmentId);
        Assert.Equal(2, assignment.Quantity);
        Assert.Equal(0, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId
            && history.EventType == TableBillLineHistoryEventType.Split));
    }

    [Fact]
    public async Task DineInSplitPaymentsUseTheSameDiscountedNetUnitAmount()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 2);
        using var detail = await _client.GetAsync($"{Branch(fixture.A)}/orders/{setup.OrderId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailJson = await JsonDocument.ParseAsync(await detail.Content.ReadAsStreamAsync());
        var expectedOrderVersion = detailJson.RootElement.GetProperty("version").GetString();
        using var discount = await _client.PutAsJsonAsync(
            $"{Branch(fixture.A)}/orders/{setup.OrderId}/discount",
            new { percentage = 10m, expectedVersion = expectedOrderVersion });
        Assert.Equal(HttpStatusCode.OK, discount.StatusCode);

        var grossUnit = setup.OrderTotalAmount / 2m;
        var netUnit = decimal.Round(grossUnit * 0.9m, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(checked(netUnit * 2), await ReadOpenBillsTotalAsync(setup.TableId));
        using var split = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, quantity: 1, setup.SourceVersion));
        Assert.Equal(HttpStatusCode.OK, split.StatusCode);
        using var splitJson = await JsonDocument.ParseAsync(await split.Content.ReadAsStreamAsync());
        var bills = splitJson.RootElement.GetProperty("bills").EnumerateArray().ToArray();
        var newBillId = Assert.Single(bills, bill =>
            bill.GetProperty("tableBillId").GetGuid() != setup.SourceBillId)
            .GetProperty("tableBillId").GetGuid();

        foreach (var billId in new[] { setup.SourceBillId, newBillId })
        {
            var paymentSummaryUrl =
                $"{Branch(fixture.A)}/tables/sessions/{setup.SessionId}/bills/{billId}/payment-summary";
            using var summary = await _client.GetAsync(paymentSummaryUrl);
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var summaryJson = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal(netUnit, summaryJson.RootElement.GetProperty("amount").GetDecimal());
            var paymentLine = Assert.Single(summaryJson.RootElement.GetProperty("lines").EnumerateArray());
            Assert.Equal(netUnit, paymentLine.GetProperty("unitAmount").GetDecimal());
            Assert.Equal(netUnit, paymentLine.GetProperty("amount").GetDecimal());

            var line = paymentLine;
            using var payment = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/tables/sessions/{setup.SessionId}/bills/{billId}/payments",
                new
                {
                    method = "Card",
                    amount = netUnit,
                    externalReference = (string?)null,
                    idempotencyKey = Guid.NewGuid(),
                    allocations = new[]
                    {
                        new
                        {
                            orderId = setup.OrderId,
                            orderLineId = line.GetProperty("orderLineId").GetGuid(),
                            amount = netUnit
                        }
                    }
                });
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderPaymentStatus.Paid,
            (await verify.Db.Orders.SingleAsync(order => order.OrderId == setup.OrderId)).PaymentStatus);
    }

    [Fact]
    public async Task DineInPaymentsCoverMultipleOrdersAndRejectLinesOutsideTheBill()
    {
        var firstOrder = await CreateDineInBillOrderAsync(quantity: 2);
        var secondOrder = await CreateAdditionalDineInOrderAsync(firstOrder.SessionId, quantity: 2);
        decimal firstLineAmount;
        decimal secondLineAmount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            firstLineAmount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == firstOrder.OrderLineId)).LineTotalAmount;
            secondLineAmount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == secondOrder.OrderLineId)).LineTotalAmount;
        }

        var firstPaymentAmount = firstLineAmount / 2m;
        var secondPaymentAmount = secondLineAmount / 2m;
        var firstKey = Guid.NewGuid();
        using (var partial = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/tables/sessions/{firstOrder.SessionId}/bills/{firstOrder.SourceBillId}/payments",
            new
            {
                method = "Card",
                amount = firstPaymentAmount + secondPaymentAmount,
                externalReference = (string?)null,
                idempotencyKey = firstKey,
                allocations = new[]
                {
                    new
                    {
                        orderId = firstOrder.OrderId,
                        orderLineId = firstOrder.OrderLineId,
                        amount = firstPaymentAmount
                    },
                    new
                    {
                        orderId = secondOrder.OrderId,
                        orderLineId = secondOrder.OrderLineId,
                        amount = secondPaymentAmount
                    }
                }
            }))
        {
            Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        }

        using (var summary = await _client.GetAsync(
            $"{Branch(fixture.A)}/tables/sessions/{firstOrder.SessionId}/bills/{firstOrder.SourceBillId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal(firstLineAmount + secondLineAmount, json.RootElement.GetProperty("amount").GetDecimal());
            Assert.Equal(firstPaymentAmount + secondPaymentAmount,
                json.RootElement.GetProperty("paidAmount").GetDecimal());
            Assert.Equal(2, json.RootElement.GetProperty("lines").GetArrayLength());
            Assert.Equal(1, json.RootElement.GetProperty("payments").GetArrayLength());
        }

        using (var orderSummary = await _client.GetAsync(
            $"{Branch(fixture.A)}/orders/{firstOrder.OrderId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, orderSummary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await orderSummary.Content.ReadAsStreamAsync());
            var sharedPayment = Assert.Single(json.RootElement.GetProperty("payments").EnumerateArray());
            Assert.Equal(firstPaymentAmount + secondPaymentAmount,
                sharedPayment.GetProperty("amount").GetDecimal());
            Assert.Equal(2, sharedPayment.GetProperty("allocations").GetArrayLength());
        }

        var secondKey = Guid.NewGuid();
        using (var remainder = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/tables/sessions/{firstOrder.SessionId}/bills/{firstOrder.SourceBillId}/payments",
            new
            {
                method = "BankTransfer",
                amount = firstLineAmount - firstPaymentAmount + secondLineAmount - secondPaymentAmount,
                externalReference = (string?)null,
                idempotencyKey = secondKey,
                allocations = new[]
                {
                    new
                    {
                        orderId = firstOrder.OrderId,
                        orderLineId = firstOrder.OrderLineId,
                        amount = firstLineAmount - firstPaymentAmount
                    },
                    new
                    {
                        orderId = secondOrder.OrderId,
                        orderLineId = secondOrder.OrderLineId,
                        amount = secondLineAmount - secondPaymentAmount
                    }
                }
            }))
        {
            Assert.Equal(HttpStatusCode.OK, remainder.StatusCode);
        }

        using (var summary = await _client.GetAsync(
            $"{Branch(fixture.A)}/tables/sessions/{firstOrder.SessionId}/bills/{firstOrder.SourceBillId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal(0m, json.RootElement.GetProperty("balanceAmount").GetDecimal());
            Assert.Equal(2, json.RootElement.GetProperty("payments").GetArrayLength());
        }
        await using (var verify = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(OrderPaymentStatus.Paid,
                (await verify.Db.Orders.SingleAsync(order => order.OrderId == firstOrder.OrderId)).PaymentStatus);
            Assert.Equal(OrderPaymentStatus.Paid,
                (await verify.Db.Orders.SingleAsync(order => order.OrderId == secondOrder.OrderId)).PaymentStatus);
        }

        var unrelatedOrder = await CreateDineInBillOrderAsync(quantity: 1);
        decimal unrelatedLineAmount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            unrelatedLineAmount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == unrelatedOrder.OrderLineId)).LineTotalAmount;
        }
        using var rejected = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/tables/sessions/{firstOrder.SessionId}/bills/{firstOrder.SourceBillId}/payments",
            new
            {
                method = "Card",
                amount = unrelatedLineAmount,
                externalReference = (string?)null,
                idempotencyKey = Guid.NewGuid(),
                allocations = new[]
                {
                    new
                    {
                        orderId = unrelatedOrder.OrderId,
                        orderLineId = unrelatedOrder.OrderLineId,
                        amount = unrelatedLineAmount
                    }
                }
            });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
    }

    [Fact]
    public async Task BillSplitValidatesPermissionScopeAndRejectsInvalidBatchesAtomically()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 2);
        var splitUrl = $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split";
        var beforeHistoryCount = await CountBillHistoryAsync(setup.SessionId);

        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync("tables.split_bill", async () =>
        {
            using var response = await _client.PostAsJsonAsync(
                splitUrl, SplitBillRequest(setup, setup.SourceBillId, 1, setup.SourceVersion));
            return response.StatusCode;
        }));

        var alternateBranchId = await AddAlternateBranchAsync();
        await SetPermissionAsync("tables.split_bill", granted: false);
        await SetScopedSplitGrantAsync(fixture.A.BranchId);
        await SetPermissionAsync("tables.read", granted: false);
        try
        {
            using var allowedScopedGrant = await _client.PostAsJsonAsync(
                splitUrl, SplitBillRequest(setup, setup.SourceBillId, 1, setup.SourceVersion));
            Assert.Equal(HttpStatusCode.OK, allowedScopedGrant.StatusCode);
            using var deniedOtherBranch = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A.OrganizationId, fixture.A.RestaurantId, alternateBranchId)}" +
                $"/table-sessions/{setup.SessionId}/bills/split",
                SplitBillRequest(setup, setup.SourceBillId, 1, setup.SourceVersion));
            Assert.Equal(HttpStatusCode.Forbidden, deniedOtherBranch.StatusCode);
        }
        finally
        {
            await ClearScopedReadGrantsAsync();
            await SetPermissionAsync("tables.split_bill", granted: true);
            await SetPermissionAsync("tables.read", granted: true);
        }

        var sourceVersion = await ReadAssignmentVersionAsync(setup);
        (object Request, HttpStatusCode ExpectedStatus)[] invalidRequests =
        {
            (
                new { sourceTableBillId = setup.SourceBillId, lines = Array.Empty<object>() },
                HttpStatusCode.BadRequest),
            (
                new
                {
                    sourceTableBillId = setup.SourceBillId,
                    lines = new[]
                    {
                        BillLine(setup, 1, sourceVersion),
                        BillLine(setup, 1, sourceVersion)
                    }
                },
                HttpStatusCode.BadRequest),
            (
                new
                {
                    sourceTableBillId = setup.SourceBillId,
                    lines = new[] { BillLine(setup, 0, sourceVersion) }
                },
                HttpStatusCode.BadRequest),
            (
                new
                {
                    sourceTableBillId = setup.SourceBillId,
                    lines = new[] { BillLine(setup, 1000, sourceVersion) }
                },
                HttpStatusCode.BadRequest),
            (
                new
                {
                    sourceTableBillId = setup.SourceBillId,
                    lines = new[] { BillLine(setup, 1, [1, 2, 3]) }
                },
                HttpStatusCode.BadRequest),
            (
                new
                {
                    sourceTableBillId = Guid.NewGuid(),
                    lines = new[] { BillLine(setup, 1, sourceVersion) }
                },
                HttpStatusCode.NotFound),
            (
                new
                {
                    sourceTableBillId = setup.SourceBillId,
                    lines = new[] { BillLine(setup with { OrderId = Guid.NewGuid() }, 1, sourceVersion) }
                },
                HttpStatusCode.NotFound)
        };
        foreach (var (request, expectedStatus) in invalidRequests)
        {
            using var response = await _client.PostAsJsonAsync(splitUrl, request);
            Assert.Equal(expectedStatus, response.StatusCode);
        }

        var source = await ReadAssignmentAsync(setup);
        using (var overQuantity = await _client.PostAsJsonAsync(
            splitUrl, SplitBillRequest(setup, setup.SourceBillId, 3, source.Version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, overQuantity.StatusCode);
        }
        using (var sameSourceAndDestination = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup, setup.SourceBillId, setup.SourceBillId, 1, source.Version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, sameSourceAndDestination.StatusCode);
        }

        var closedDestinationId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.TableBills.Add(new TableBill
            {
                TableBillId = closedDestinationId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = setup.SessionId,
                Number = 3,
                Status = TableBillStatus.Closed,
                CreatedAtUtc = DateTime.UtcNow,
                CreatedByUserId = fixture.Administrator.Id,
                ClosedAtUtc = DateTime.UtcNow
            });
            await scope.Db.SaveChangesAsync();
        }
        using (var closedDestination = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup, setup.SourceBillId, closedDestinationId, 1, source.Version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedDestination.StatusCode);
        }

        var other = await CreateDineInBillOrderAsync(quantity: 1);
        using (var otherSessionSource = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/transfer",
            TransferBillRequest(
                setup, setup.SourceBillId, other.SourceBillId, 1, source.Version)))
        {
            Assert.Equal(HttpStatusCode.NotFound, otherSessionSource.StatusCode);
        }
        using (var lineFromOtherSession = await _client.PostAsJsonAsync(
            splitUrl,
            SplitBillRequest(other, setup.SourceBillId, 1, source.Version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, lineFromOtherSession.StatusCode);
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(3, await scope.Db.TableBills.CountAsync(bill =>
                bill.TableSessionId == setup.SessionId));
            Assert.Equal(2, await scope.Db.TableBillLines.CountAsync(line =>
                line.TableSessionId == setup.SessionId && line.OrderLineId == setup.OrderLineId));
            Assert.Equal(2, await scope.Db.TableBillLines.Where(line =>
                line.TableSessionId == setup.SessionId && line.OrderLineId == setup.OrderLineId)
                .SumAsync(line => line.Quantity));
            Assert.Equal(beforeHistoryCount + 1, await scope.Db.TableBillLineHistory.CountAsync(history =>
                history.TableSessionId == setup.SessionId));
        }
    }

    [Fact]
    public async Task BillSplitValidatesEveryAssignmentBeforeApplyingAnyMutation()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 2);
        var secondOrder = await CreateAdditionalDineInOrderAsync(setup.SessionId, quantity: 1);
        var initialHistoryCount = await CountBillHistoryAsync(setup.SessionId);
        var sourceVersion = await ReadAssignmentVersionAsync(setup);

        using var rejected = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            new
            {
                sourceTableBillId = setup.SourceBillId,
                lines = new[]
                {
                    BillLine(setup, 1, sourceVersion),
                    BillLine(secondOrder, 1, new byte[8])
                }
            });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await verify.Db.TableBills.CountAsync(bill =>
            bill.TableSessionId == setup.SessionId));
        Assert.Equal(2, (await verify.Db.TableBillLines.SingleAsync(line =>
            line.OrderId == setup.OrderId && line.OrderLineId == setup.OrderLineId)).Quantity);
        Assert.Equal(1, (await verify.Db.TableBillLines.SingleAsync(line =>
            line.OrderId == secondOrder.OrderId && line.OrderLineId == secondOrder.OrderLineId)).Quantity);
        Assert.Equal(initialHistoryCount, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId));
    }

    [Fact]
    public async Task BillSplitRejectsClosedAndInconsistentAssignmentsAndSerializesConcurrentRequests()
    {
        var setup = await CreateDineInBillOrderAsync(quantity: 2);
        var sourceVersion = await ReadAssignmentVersionAsync(setup);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var source = await scope.Db.TableBillLines.SingleAsync(line =>
                line.TableBillLineId == setup.SourceAssignmentId);
            source.Quantity = 1;
            await scope.Db.SaveChangesAsync();
        }
        using (var inconsistent = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1,
                await ReadAssignmentVersionAsync(setup))))
        {
            Assert.Equal(HttpStatusCode.Conflict, inconsistent.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            (await scope.Db.TableBillLines.SingleAsync(line =>
                line.TableBillLineId == setup.SourceAssignmentId)).Quantity = 2;
            (await scope.Db.TableBills.SingleAsync(bill =>
                bill.TableBillId == setup.SourceBillId)).Number = short.MaxValue;
            await scope.Db.SaveChangesAsync();
        }
        using (var exhaustedNumbers = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1, await ReadAssignmentVersionAsync(setup))))
        {
            Assert.Equal(HttpStatusCode.Conflict, exhaustedNumbers.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            (await scope.Db.TableBills.SingleAsync(bill =>
                bill.TableBillId == setup.SourceBillId)).Number = 1;
            await scope.Db.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var source = await scope.Db.TableBills.SingleAsync(bill =>
                bill.TableBillId == setup.SourceBillId);
            source.Status = TableBillStatus.Closed;
            source.ClosedAtUtc = DateTime.UtcNow;
            await scope.Db.SaveChangesAsync();
        }
        using (var closedSource = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1, sourceVersion)))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedSource.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var source = await scope.Db.TableBills.SingleAsync(bill =>
                bill.TableBillId == setup.SourceBillId);
            source.Status = TableBillStatus.Open;
            source.ClosedAtUtc = null;
            await scope.Db.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            (await scope.Db.OrderLines.SingleAsync(line => line.OrderLineId == setup.OrderLineId)).Status =
                OrderLineStatus.Cancelled;
            await scope.Db.SaveChangesAsync();
        }
        using (var cancelledLine = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1,
                await ReadAssignmentVersionAsync(setup))))
        {
            Assert.Equal(HttpStatusCode.Conflict, cancelledLine.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            (await scope.Db.OrderLines.SingleAsync(line => line.OrderLineId == setup.OrderLineId)).Status =
                OrderLineStatus.Open;
            await scope.Db.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var session = await scope.Db.TableSessions.SingleAsync(item =>
                item.TableSessionId == setup.SessionId);
            session.Status = TableSessionStatus.Closed;
            session.ClosedAtUtc = DateTime.UtcNow;
            session.ClosedByUserId = fixture.Administrator.Id;
            await scope.Db.SaveChangesAsync();
        }
        using (var closedSession = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
            SplitBillRequest(setup, setup.SourceBillId, 1, sourceVersion)))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedSession.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var session = await scope.Db.TableSessions.SingleAsync(item =>
                item.TableSessionId == setup.SessionId);
            session.Status = TableSessionStatus.Active;
            session.ClosedAtUtc = null;
            session.ClosedByUserId = null;
            await scope.Db.SaveChangesAsync();
        }

        var currentVersion = await ReadAssignmentVersionAsync(setup);
        var concurrent = await Task.WhenAll(
            _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
                SplitBillRequest(setup, setup.SourceBillId, 1, currentVersion)),
            _client.PostAsJsonAsync(
                $"{TableSessions(fixture.A)}/{setup.SessionId}/bills/split",
                SplitBillRequest(setup, setup.SourceBillId, 1, currentVersion)));
        Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in concurrent) response.Dispose();

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(2, await verify.Db.TableBills.CountAsync(bill =>
            bill.TableSessionId == setup.SessionId));
        Assert.Equal(2, await verify.Db.TableBillLines.Where(line =>
            line.TableSessionId == setup.SessionId && line.OrderLineId == setup.OrderLineId)
            .SumAsync(line => line.Quantity));
        Assert.Equal(2, await verify.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == setup.SessionId && history.OrderLineId == setup.OrderLineId));
    }

    [Fact]
    public async Task TableContextRejectsInactiveBranchAndRestaurant()
    {
        try
        {
            await SetBranchAndRestaurantStatusAsync(BranchStatus.Inactive, RestaurantStatus.Active);
            Assert.Equal(HttpStatusCode.Conflict, await GetTableContextStatusAsync(fixture.A));

            await SetBranchAndRestaurantStatusAsync(BranchStatus.Active, RestaurantStatus.Inactive);
            Assert.Equal(HttpStatusCode.Conflict, await GetTableContextStatusAsync(fixture.A));
        }
        finally
        {
            await SetBranchAndRestaurantStatusAsync(BranchStatus.Active, RestaurantStatus.Active);
        }
    }

    [Fact]
    public async Task DineInDeliveryCorrectionPreservesOriginalBillDistribution()
    {
        var table = await CreateTableAsync();
        var tableId = table.GetProperty("diningTableId").GetGuid();
        _tableIds.Add(tableId);
        var session = await OpenSessionAsync(tableId, table.GetProperty("version").GetBytesFromBase64());
        var key = Guid.NewGuid();
        _orderKeys.Add(key);
        using var created = await _client.PostAsJsonAsync(
            Orders(fixture.A), DineInOrderRequest(key, session.SessionId, 2));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var orderJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var orderId = orderJson.RootElement.GetProperty("orderId").GetGuid();
        var originalLineId = Assert.Single(orderJson.RootElement.GetProperty("lines").EnumerateArray())
            .GetProperty("orderLineId").GetGuid();
        Guid primaryBillId;
        Guid secondBillId;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var primaryAssignment = await scope.Db.TableBillLines.SingleAsync(line =>
                line.OrderId == orderId && line.OrderLineId == originalLineId);
            primaryBillId = primaryAssignment.TableBillId;
            var primaryBill = await scope.Db.TableBills.SingleAsync(bill =>
                bill.TableBillId == primaryBillId);
            var now = DateTime.UtcNow;
            secondBillId = Guid.NewGuid();
            scope.Db.TableBills.Add(new TableBill
            {
                TableBillId = secondBillId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = session.SessionId,
                Number = 2,
                Status = TableBillStatus.Open,
                CreatedAtUtc = now,
                CreatedByUserId = fixture.Administrator.Id
            });
            primaryAssignment.Quantity = 1;
            scope.Db.TableBillLines.Add(new TableBillLine
            {
                TableBillLineId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = session.SessionId,
                TableBillId = secondBillId,
                OrderId = orderId,
                OrderLineId = originalLineId,
                Quantity = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            scope.Db.TableBillLineHistory.Add(new TableBillLineHistory
            {
                TableBillLineHistoryId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                TableSessionId = session.SessionId,
                OrderId = orderId,
                OrderLineId = originalLineId,
                EventType = TableBillLineHistoryEventType.Split,
                FromTableBillId = primaryBillId,
                ToTableBillId = secondBillId,
                Quantity = 1,
                OccurredAtUtc = now,
                ActorUserId = fixture.Administrator.Id
            });
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            order.Status = OrderStatus.Fulfilled;
            order.PaymentStatus = OrderPaymentStatus.Paid;
            var originalLine = await scope.Db.OrderLines.SingleAsync(line =>
                line.OrderLineId == originalLineId);
            originalLine.Status = OrderLineStatus.Delivered;
            await scope.Db.SaveChangesAsync();
            Assert.Equal(primaryBillId, primaryBill.TableBillId);
        }

        var correctionKey = Guid.NewGuid();
        _correctionKeys.Add(correctionKey);
        var correctionRequest = new
        {
            actualDeliveredProductId = fixture.A.SpareProductId,
            actualDeliveredProductVariantId = (Guid?)null,
            replacementProductId = _productId,
            replacementProductVariantId = (Guid?)null,
            replacementModifierOptionIds = Array.Empty<Guid>(),
            replacementNote = (string?)null,
            reasonText = "Prueba de corrección",
            idempotencyKey = correctionKey
        };
        using (var corrected = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/lines/{originalLineId}/delivery-corrections",
            correctionRequest))
        {
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        }

        Guid correctionId;
        Guid replacementLineId;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var correction = await scope.Db.OrderDeliveryCorrections.SingleAsync(item =>
                item.IdempotencyKey == correctionKey);
            correctionId = correction.OrderDeliveryCorrectionId;
            replacementLineId = correction.ReplacementOrderLineId;
            var assignments = await scope.Db.TableBillLines.Where(line =>
                    line.OrderId == orderId && line.OrderLineId == replacementLineId)
                .OrderBy(line => line.TableBillId)
                .ToListAsync();
            Assert.Equal(2, assignments.Count);
            Assert.Contains(assignments, line => line.TableBillId == primaryBillId);
            Assert.Contains(assignments, line => line.TableBillId == secondBillId);
            Assert.All(assignments, assignment => Assert.Equal(1, assignment.Quantity));
            Assert.Equal(2, await scope.Db.TableBillLineHistory.CountAsync(history =>
                history.OrderId == orderId
                && history.OrderLineId == replacementLineId
                && history.EventType == TableBillLineHistoryEventType.Assigned));
        }

        using (var replay = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/lines/{originalLineId}/delivery-corrections",
            correctionRequest))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        }
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(2, await scope.Db.TableBillLines.CountAsync(line =>
                line.OrderId == orderId && line.OrderLineId == replacementLineId));
        }

        byte[] currentSessionVersion;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            order.Status = OrderStatus.Fulfilled;
            order.PaymentStatus = OrderPaymentStatus.Paid;
            var replacementLine = await scope.Db.OrderLines.SingleAsync(line =>
                line.OrderLineId == replacementLineId);
            replacementLine.Status = OrderLineStatus.Delivered;
            currentSessionVersion = (await scope.Db.TableSessions.SingleAsync(item =>
                item.TableSessionId == session.SessionId)).Version;
            await scope.Db.SaveChangesAsync();
        }
        using (var close = await _client.PostAsJsonAsync(
            $"{TableSessions(fixture.A)}/{session.SessionId}/close",
            new { expectedSessionVersion = currentSessionVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        using (var closedReplay = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/lines/{originalLineId}/delivery-corrections",
            correctionRequest))
        {
            Assert.Equal(HttpStatusCode.OK, closedReplay.StatusCode);
            using var replayJson = await JsonDocument.ParseAsync(await closedReplay.Content.ReadAsStreamAsync());
            Assert.Equal(correctionId, replayJson.RootElement.GetProperty("correctionId").GetGuid());
        }

        var rejectedKey = Guid.NewGuid();
        _correctionKeys.Add(rejectedKey);
        var rejectedRequest = new
        {
            actualDeliveredProductId = fixture.A.SpareProductId,
            actualDeliveredProductVariantId = (Guid?)null,
            replacementProductId = _productId,
            replacementProductVariantId = (Guid?)null,
            replacementModifierOptionIds = Array.Empty<Guid>(),
            replacementNote = (string?)null,
            reasonText = "Prueba de corrección",
            idempotencyKey = rejectedKey
        };
        Guid[] correctionIdsBefore;
        Guid[] lineIdsBefore;
        (Guid Id, int Quantity, OrderLineStatus Status, decimal UnitAmount, decimal LineTotalAmount, string? Note)[]
            orderLinesBefore;
        (Guid Id, OrderLineInventoryReservationStatus Status, decimal Quantity, DateTime? ResolvedAt)[] reservationsBefore;
        Guid[] reservationHistoryIdsBefore;
        Guid[] correctionMovementIdsBefore;
        (Guid Id, decimal OnHand, decimal Reserved, DateTime UpdatedAt)[] inventoryBalancesBefore;
        Guid[] orderStatusHistoryIdsBefore;
        Guid[] orderLineHistoryIdsBefore;
        Guid[] billLineHistoryIdsBefore;
        Guid[] sessionHistoryIdsBefore;
        Guid[] tableStatusHistoryIdsBefore;
        Guid[] auditIdsBefore;
        (Guid Id, Guid BillId, Guid LineId, int Quantity)[] assignmentsBefore;
        OrderStatus orderStatusBefore;
        OrderPaymentStatus paymentStatusBefore;
        TableSessionStatus sessionStatusBefore;
        (Guid Id, TableBillStatus Status)[] billStatusesBefore;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            correctionIdsBefore = await scope.Db.OrderDeliveryCorrections
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.OrderDeliveryCorrectionId)
                .Select(item => item.OrderDeliveryCorrectionId)
                .ToArrayAsync();
            var lineRows = await scope.Db.OrderLines.Where(item => item.OrderId == orderId)
                .OrderBy(item => item.OrderLineId)
                .Select(item => new
                {
                    item.OrderLineId,
                    item.Quantity,
                    item.Status,
                    item.UnitAmount,
                    item.LineTotalAmount,
                    item.Note
                }).ToArrayAsync();
            lineIdsBefore = lineRows.Select(item => item.OrderLineId).ToArray();
            orderLinesBefore = lineRows.Select(item => (
                item.OrderLineId, item.Quantity, item.Status, item.UnitAmount, item.LineTotalAmount, item.Note))
                .ToArray();
            var reservationRows = await scope.Db.OrderLineInventoryReservations
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.OrderLineInventoryReservationId)
                .ToArrayAsync();
            reservationsBefore = reservationRows.Select(item => (
                item.OrderLineInventoryReservationId, item.Status, item.BaseQuantity, item.ResolvedAtUtc)).ToArray();
            var reservationIds = reservationRows
                .Select(item => item.OrderLineInventoryReservationId).ToArray();
            reservationHistoryIdsBefore = await scope.Db.OrderLineInventoryReservationHistory
                .Where(item => reservationIds.Contains(item.OrderLineInventoryReservationId))
                .OrderBy(item => item.OrderLineInventoryReservationHistoryId)
                .Select(item => item.OrderLineInventoryReservationHistoryId)
                .ToArrayAsync();
            correctionMovementIdsBefore = await scope.Db.InventoryMovements
                .Where(item => item.OrderDeliveryCorrectionId.HasValue
                    && correctionIdsBefore.Contains(item.OrderDeliveryCorrectionId.Value))
                .OrderBy(item => item.InventoryMovementId)
                .Select(item => item.InventoryMovementId)
                .ToArrayAsync();
            inventoryBalancesBefore = (await scope.Db.InventoryBalances
                .Where(item => item.OrganizationId == fixture.A.OrganizationId
                    && item.BranchId == fixture.A.BranchId)
                .OrderBy(item => item.InventoryItemId)
                .Select(item => new
                {
                    item.InventoryItemId,
                    item.OnHandBaseQuantity,
                    item.ReservedBaseQuantity,
                    item.UpdatedAtUtc
                }).ToArrayAsync())
                .Select(item => (item.InventoryItemId, item.OnHandBaseQuantity,
                    item.ReservedBaseQuantity, item.UpdatedAtUtc)).ToArray();
            orderStatusHistoryIdsBefore = await scope.Db.OrderStatusHistory
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.OrderStatusHistoryId)
                .Select(item => item.OrderStatusHistoryId)
                .ToArrayAsync();
            orderLineHistoryIdsBefore = await scope.Db.OrderLineStatusHistory
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.OrderLineStatusHistoryId)
                .Select(item => item.OrderLineStatusHistoryId)
                .ToArrayAsync();
            billLineHistoryIdsBefore = await scope.Db.TableBillLineHistory
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.TableBillLineHistoryId)
                .Select(item => item.TableBillLineHistoryId)
                .ToArrayAsync();
            sessionHistoryIdsBefore = await scope.Db.TableSessionHistory
                .Where(item => item.TableSessionId == session.SessionId)
                .OrderBy(item => item.TableSessionHistoryId)
                .Select(item => item.TableSessionHistoryId)
                .ToArrayAsync();
            tableStatusHistoryIdsBefore = await scope.Db.DiningTableStatusHistory
                .Where(item => item.TableSessionId == session.SessionId)
                .OrderBy(item => item.DiningTableStatusHistoryId)
                .Select(item => item.DiningTableStatusHistoryId)
                .ToArrayAsync();
            var auditedSubjects = correctionIdsBefore.Concat(lineIdsBefore)
                .Concat(correctionMovementIdsBefore).Append(orderId).ToArray();
            auditIdsBefore = await scope.Db.OrganizationAuditEvents
                .Where(item => item.OrganizationId == fixture.A.OrganizationId
                    && auditedSubjects.Contains(item.SubjectId))
                .OrderBy(item => item.AuditEventId)
                .Select(item => item.AuditEventId)
                .ToArrayAsync();
            assignmentsBefore = (await scope.Db.TableBillLines
                .Where(item => item.OrderId == orderId)
                .OrderBy(item => item.TableBillLineId)
                .Select(item => new
                {
                    item.TableBillLineId,
                    item.TableBillId,
                    item.OrderLineId,
                    item.Quantity
                })
                .ToArrayAsync())
                .Select(item => (item.TableBillLineId, item.TableBillId, item.OrderLineId, item.Quantity))
                .ToArray();
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            orderStatusBefore = order.Status;
            paymentStatusBefore = order.PaymentStatus;
            sessionStatusBefore = (await scope.Db.TableSessions.SingleAsync(item =>
                item.TableSessionId == session.SessionId)).Status;
            billStatusesBefore = (await scope.Db.TableBills
                .Where(item => item.TableSessionId == session.SessionId)
                .OrderBy(item => item.TableBillId)
                .Select(item => new { item.TableBillId, item.Status })
                .ToArrayAsync())
                .Select(item => (item.TableBillId, item.Status)).ToArray();
        }

        using (var rejected = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/lines/{originalLineId}/delivery-corrections",
            rejectedRequest))
        {
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            using var errorJson = await JsonDocument.ParseAsync(await rejected.Content.ReadAsStreamAsync());
            Assert.Contains("sesión cerrada", errorJson.RootElement.GetProperty("error").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(correctionIdsBefore,
                await scope.Db.OrderDeliveryCorrections.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderDeliveryCorrectionId)
                    .Select(item => item.OrderDeliveryCorrectionId).ToArrayAsync());
            Assert.False(await scope.Db.OrderDeliveryCorrections.AnyAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.IdempotencyKey == rejectedKey));
            Assert.Equal(lineIdsBefore,
                await scope.Db.OrderLines.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderLineId).Select(item => item.OrderLineId).ToArrayAsync());
            Assert.Equal(orderLinesBefore,
                (await scope.Db.OrderLines.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderLineId)
                    .Select(item => new
                    {
                        item.OrderLineId,
                        item.Quantity,
                        item.Status,
                        item.UnitAmount,
                        item.LineTotalAmount,
                        item.Note
                    }).ToArrayAsync())
                .Select(item => (item.OrderLineId, item.Quantity, item.Status,
                    item.UnitAmount, item.LineTotalAmount, item.Note)).ToArray());
            Assert.Equal(reservationsBefore,
                (await scope.Db.OrderLineInventoryReservations.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderLineInventoryReservationId).ToArrayAsync())
                .Select(item => (item.OrderLineInventoryReservationId, item.Status,
                    item.BaseQuantity, item.ResolvedAtUtc)).ToArray());
            var reservationIds = reservationsBefore.Select(item => item.Id).ToArray();
            Assert.Equal(reservationHistoryIdsBefore,
                await scope.Db.OrderLineInventoryReservationHistory
                    .Where(item => reservationIds.Contains(item.OrderLineInventoryReservationId))
                    .OrderBy(item => item.OrderLineInventoryReservationHistoryId)
                    .Select(item => item.OrderLineInventoryReservationHistoryId).ToArrayAsync());
            Assert.Equal(correctionMovementIdsBefore,
                await scope.Db.InventoryMovements
                    .Where(item => item.OrderDeliveryCorrectionId.HasValue
                        && correctionIdsBefore.Contains(item.OrderDeliveryCorrectionId.Value))
                    .OrderBy(item => item.InventoryMovementId)
                    .Select(item => item.InventoryMovementId).ToArrayAsync());
            Assert.Equal(inventoryBalancesBefore,
                (await scope.Db.InventoryBalances
                    .Where(item => item.OrganizationId == fixture.A.OrganizationId
                        && item.BranchId == fixture.A.BranchId)
                    .OrderBy(item => item.InventoryItemId)
                    .Select(item => new
                    {
                        item.InventoryItemId,
                        item.OnHandBaseQuantity,
                        item.ReservedBaseQuantity,
                        item.UpdatedAtUtc
                    }).ToArrayAsync())
                .Select(item => (item.InventoryItemId, item.OnHandBaseQuantity,
                    item.ReservedBaseQuantity, item.UpdatedAtUtc)).ToArray());
            Assert.Equal(orderStatusHistoryIdsBefore,
                await scope.Db.OrderStatusHistory.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderStatusHistoryId)
                    .Select(item => item.OrderStatusHistoryId).ToArrayAsync());
            Assert.Equal(orderLineHistoryIdsBefore,
                await scope.Db.OrderLineStatusHistory.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.OrderLineStatusHistoryId)
                    .Select(item => item.OrderLineStatusHistoryId).ToArrayAsync());
            Assert.Equal(billLineHistoryIdsBefore,
                await scope.Db.TableBillLineHistory.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.TableBillLineHistoryId)
                    .Select(item => item.TableBillLineHistoryId).ToArrayAsync());
            Assert.Equal(sessionHistoryIdsBefore,
                await scope.Db.TableSessionHistory.Where(item => item.TableSessionId == session.SessionId)
                    .OrderBy(item => item.TableSessionHistoryId)
                    .Select(item => item.TableSessionHistoryId).ToArrayAsync());
            Assert.Equal(tableStatusHistoryIdsBefore,
                await scope.Db.DiningTableStatusHistory.Where(item => item.TableSessionId == session.SessionId)
                    .OrderBy(item => item.DiningTableStatusHistoryId)
                    .Select(item => item.DiningTableStatusHistoryId).ToArrayAsync());
            var auditedSubjects = correctionIdsBefore.Concat(lineIdsBefore)
                .Concat(correctionMovementIdsBefore).Append(orderId).ToArray();
            Assert.Equal(auditIdsBefore,
                await scope.Db.OrganizationAuditEvents
                    .Where(item => item.OrganizationId == fixture.A.OrganizationId
                        && auditedSubjects.Contains(item.SubjectId))
                    .OrderBy(item => item.AuditEventId).Select(item => item.AuditEventId).ToArrayAsync());
            Assert.Equal(assignmentsBefore,
                (await scope.Db.TableBillLines.Where(item => item.OrderId == orderId)
                    .OrderBy(item => item.TableBillLineId)
                    .Select(item => new
                    {
                        item.TableBillLineId,
                        item.TableBillId,
                        item.OrderLineId,
                        item.Quantity
                    }).ToArrayAsync())
                .Select(item => (item.TableBillLineId, item.TableBillId, item.OrderLineId, item.Quantity))
                .ToArray());
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            Assert.Equal(orderStatusBefore, order.Status);
            Assert.Equal(paymentStatusBefore, order.PaymentStatus);
            Assert.Equal(sessionStatusBefore, (await scope.Db.TableSessions.SingleAsync(item =>
                item.TableSessionId == session.SessionId)).Status);
            Assert.Equal(billStatusesBefore,
                (await scope.Db.TableBills.Where(item => item.TableSessionId == session.SessionId)
                    .OrderBy(item => item.TableBillId)
                    .Select(item => new { item.TableBillId, item.Status }).ToArrayAsync())
                .Select(item => (item.TableBillId, item.Status)).ToArray());
        }
    }

    private async Task<JsonElement> CreateTableAsync()
    {
        var code = $"B45_{Guid.NewGuid():N}";
        using var response = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/tables", new { code = $" {code} ", name = " Main ", capacity = 4 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.Clone();
    }

    private async Task<OpenedSession> OpenSessionAsync(Guid tableId, byte[] tableVersion)
    {
        using var response = await _client.PostAsJsonAsync(
            $"{Tables(fixture.A)}/{tableId}/sessions",
            new { expectedVersion = tableVersion });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var result = json.RootElement;
        var sessionId = result.GetProperty("tableSessionId").GetGuid();
        _sessionIds.Add(sessionId);
        return new OpenedSession(
            sessionId,
            result.GetProperty("version").GetBytesFromBase64(),
            result.GetProperty("diningTableVersion").GetBytesFromBase64());
    }

    private object DineInOrderRequest(Guid key, Guid? sessionId, int quantity) => new
    {
        channel = "DineIn",
        tableSessionId = sessionId,
        customerId = (Guid?)null,
        note = (string?)null,
        idempotencyKey = key,
        lines = new[]
        {
            new
            {
                productId = _productId,
                productVariantId = (Guid?)null,
                quantity,
                note = (string?)null,
                modifierOptionIds = Array.Empty<Guid>()
            }
        }
    };

    private object CounterOrderRequest(Guid key) => new
    {
        channel = "Counter",
        customerId = (Guid?)null,
        note = (string?)null,
        idempotencyKey = key,
        lines = new[]
        {
            new
            {
                productId = _productId,
                productVariantId = (Guid?)null,
                quantity = 1,
                note = (string?)null,
                modifierOptionIds = Array.Empty<Guid>()
            }
        }
    };

    private async Task<HttpStatusCode> WithoutPermissionAsync(
        string permission,
        Func<Task<HttpStatusCode>> request)
    {
        await SetPermissionAsync(permission, false);
        try
        {
            return await request();
        }
        finally
        {
            await SetPermissionAsync(permission, true);
        }
    }

    private async Task SetPermissionAsync(string permission, bool granted)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var existing = await scope.Db.OrganizationRolePermissions.SingleOrDefaultAsync(grant =>
            grant.RoleId == fixture.A.RoleId && grant.PermissionKey == permission);
        if (granted && existing is null)
        {
            scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = fixture.A.RoleId,
                PermissionKey = permission
            });
        }
        else if (!granted && existing is not null)
        {
            scope.Db.OrganizationRolePermissions.Remove(existing);
        }
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetBranchAndRestaurantStatusAsync(
        BranchStatus branchStatus,
        RestaurantStatus restaurantStatus)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var branch = await scope.Db.Branches.SingleAsync(item => item.BranchId == fixture.A.BranchId);
        var restaurant = await scope.Db.Restaurants.SingleAsync(item =>
            item.RestaurantId == fixture.A.RestaurantId);
        branch.Status = branchStatus;
        restaurant.Status = restaurantStatus;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetScopedReadGrantAsync(
        MembershipRoleScopeType scopeType,
        Guid? restaurantId,
        Guid? branchId)
    {
        await ClearScopedReadGrantsAsync();
        var roleId = Guid.NewGuid();
        _scopeRoleIds.Add(roleId);
        var role = new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = fixture.A.OrganizationId,
            Code = $"table-scope-{Guid.NewGuid():N}",
            Name = "Table scope test",
            AllowedScopeMask = (byte)scopeType
        };
        await using var scope = fixture.CreateScope(fixture.A);
        scope.Db.OrganizationRoles.Add(role);
        scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = "tables.read"
        });
        scope.Db.MembershipRoleAssignments.Add(new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = fixture.A.AdministratorMembershipId,
            OrganizationId = fixture.A.OrganizationId,
            RoleId = roleId,
            ScopeType = scopeType,
            RestaurantId = restaurantId,
            BranchId = branchId,
            AssignedByUserId = fixture.Administrator.Id,
            AssignedAtUtc = DateTime.UtcNow
        });
        await scope.Db.SaveChangesAsync();
    }

    private async Task ClearScopedReadGrantsAsync()
    {
        var roleIds = _scopeRoleIds.ToArray();
        if (roleIds.Length == 0) return;
        await using var scope = fixture.CreateScope(fixture.A);
        scope.Db.MembershipRoleAssignments.RemoveRange(scope.Db.MembershipRoleAssignments.Where(assignment =>
            assignment.OrganizationId == fixture.A.OrganizationId && roleIds.Contains(assignment.RoleId)));
        scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
            roleIds.Contains(grant.RoleId)));
        scope.Db.OrganizationRoles.RemoveRange(scope.Db.OrganizationRoles.Where(role =>
            roleIds.Contains(role.RoleId)));
        await scope.Db.SaveChangesAsync();
        _scopeRoleIds.Clear();
    }

    private async Task SetScopedSplitGrantAsync(Guid branchId)
    {
        await ClearScopedReadGrantsAsync();
        var roleId = Guid.NewGuid();
        _scopeRoleIds.Add(roleId);
        var role = new OrganizationRole
        {
            RoleId = roleId,
            OrganizationId = fixture.A.OrganizationId,
            Code = $"table-split-scope-{Guid.NewGuid():N}",
            Name = "Table split scope test",
            AllowedScopeMask = (byte)MembershipRoleScopeType.Branch
        };
        await using var scope = fixture.CreateScope(fixture.A);
        scope.Db.OrganizationRoles.Add(role);
        scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            RoleId = roleId,
            PermissionKey = "tables.split_bill"
        });
        scope.Db.MembershipRoleAssignments.Add(new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = fixture.A.AdministratorMembershipId,
            OrganizationId = fixture.A.OrganizationId,
            RoleId = roleId,
            ScopeType = MembershipRoleScopeType.Branch,
            BranchId = branchId,
            AssignedByUserId = fixture.Administrator.Id,
            AssignedAtUtc = DateTime.UtcNow
        });
        await scope.Db.SaveChangesAsync();
    }

    private async Task<Guid> AddAlternateBranchAsync()
    {
        var branchId = Guid.NewGuid();
        _extraBranchIds.Add(branchId);
        var now = DateTime.UtcNow;
        await using var scope = fixture.CreateScope(fixture.A);
        scope.Db.Branches.Add(new Branch
        {
            BranchId = branchId,
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            CityId = fixture.CityId,
            Name = $"Split scope {Guid.NewGuid():N}",
            Address = "Test address",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        scope.Db.BranchCityHistory.Add(new BranchCityHistory
        {
            BranchCityHistoryId = Guid.NewGuid(),
            OrganizationId = fixture.A.OrganizationId,
            BranchId = branchId,
            CityId = fixture.CityId,
            ValidFromUtc = now,
            ChangedByUserId = fixture.Administrator.Id,
            Reason = "Branch scoped permission test",
            CreatedAtUtc = now
        });
        await scope.Db.SaveChangesAsync();
        return branchId;
    }

    private async Task<PreparedBillOrder> CreateDineInBillOrderAsync(int quantity)
    {
        var table = await CreateTableAsync();
        var tableId = table.GetProperty("diningTableId").GetGuid();
        _tableIds.Add(tableId);
        var session = await OpenSessionAsync(
            tableId, table.GetProperty("version").GetBytesFromBase64());
        var idempotencyKey = Guid.NewGuid();
        _orderKeys.Add(idempotencyKey);
        using var created = await _client.PostAsJsonAsync(
            Orders(fixture.A),
            new
            {
                channel = "DineIn",
                tableSessionId = session.SessionId,
                customerId = (Guid?)null,
                note = (string?)null,
                idempotencyKey,
                lines = new[]
                {
                    new
                    {
                        productId = fixture.A.ProductId,
                        productVariantId = fixture.A.VariantId,
                        quantity,
                        note = (string?)null,
                        modifierOptionIds = new[] { fixture.A.OptionId }
                    }
                }
            });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var orderId = json.RootElement.GetProperty("orderId").GetGuid();
        var orderTotalAmount = json.RootElement.GetProperty("totalAmount").GetDecimal();
        var orderLineId = Assert.Single(json.RootElement.GetProperty("lines").EnumerateArray())
            .GetProperty("orderLineId").GetGuid();
        await using var scope = fixture.CreateScope(fixture.A);
        var assignment = await scope.Db.TableBillLines.SingleAsync(line =>
            line.TableSessionId == session.SessionId
            && line.OrderId == orderId
            && line.OrderLineId == orderLineId);
        return new PreparedBillOrder(
            tableId,
            session.SessionId,
            orderId,
            orderLineId,
            assignment.TableBillId,
            assignment.TableBillLineId,
            assignment.Version,
            orderTotalAmount);
    }

    private async Task<PreparedBillOrder> CreateAdditionalDineInOrderAsync(Guid sessionId, int quantity)
    {
        var idempotencyKey = Guid.NewGuid();
        _orderKeys.Add(idempotencyKey);
        using var created = await _client.PostAsJsonAsync(
            Orders(fixture.A), DineInOrderRequest(idempotencyKey, sessionId, quantity));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var orderId = json.RootElement.GetProperty("orderId").GetGuid();
        var orderLineId = Assert.Single(json.RootElement.GetProperty("lines").EnumerateArray())
            .GetProperty("orderLineId").GetGuid();
        var orderTotalAmount = json.RootElement.GetProperty("totalAmount").GetDecimal();
        await using var scope = fixture.CreateScope(fixture.A);
        var assignment = await scope.Db.TableBillLines.SingleAsync(line =>
            line.TableSessionId == sessionId
            && line.OrderId == orderId
            && line.OrderLineId == orderLineId);
        return new PreparedBillOrder(
            Guid.Empty,
            sessionId,
            orderId,
            orderLineId,
            assignment.TableBillId,
            assignment.TableBillLineId,
            assignment.Version,
            orderTotalAmount);
    }

    private async Task<byte[]> ReadAssignmentVersionAsync(PreparedBillOrder setup)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        return (await scope.Db.TableBillLines.SingleAsync(line =>
            line.TableSessionId == setup.SessionId
            && line.TableBillId == setup.SourceBillId
            && line.OrderId == setup.OrderId
            && line.OrderLineId == setup.OrderLineId)).Version;
    }

    private async Task<TableBillLine> ReadAssignmentAsync(PreparedBillOrder setup)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        return await scope.Db.TableBillLines.AsNoTracking().SingleAsync(line =>
            line.TableSessionId == setup.SessionId
            && line.TableBillId == setup.SourceBillId
            && line.OrderId == setup.OrderId
            && line.OrderLineId == setup.OrderLineId);
    }

    private async Task<int> CountBillHistoryAsync(Guid sessionId)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        return await scope.Db.TableBillLineHistory.CountAsync(history =>
            history.TableSessionId == sessionId);
    }

    private async Task<decimal> ReadOpenBillsTotalAsync(Guid tableId)
    {
        using var response = await _client.GetAsync($"{Branch(fixture.A)}/tables/context");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var table = Assert.Single(json.RootElement.GetProperty("tables").EnumerateArray(), item =>
            item.GetProperty("diningTableId").GetGuid() == tableId);
        return table.GetProperty("activeSession").GetProperty("openBills").EnumerateArray()
            .Sum(bill => bill.GetProperty("totalAmount").GetDecimal());
    }

    private static object SplitBillRequest(
        PreparedBillOrder setup,
        Guid sourceBillId,
        int quantity,
        byte[] version) => new
    {
        sourceTableBillId = sourceBillId,
        lines = new[] { BillLine(setup, quantity, version) }
    };

    private static object TransferBillRequest(
        PreparedBillOrder setup,
        Guid sourceBillId,
        Guid destinationBillId,
        int quantity,
        byte[] version) => new
    {
        sourceTableBillId = sourceBillId,
        destinationTableBillId = destinationBillId,
        lines = new[] { BillLine(setup, quantity, version) }
    };

    private static object BillLine(PreparedBillOrder setup, int quantity, byte[] version) => new
    {
        orderId = setup.OrderId,
        orderLineId = setup.OrderLineId,
        quantity,
        expectedAssignmentVersion = version
    };

    private BranchCityHistory ScopeBranchHistory(Guid branchId, Guid restaurantId, DateTime now) => new()
    {
        BranchCityHistoryId = Guid.NewGuid(),
        OrganizationId = fixture.A.OrganizationId,
        BranchId = branchId,
        CityId = fixture.CityId,
        ValidFromUtc = now,
        ChangedByUserId = fixture.Administrator.Id,
        Reason = $"Table scope test branch in {restaurantId:N}",
        CreatedAtUtc = now
    };

    private async Task<HttpStatusCode> GetTableContextStatusAsync(SeededTenant tenant) =>
        await GetTableContextStatusAsync(tenant.OrganizationId, tenant.RestaurantId, tenant.BranchId);

    private async Task<HttpStatusCode> GetTableContextStatusAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId)
    {
        using var response = await _client.GetAsync(
            $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}/tables/context");
        return response.StatusCode;
    }

    private static string Branch(SeededTenant tenant) =>
        $"/api/organizations/{tenant.OrganizationId}/restaurants/{tenant.RestaurantId}/branches/{tenant.BranchId}";

    private static string Branch(Guid organizationId, Guid restaurantId, Guid branchId) =>
        $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}";

    private static string Tables(SeededTenant tenant) => $"{Branch(tenant)}/tables";

    private static string TableSessions(SeededTenant tenant) => $"{Branch(tenant)}/table-sessions";

    private static string Orders(SeededTenant tenant) => $"{Branch(tenant)}/orders";

    private sealed record OpenedSession(Guid SessionId, byte[] Version, byte[] TableVersion);
    private sealed record PreparedBillOrder(
        Guid TableId,
        Guid SessionId,
        Guid OrderId,
        Guid OrderLineId,
        Guid SourceBillId,
        Guid SourceAssignmentId,
        byte[] SourceVersion,
        decimal OrderTotalAmount);
}
