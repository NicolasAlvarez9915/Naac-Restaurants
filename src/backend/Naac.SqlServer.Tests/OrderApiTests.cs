using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authentication;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class OrderApiTests(TenantFixture fixture) : IAsyncLifetime
{
    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);
    private readonly List<Guid> _idempotencyKeys = [];
    private readonly List<Guid> _deliveryCorrectionKeys = [];
    private readonly HashSet<Guid> _cashRegisterIds = [];
    private readonly HashSet<Guid> _cashSessionIds = [];
    private readonly List<Guid> _searchCustomerIds = [];
    private readonly List<string> _addedPermissions = [];
    private readonly List<Guid> _submissionStationIds = [];
    private readonly List<Guid> _submissionInventoryItemIds = [];
    private readonly List<Guid> _deliveryCorrectionTrackingProductIds = [];
    private readonly List<Guid> _submissionRecipeIds = [];
    private HttpClient _client = null!;
    private Guid _baseProductId;
    private Guid _customerId;
    private Guid _inactiveCustomerId;
    private Guid _foreignCustomerId;
    private Guid _extraOptionId;
    private bool _previousPublicationEnabled;
    private AvailabilityStatus _previousAvailability;
    private CatalogStatus _previousProductStatus;
    private CatalogStatus _previousCategoryStatus;
    private CatalogStatus _previousVariantStatus;
    private CatalogStatus _previousOptionStatus;
    private CatalogStatus _previousGroupStatus;
    private BranchStatus _previousBranchStatus;
    private RestaurantStatus _previousRestaurantStatus;
    private short _previousMinimumSelections;
    private short _previousMaximumSelections;
    private decimal _previousOptionPrice;
    private DateTime _previousVariantPriceValidFrom;
    private DateTime? _previousVariantPriceValidTo;
    private DateTime _previousOptionPriceValidFrom;
    private DateTime? _previousOptionPriceValidTo;
    private DateTime _basePriceValidFrom;
    private DateTime? _basePriceValidTo;

    public async Task InitializeAsync()
    {
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var db = scope.Db;
            var role = await db.OrganizationRoles.SingleAsync(item => item.RoleId == fixture.A.RoleId);
            foreach (var permission in new[]
            {
                "orders.read", "orders.create", "orders.submit", "orders.cancel_unserved_lines",
                "orders.correct_delivery_error", "customers.read", "kitchen.tickets.read", "kitchen.start",
                "kitchen.mark_ready", "kitchen.mark_delivered", "payments.record",
                "payments.refund_cash", "discounts.apply", "cash.open", "cash.close",
                "cash.close_with_difference"
            })
            {
                if (!await db.OrganizationRolePermissions.AnyAsync(grant =>
                    grant.RoleId == role.RoleId && grant.PermissionKey == permission))
                {
                    db.OrganizationRolePermissions.Add(new OrganizationRolePermission
                    {
                        RoleId = role.RoleId,
                        PermissionKey = permission
                    });
                    _addedPermissions.Add(permission);
                }
            }

            var publication = await db.BranchProducts.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId);
            _previousPublicationEnabled = publication.IsEnabled;
            _previousAvailability = publication.AvailabilityStatus;
            publication.IsEnabled = true;
            publication.AvailabilityStatus = AvailabilityStatus.Available;

            var product = await db.Products.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductId == fixture.A.ProductId);
            var category = await db.Categories.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.CategoryId == fixture.A.CategoryId);
            var restaurant = await db.Restaurants.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.RestaurantId == fixture.A.RestaurantId);
            var branch = await db.Branches.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.BranchId == fixture.A.BranchId);
            var variant = await db.ProductVariants.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductVariantId == fixture.A.VariantId);
            var option = await db.ModifierOptions.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ModifierOptionId == fixture.A.OptionId);
            var group = await db.ModifierGroups.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ModifierGroupId == fixture.A.GroupId);
            var rule = await db.ProductModifierGroups.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductId == fixture.A.ProductId);
            _previousProductStatus = product.Status;
            _previousCategoryStatus = category.Status;
            _previousBranchStatus = branch.Status;
            _previousRestaurantStatus = restaurant.Status;
            _previousVariantStatus = variant.Status;
            _previousOptionStatus = option.Status;
            _previousGroupStatus = group.Status;
            _previousMinimumSelections = rule.MinimumSelections;
            _previousMaximumSelections = rule.MaximumSelections;

            var variantPrice = await db.BranchPrices.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId
                && item.ProductVariantId == fixture.A.VariantId);
            _previousVariantPriceValidFrom = variantPrice.ValidFromUtc;
            _previousVariantPriceValidTo = variantPrice.ValidToUtc;

            var optionPrice = await db.BranchModifierOptionPrices.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId
                && item.ModifierOptionId == fixture.A.OptionId);
            _previousOptionPrice = optionPrice.Amount;
            _previousOptionPriceValidFrom = optionPrice.ValidFromUtc;
            _previousOptionPriceValidTo = optionPrice.ValidToUtc;
            optionPrice.Amount = 125.25m;

            _baseProductId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            db.Products.Add(new Product
            {
                ProductId = _baseProductId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                CategoryId = fixture.A.CategoryId,
                Name = "Base price item",
                DisplayOrder = 1,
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
                ProductId = _baseProductId,
                IsEnabled = true,
                AvailabilityStatus = AvailabilityStatus.Available,
                UpdatedAtUtc = now
            });
            _basePriceValidFrom = now.AddSeconds(-1);
            _basePriceValidTo = null;
            db.BranchPrices.Add(new BranchPrice
            {
                BranchPriceId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                ProductId = _baseProductId,
                Amount = 900.25m,
                ValidFromUtc = _basePriceValidFrom,
                ValidToUtc = _basePriceValidTo,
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
            var orders = await db.Orders.Where(order =>
                order.OrganizationId == fixture.A.OrganizationId
                && order.BranchId == fixture.A.BranchId
                && order.CreatedByUserId == fixture.Administrator.Id
                && _idempotencyKeys.Contains(order.IdempotencyKey))
                .ToListAsync();
            var orderIds = orders.Select(order => order.OrderId).ToArray();
            var lineIds = await db.OrderLines.Where(line =>
                line.OrganizationId == fixture.A.OrganizationId
                && orderIds.Contains(line.OrderId))
                .Select(line => line.OrderLineId).ToArrayAsync();
            var paymentAllocations = orderIds.Length == 0
                ? []
                : await db.PaymentAllocations.Where(allocation =>
                    allocation.OrganizationId == fixture.A.OrganizationId
                    && orderIds.Contains(allocation.OrderId))
                    .ToListAsync();
            var paymentIds = paymentAllocations.Select(allocation => allocation.PaymentId).Distinct().ToArray();
            var refundAllocations = paymentIds.Length == 0
                ? []
                : await db.PaymentRefundAllocations.Where(allocation =>
                    allocation.OrganizationId == fixture.A.OrganizationId
                    && paymentIds.Contains(allocation.PaymentId))
                    .ToListAsync();
            var refundIds = paymentIds.Length == 0
                ? []
                : await db.PaymentRefunds.Where(refund =>
                    refund.OrganizationId == fixture.A.OrganizationId
                    && paymentIds.Contains(refund.PaymentId))
                    .Select(refund => refund.PaymentRefundId)
                    .ToArrayAsync();
            var reservationIds = await db.OrderLineInventoryReservations
                .Where(reservation => reservation.OrganizationId == fixture.A.OrganizationId
                    && orderIds.Contains(reservation.OrderId))
                .Select(reservation => reservation.OrderLineInventoryReservationId)
                .ToArrayAsync();
            var corrections = await db.OrderDeliveryCorrections
                .Where(correction => correction.OrganizationId == fixture.A.OrganizationId
                    && _deliveryCorrectionKeys.Contains(correction.IdempotencyKey))
                .ToListAsync();
            var correctionIds = corrections.Select(correction => correction.OrderDeliveryCorrectionId).ToArray();
            var movementIds = await db.InventoryMovements
                .Where(movement => movement.OrganizationId == fixture.A.OrganizationId
                    && reservationIds.Contains(movement.IdempotencyKey))
                .Select(movement => movement.InventoryMovementId)
                .ToArrayAsync();
            var correctionMovementIds = await db.InventoryMovements
                .Where(movement => movement.OrganizationId == fixture.A.OrganizationId
                    && movement.OrderDeliveryCorrectionId.HasValue
                    && correctionIds.Contains(movement.OrderDeliveryCorrectionId.Value))
                .Select(movement => movement.InventoryMovementId)
                .ToArrayAsync();
            var auditSubjectIds = orderIds.Concat(lineIds).Concat(reservationIds).Concat(correctionIds)
                .Concat(refundIds)
                .Concat(movementIds).Concat(correctionMovementIds).ToArray();
            var roundIds = await db.KitchenRounds
                .Where(round => round.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(round.OrderId))
                .Select(round => round.KitchenRoundId)
                .ToArrayAsync();
            var ticketIds = await db.KitchenTickets
                .Where(ticket => ticket.OrganizationId == fixture.A.OrganizationId && roundIds.Contains(ticket.KitchenRoundId))
                .Select(ticket => ticket.KitchenTicketId)
                .ToArrayAsync();
            db.OrganizationAuditEvents.RemoveRange(db.OrganizationAuditEvents.Where(audit =>
                audit.OrganizationId == fixture.A.OrganizationId && auditSubjectIds.Contains(audit.SubjectId)));
            db.InventoryMovements.RemoveRange(db.InventoryMovements.Where(movement =>
                movement.OrganizationId == fixture.A.OrganizationId
                && reservationIds.Contains(movement.IdempotencyKey)));
            db.InventoryMovements.RemoveRange(db.InventoryMovements.Where(movement =>
                movement.OrganizationId == fixture.A.OrganizationId
                && movement.OrderDeliveryCorrectionId.HasValue
                && correctionIds.Contains(movement.OrderDeliveryCorrectionId.Value)));
            db.OrderDeliveryCorrections.RemoveRange(corrections);
            db.OrderLineInventoryReservationHistory.RemoveRange(db.OrderLineInventoryReservationHistory.Where(history =>
                history.OrganizationId == fixture.A.OrganizationId
                && reservationIds.Contains(history.OrderLineInventoryReservationId)));
            db.OrderLineInventoryReservations.RemoveRange(db.OrderLineInventoryReservations.Where(reservation =>
                reservation.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(reservation.OrderId)));
            db.CashMovements.RemoveRange(db.CashMovements.Where(movement =>
                movement.OrganizationId == fixture.A.OrganizationId
                && (movement.PaymentId.HasValue && paymentIds.Contains(movement.PaymentId.Value)
                    || movement.RefundId.HasValue && refundIds.Contains(movement.RefundId.Value))));
            db.PaymentRefundAllocations.RemoveRange(refundAllocations);
            db.PaymentRefunds.RemoveRange(db.PaymentRefunds.Where(refund =>
                refund.OrganizationId == fixture.A.OrganizationId
                && refundIds.Contains(refund.PaymentRefundId)));
            db.PaymentAllocations.RemoveRange(paymentAllocations);
            db.Payments.RemoveRange(db.Payments.Where(payment =>
                payment.OrganizationId == fixture.A.OrganizationId
                && paymentIds.Contains(payment.PaymentId)));
            var cashSessionIds = _cashSessionIds.ToArray();
            db.CashSessions.RemoveRange(db.CashSessions.Where(session =>
                session.OrganizationId == fixture.A.OrganizationId
                && cashSessionIds.Contains(session.CashSessionId)));
            db.CashRegisters.RemoveRange(db.CashRegisters.Where(register =>
                register.OrganizationId == fixture.A.OrganizationId
                && _cashRegisterIds.Contains(register.CashRegisterId)));
            db.KitchenTicketLines.RemoveRange(db.KitchenTicketLines.Where(line =>
                line.OrganizationId == fixture.A.OrganizationId && ticketIds.Contains(line.KitchenTicketId)));
            db.KitchenTickets.RemoveRange(db.KitchenTickets.Where(ticket =>
                ticket.OrganizationId == fixture.A.OrganizationId && roundIds.Contains(ticket.KitchenRoundId)));
            db.KitchenRounds.RemoveRange(db.KitchenRounds.Where(round =>
                round.OrganizationId == fixture.A.OrganizationId && roundIds.Contains(round.KitchenRoundId)));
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
            db.OrderLines.RemoveRange(db.OrderLines.Where(line => lineIds.Contains(line.OrderLineId)));
            db.Orders.RemoveRange(orders);

            if (_customerId != Guid.Empty)
            {
                db.CustomerConsents.RemoveRange(db.CustomerConsents.Where(consent =>
                    consent.OrganizationId == fixture.A.OrganizationId && consent.CustomerId == _customerId));
                db.Customers.RemoveRange(db.Customers.Where(customer =>
                    customer.OrganizationId == fixture.A.OrganizationId && customer.CustomerId == _customerId));
            }

            if (_inactiveCustomerId != Guid.Empty)
            {
                db.CustomerConsents.RemoveRange(db.CustomerConsents.Where(consent =>
                    consent.OrganizationId == fixture.A.OrganizationId && consent.CustomerId == _inactiveCustomerId));
                db.Customers.RemoveRange(db.Customers.Where(customer =>
                    customer.OrganizationId == fixture.A.OrganizationId && customer.CustomerId == _inactiveCustomerId));
            }

            if (_searchCustomerIds.Count > 0)
            {
                db.CustomerConsents.RemoveRange(db.CustomerConsents.Where(consent =>
                    consent.OrganizationId == fixture.A.OrganizationId
                    && _searchCustomerIds.Contains(consent.CustomerId)));
                db.Customers.RemoveRange(db.Customers.Where(customer =>
                    customer.OrganizationId == fixture.A.OrganizationId
                    && _searchCustomerIds.Contains(customer.CustomerId)));
            }

            if (_submissionRecipeIds.Count > 0)
            {
                db.InventoryRecipeLines.RemoveRange(db.InventoryRecipeLines.Where(line =>
                    line.OrganizationId == fixture.A.OrganizationId
                    && _submissionRecipeIds.Contains(line.InventoryRecipeId)));
                db.InventoryRecipes.RemoveRange(db.InventoryRecipes.Where(recipe =>
                    recipe.OrganizationId == fixture.A.OrganizationId
                    && _submissionRecipeIds.Contains(recipe.InventoryRecipeId)));
            }
            if (_baseProductId != Guid.Empty)
            {
                db.ProductInventoryTrackings.RemoveRange(db.ProductInventoryTrackings.Where(tracking =>
                    tracking.OrganizationId == fixture.A.OrganizationId
                    && tracking.RestaurantId == fixture.A.RestaurantId
                    && tracking.ProductId == _baseProductId));
                db.BranchPrices.RemoveRange(db.BranchPrices.Where(price =>
                    price.OrganizationId == fixture.A.OrganizationId && price.ProductId == _baseProductId));
                db.BranchProducts.RemoveRange(db.BranchProducts.Where(publication =>
                    publication.OrganizationId == fixture.A.OrganizationId && publication.ProductId == _baseProductId));
                db.Products.RemoveRange(db.Products.Where(product =>
                    product.OrganizationId == fixture.A.OrganizationId && product.ProductId == _baseProductId));
            }
            if (_deliveryCorrectionTrackingProductIds.Count > 0)
            {
                db.ProductInventoryTrackings.RemoveRange(db.ProductInventoryTrackings.Where(tracking =>
                    tracking.OrganizationId == fixture.A.OrganizationId
                    && tracking.RestaurantId == fixture.A.RestaurantId
                    && _deliveryCorrectionTrackingProductIds.Contains(tracking.ProductId)));
            }
            if (_submissionInventoryItemIds.Count > 0)
            {
                db.InventoryItemUnits.RemoveRange(db.InventoryItemUnits.Where(unit =>
                    unit.OrganizationId == fixture.A.OrganizationId
                    && _submissionInventoryItemIds.Contains(unit.InventoryItemId)));
                db.InventoryBalances.RemoveRange(db.InventoryBalances.Where(balance =>
                    balance.OrganizationId == fixture.A.OrganizationId
                    && _submissionInventoryItemIds.Contains(balance.InventoryItemId)));
                db.InventoryItems.RemoveRange(db.InventoryItems.Where(item =>
                    item.OrganizationId == fixture.A.OrganizationId
                    && _submissionInventoryItemIds.Contains(item.InventoryItemId)));
            }
            db.KitchenRoutes.RemoveRange(db.KitchenRoutes.Where(route =>
                route.OrganizationId == fixture.A.OrganizationId
                && _submissionStationIds.Contains(route.KitchenStationId)));
            db.KitchenStations.RemoveRange(db.KitchenStations.Where(station =>
                station.OrganizationId == fixture.A.OrganizationId
                && _submissionStationIds.Contains(station.KitchenStationId)));

            var optionPrice = await db.BranchModifierOptionPrices.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId
                && item.ModifierOptionId == fixture.A.OptionId);
            optionPrice.Amount = _previousOptionPrice;
            optionPrice.ValidFromUtc = _previousOptionPriceValidFrom;
            optionPrice.ValidToUtc = _previousOptionPriceValidTo;
            var variantPrice = await db.BranchPrices.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId
                && item.ProductVariantId == fixture.A.VariantId);
            variantPrice.ValidFromUtc = _previousVariantPriceValidFrom;
            variantPrice.ValidToUtc = _previousVariantPriceValidTo;
            var publication = await db.BranchProducts.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.ProductId == fixture.A.ProductId);
            publication.IsEnabled = _previousPublicationEnabled;
            publication.AvailabilityStatus = _previousAvailability;
            var product = await db.Products.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductId == fixture.A.ProductId);
            product.Status = _previousProductStatus;
            var category = await db.Categories.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.CategoryId == fixture.A.CategoryId);
            category.Status = _previousCategoryStatus;
            var restaurant = await db.Restaurants.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.RestaurantId == fixture.A.RestaurantId);
            restaurant.Status = _previousRestaurantStatus;
            var branch = await db.Branches.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.BranchId == fixture.A.BranchId);
            branch.Status = _previousBranchStatus;
            var variant = await db.ProductVariants.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductVariantId == fixture.A.VariantId);
            variant.Status = _previousVariantStatus;
            var option = await db.ModifierOptions.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ModifierOptionId == fixture.A.OptionId);
            option.Status = _previousOptionStatus;
            var group = await db.ModifierGroups.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ModifierGroupId == fixture.A.GroupId);
            group.Status = _previousGroupStatus;
            var rule = await db.ProductModifierGroups.SingleAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId && item.ProductId == fixture.A.ProductId);
            rule.MinimumSelections = _previousMinimumSelections;
            rule.MaximumSelections = _previousMaximumSelections;
            if (_extraOptionId != Guid.Empty)
            {
                db.BranchModifierOptionPrices.RemoveRange(db.BranchModifierOptionPrices.Where(price =>
                    price.OrganizationId == fixture.A.OrganizationId && price.ModifierOptionId == _extraOptionId));
                db.ModifierOptions.RemoveRange(db.ModifierOptions.Where(item =>
                    item.OrganizationId == fixture.A.OrganizationId && item.ModifierOptionId == _extraOptionId));
            }
            db.OrganizationRolePermissions.RemoveRange(db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && _addedPermissions.Contains(grant.PermissionKey)));
            db.BranchOrderCounters.RemoveRange(db.BranchOrderCounters.Where(counter =>
                counter.OrganizationId == fixture.A.OrganizationId && counter.BranchId == fixture.A.BranchId));
            await db.SaveChangesAsync();
        }

        if (_foreignCustomerId != Guid.Empty)
        {
            await using var scope = fixture.CreateScope(fixture.B);
            scope.Db.CustomerConsents.RemoveRange(scope.Db.CustomerConsents.Where(consent =>
                consent.OrganizationId == fixture.B.OrganizationId && consent.CustomerId == _foreignCustomerId));
            scope.Db.Customers.RemoveRange(scope.Db.Customers.Where(customer =>
                customer.OrganizationId == fixture.B.OrganizationId && customer.CustomerId == _foreignCustomerId));
            await scope.Db.SaveChangesAsync();
        }

        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task CashPaymentRacingCloseIsIncludedOrRejectedWithoutOmission()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == lineId)).LineTotalAmount;
        }

        using var opened = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 0m });
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        using var openedJson = await JsonDocument.ParseAsync(await opened.Content.ReadAsStreamAsync());
        var sessionId = openedJson.RootElement.GetProperty("cashSessionId").GetGuid();
        var registerId = openedJson.RootElement.GetProperty("cashRegisterId").GetGuid();
        var version = openedJson.RootElement.GetProperty("version").GetBytesFromBase64();
        _cashSessionIds.Add(sessionId);
        _cashRegisterIds.Add(registerId);

        var paymentKey = Guid.NewGuid();
        var paymentTask = _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments",
            new
            {
                method = "Cash",
                amount,
                externalReference = (string?)null,
                idempotencyKey = paymentKey,
                allocations = new[] { new { orderId, orderLineId = lineId, amount } }
            });
        var closeTask = _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/close",
            new
            {
                countedAmount = 0m,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = version
            });
        var responses = await Task.WhenAll(paymentTask, closeTask);
        using var paymentResponse = responses[0];
        using var closeResponse = responses[1];
        Assert.Contains(paymentResponse.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        Assert.Contains(closeResponse.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        Guid? paymentId = null;
        Guid? movementId = null;
        if (paymentResponse.StatusCode == HttpStatusCode.OK)
        {
            using var paymentJson = await JsonDocument.ParseAsync(await paymentResponse.Content.ReadAsStreamAsync());
            paymentId = paymentJson.RootElement.GetProperty("paymentId").GetGuid();
            movementId = paymentJson.RootElement.GetProperty("cashMovementId").GetGuid();
        }
        JsonDocument closeJson;
        if (paymentId.HasValue)
        {
            Assert.Equal(HttpStatusCode.Conflict, closeResponse.StatusCode);
            using var current = await _client.GetAsync($"{Branch(fixture.A)}/cash/session");
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
            using var currentJson = await JsonDocument.ParseAsync(await current.Content.ReadAsStreamAsync());
            Assert.Equal(amount, currentJson.RootElement.GetProperty("expectedAmount").GetDecimal());
            var currentVersion = currentJson.RootElement.GetProperty("version").GetBytesFromBase64();
            using var refreshedClose = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/cash/sessions/{sessionId}/close",
                new
                {
                    countedAmount = amount,
                    differenceReasonCode = (string?)null,
                    differenceReasonText = (string?)null,
                    expectedVersion = currentVersion
                });
            Assert.Equal(HttpStatusCode.OK, refreshedClose.StatusCode);
            closeJson = await JsonDocument.ParseAsync(await refreshedClose.Content.ReadAsStreamAsync());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, paymentResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);
            closeJson = await JsonDocument.ParseAsync(await closeResponse.Content.ReadAsStreamAsync());
        }

        using (closeJson)
        {
            await using var verify = fixture.CreateScope(fixture.A);
            var session = await verify.Db.CashSessions.AsNoTracking()
                .SingleAsync(item => item.CashSessionId == sessionId);
            var movements = await verify.Db.CashMovements.AsNoTracking()
                .Where(item => item.CashSessionId == sessionId)
                .ToArrayAsync();
            var actualExpected = session.OpeningAmount
                + movements.Where(item => item.Direction == CashMovementDirection.In).Sum(item => item.Amount)
                - movements.Where(item => item.Direction == CashMovementDirection.Out).Sum(item => item.Amount);
            Assert.Equal(actualExpected, session.ClosingExpectedAmount);
            Assert.Equal(actualExpected, closeJson.RootElement.GetProperty("closingExpectedAmount").GetDecimal());
            Assert.Equal(paymentId.HasValue ? 1 : 0, movements.Length);
            Assert.Equal(paymentId.HasValue ? 1 : 0, await verify.Db.Payments.CountAsync(item =>
                item.OrderId == orderId && item.IdempotencyKey == paymentKey));
            if (paymentId.HasValue)
            {
                var movement = Assert.Single(movements);
                Assert.Equal(paymentId, movement.PaymentId);
                Assert.Equal(movementId, movement.CashMovementId);
                Assert.Equal("SALE_PAYMENT", movement.ReasonCode);
            }
        }
    }

    [Fact]
    public async Task CounterCashRequiresOpenMainAndCreatesOneLinkedMovement()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == lineId)).LineTotalAmount;
        }

        var key = Guid.NewGuid();
        var request = new
        {
            method = "Cash",
            amount,
            externalReference = (string?)null,
            idempotencyKey = key,
            allocations = new[] { new { orderId, orderLineId = lineId, amount } }
        };
        using (var noOpenSession = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments", request))
        {
            Assert.Equal(HttpStatusCode.Conflict, noOpenSession.StatusCode);
        }

        var cashRegisterId = Guid.NewGuid();
        var cashSessionId = Guid.NewGuid();
        _cashRegisterIds.Add(cashRegisterId);
        _cashSessionIds.Add(cashSessionId);
        var now = DateTime.UtcNow;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.CashRegisters.Add(new CashRegister
            {
                CashRegisterId = cashRegisterId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                Code = "MAIN",
                Name = "Main register",
                Status = CashRegisterStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            scope.Db.CashSessions.Add(new CashSession
            {
                CashSessionId = cashSessionId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                CashRegisterId = cashRegisterId,
                Status = CashSessionStatus.Open,
                OpeningAmount = 0m,
                OpenedAtUtc = now,
                OpenedByUserId = fixture.Administrator.Id
            });
            await scope.Db.SaveChangesAsync();
        }
        byte[] versionBeforePayment;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            versionBeforePayment = await scope.Db.CashSessions.AsNoTracking()
                .Where(item => item.CashSessionId == cashSessionId)
                .Select(item => item.Version)
                .SingleAsync();
        }

        Guid paymentId;
        Guid movementId;
        using (var created = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments", request))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var json = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
            paymentId = json.RootElement.GetProperty("paymentId").GetGuid();
            movementId = json.RootElement.GetProperty("cashMovementId").GetGuid();
            Assert.Equal(cashSessionId, json.RootElement.GetProperty("cashSessionId").GetGuid());
        }
        using (var replay = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments", request))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var json = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
            Assert.Equal(paymentId, json.RootElement.GetProperty("paymentId").GetGuid());
            Assert.Equal(movementId, json.RootElement.GetProperty("cashMovementId").GetGuid());
        }

        await using var verify = fixture.CreateScope(fixture.A);
        var payment = await verify.Db.Payments.SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal(cashSessionId, payment.CashSessionId);
        var sessionAfterPayment = await verify.Db.CashSessions.AsNoTracking()
            .SingleAsync(item => item.CashSessionId == cashSessionId);
        Assert.NotEqual(versionBeforePayment, sessionAfterPayment.Version);
        var movement = await verify.Db.CashMovements.SingleAsync(item => item.PaymentId == paymentId);
        Assert.Equal(movementId, movement.CashMovementId);
        Assert.Equal(CashMovementDirection.In, movement.Direction);
        Assert.Equal("SALE_PAYMENT", movement.ReasonCode);
        Assert.Equal(amount, movement.Amount);
        Assert.Equal(key, movement.IdempotencyKey);

        using var current = await _client.GetAsync($"{Branch(fixture.A)}/cash/session");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        using var currentJson = await JsonDocument.ParseAsync(await current.Content.ReadAsStreamAsync());
        var currentVersion = currentJson.RootElement.GetProperty("version").GetBytesFromBase64();
        Assert.Equal(sessionAfterPayment.Version, currentVersion);
        using var close = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{cashSessionId}/close",
            new
            {
                countedAmount = amount,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = currentVersion
            });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using var closedJson = await JsonDocument.ParseAsync(await close.Content.ReadAsStreamAsync());
        Assert.Equal(amount, closedJson.RootElement.GetProperty("closingExpectedAmount").GetDecimal());
    }

    [Fact]
    public async Task CashRefundsArePartialIdempotentAndInvalidateCashSessionVersion()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = await scope.Db.OrderLines.AsNoTracking()
                .Where(line => line.OrderLineId == lineId)
                .Select(line => line.LineTotalAmount)
                .SingleAsync();
        }

        var cashSessionId = await OpenCashSessionForRefundAsync();
        Guid paymentId;
        using (var payment = await RecordOrderPaymentAsync(
            orderId, lineId, "Cash", amount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            paymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }
        using (var otherBranch = await _client.GetAsync(
            $"/api/organizations/{fixture.A.OrganizationId}/restaurants/{fixture.A.RestaurantId}" +
            $"/branches/{Guid.NewGuid()}/payments/{paymentId}/refund-context"))
        {
            Assert.Equal(HttpStatusCode.NotFound, otherBranch.StatusCode);
        }
        byte[] versionBeforeRefund;
        using (var summary = await _client.GetAsync($"{Branch(fixture.A)}/cash/session"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            versionBeforeRefund = json.RootElement.GetProperty("version").GetBytesFromBase64();
            Assert.Equal(amount, json.RootElement.GetProperty("expectedAmount").GetDecimal());
        }

        using (var cancelled = await CancelLineAsync(
            fixture.A, orderId, lineId, "CUSTOMER_REQUEST", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }
        OrderPaymentStatus paymentStatusAfterCancellation;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            paymentStatusAfterCancellation = (await scope.Db.Orders.AsNoTracking()
                .SingleAsync(order => order.OrderId == orderId)).PaymentStatus;
        }

        using (var context = await _client.GetAsync(PaymentRefundContextUrl(fixture.A, paymentId)))
        {
            Assert.Equal(HttpStatusCode.OK, context.StatusCode);
            using var json = await JsonDocument.ParseAsync(await context.Content.ReadAsStreamAsync());
            Assert.Equal("Cash", json.RootElement.GetProperty("method").GetString());
            Assert.Equal(amount, json.RootElement.GetProperty("amount").GetDecimal());
            Assert.Equal(0m, json.RootElement.GetProperty("refundedAmount").GetDecimal());
            Assert.Equal(amount, json.RootElement.GetProperty("eligibleAmount").GetDecimal());
            var allocation = Assert.Single(json.RootElement.GetProperty("allocations").EnumerateArray());
            Assert.Equal("Cancelled", allocation.GetProperty("lineStatus").GetString());
            Assert.Equal(amount, allocation.GetProperty("paidAmount").GetDecimal());
        }

        var firstAmount = decimal.Floor(amount * 50m) / 100m;
        Assert.True(firstAmount > 0m && firstAmount < amount);
        var firstKey = Guid.NewGuid();
        var firstRequest = RefundRequest(
            orderId, lineId, firstAmount, firstKey, "OTHER", "Customer refund");
        Guid firstRefundId;
        Guid firstMovementId;
        using (var refund = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId), firstRequest))
        {
            Assert.Equal(HttpStatusCode.OK, refund.StatusCode);
            using var json = await JsonDocument.ParseAsync(await refund.Content.ReadAsStreamAsync());
            firstRefundId = json.RootElement.GetProperty("paymentRefundId").GetGuid();
            firstMovementId = json.RootElement.GetProperty("cashMovementId").GetGuid();
            Assert.Equal(firstAmount, json.RootElement.GetProperty("amount").GetDecimal());
        }
        using (var replay = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId), firstRequest))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var json = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
            Assert.Equal(firstRefundId, json.RootElement.GetProperty("paymentRefundId").GetGuid());
            Assert.Equal(firstMovementId, json.RootElement.GetProperty("cashMovementId").GetGuid());
        }
        using (var mismatch = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, firstAmount + 0.01m, firstKey, "OTHER", "Customer refund")))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        }

        using (var summary = await _client.GetAsync($"{Branch(fixture.A)}/cash/session"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal(amount - firstAmount, json.RootElement.GetProperty("expectedAmount").GetDecimal());
            Assert.NotEqual(versionBeforeRefund, json.RootElement.GetProperty("version").GetBytesFromBase64());
        }

        var remainingAmount = amount - firstAmount;
        using (var refund = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, remainingAmount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.OK, refund.StatusCode);
        }
        using (var excess = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, 0.01m, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.Conflict, excess.StatusCode);
        }
        using (var context = await _client.GetAsync(PaymentRefundContextUrl(fixture.A, paymentId)))
        {
            Assert.Equal(HttpStatusCode.OK, context.StatusCode);
            using var json = await JsonDocument.ParseAsync(await context.Content.ReadAsStreamAsync());
            Assert.Equal(amount, json.RootElement.GetProperty("refundedAmount").GetDecimal());
            Assert.Equal(0m, json.RootElement.GetProperty("eligibleAmount").GetDecimal());
        }

        using (var closeWithStaleVersion = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{cashSessionId}/close",
            new
            {
                countedAmount = 0m,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = versionBeforeRefund
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, closeWithStaleVersion.StatusCode);
        }

        await using (var verify = fixture.CreateScope(fixture.A))
        {
            var payment = await verify.Db.Payments.AsNoTracking()
                .SingleAsync(item => item.PaymentId == paymentId);
            Assert.Equal(amount, payment.Amount);
            var refunds = await verify.Db.PaymentRefunds.AsNoTracking()
                .Where(refund => refund.PaymentId == paymentId)
                .OrderBy(refund => refund.RefundedAtUtc)
                .ToArrayAsync();
            Assert.Equal(2, refunds.Length);
            Assert.Equal(amount, refunds.Sum(refund => refund.Amount));
            var refundIds = refunds.Select(refund => refund.PaymentRefundId).ToArray();
            var movements = await verify.Db.CashMovements.AsNoTracking()
                .Where(movement => movement.RefundId.HasValue
                    && refundIds.Contains(movement.RefundId.Value))
                .ToArrayAsync();
            Assert.Equal(2, movements.Length);
            Assert.All(movements, movement =>
            {
                Assert.Equal(CashMovementDirection.Out, movement.Direction);
                Assert.Equal("CASH_REFUND", movement.ReasonCode);
                Assert.Null(movement.PaymentId);
            });
            Assert.Contains(movements, movement => movement.CashMovementId == firstMovementId);
            Assert.Equal(paymentStatusAfterCancellation,
                (await verify.Db.Orders.AsNoTracking().SingleAsync(order => order.OrderId == orderId))
                    .PaymentStatus);
            Assert.Equal(3, await verify.Db.CashMovements.CountAsync(movement =>
                movement.CashSessionId == cashSessionId));
        }
    }

    [Fact]
    public async Task MixedPaymentsRequireCorrectionAndOnlyCashCanBeRefunded()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal total;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            total = await scope.Db.OrderLines.AsNoTracking()
                .Where(line => line.OrderLineId == lineId)
                .Select(line => line.LineTotalAmount)
                .SingleAsync();
        }
        var cashAmount = decimal.Floor(total * 50m) / 100m;
        var cardAmount = total - cashAmount;
        Assert.True(cashAmount > 0m && cardAmount > 0m);
        await OpenCashSessionForRefundAsync();

        Guid cashPaymentId;
        using (var payment = await RecordOrderPaymentAsync(
            orderId, lineId, "Cash", cashAmount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            cashPaymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }
        Guid cardPaymentId;
        using (var payment = await RecordOrderPaymentAsync(
            orderId, lineId, "Card", cardAmount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            cardPaymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }

        using (var denied = await CancelLineAsync(
            fixture.A, orderId, lineId, "PAYMENT_ISSUE", null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        await SetPermissionAsync("orders.correct_paid_non_cash", granted: true);
        try
        {
            using var cancelled = await CancelLineAsync(
                fixture.A, orderId, lineId, "PAYMENT_ISSUE", null);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("orders.correct_paid_non_cash", granted: false);
        }

        using (var cashRefund = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, cashPaymentId),
            RefundRequest(orderId, lineId, cashAmount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.OK, cashRefund.StatusCode);
        }
        using (var cardRefund = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, cardPaymentId),
            RefundRequest(orderId, lineId, cardAmount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.Conflict, cardRefund.StatusCode);
        }
        using (var cashContext = await _client.GetAsync(
            PaymentRefundContextUrl(fixture.A, cashPaymentId)))
        using (var cardContext = await _client.GetAsync(
            PaymentRefundContextUrl(fixture.A, cardPaymentId)))
        {
            Assert.Equal(HttpStatusCode.OK, cashContext.StatusCode);
            Assert.Equal(HttpStatusCode.OK, cardContext.StatusCode);
            using var cashJson = await JsonDocument.ParseAsync(await cashContext.Content.ReadAsStreamAsync());
            using var cardJson = await JsonDocument.ParseAsync(await cardContext.Content.ReadAsStreamAsync());
            Assert.Equal(cashAmount, cashJson.RootElement.GetProperty("refundedAmount").GetDecimal());
            Assert.Equal(0m, cashJson.RootElement.GetProperty("eligibleAmount").GetDecimal());
            Assert.Equal("Card", cardJson.RootElement.GetProperty("method").GetString());
            Assert.Equal(0m, cardJson.RootElement.GetProperty("eligibleAmount").GetDecimal());
        }
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await verify.Db.PaymentRefunds.CountAsync(refund =>
            refund.PaymentId == cashPaymentId || refund.PaymentId == cardPaymentId));
    }

    [Fact]
    public async Task RefundRequiresCancelledLineOpenCashAndItsPaymentAllocation()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        var (otherOrderId, otherLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = await scope.Db.OrderLines.AsNoTracking()
                .Where(line => line.OrderLineId == lineId)
                .Select(line => line.LineTotalAmount)
                .SingleAsync();
        }
        var cashSessionId = await OpenCashSessionForRefundAsync();
        Guid paymentId;
        using (var payment = await RecordOrderPaymentAsync(
            orderId, lineId, "Cash", amount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            paymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }
        using (var activeLine = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, amount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.Conflict, activeLine.StatusCode);
        }
        Guid otherPaymentId;
        decimal otherAmount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            otherAmount = await scope.Db.OrderLines.AsNoTracking()
                .Where(line => line.OrderLineId == otherLineId)
                .Select(line => line.LineTotalAmount)
                .SingleAsync();
        }
        using (var payment = await RecordOrderPaymentAsync(
            otherOrderId, otherLineId, "Cash", otherAmount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            otherPaymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }
        using (var cancelled = await CancelLineAsync(
            fixture.A, orderId, lineId, "CUSTOMER_REQUEST", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }
        using (var wrongPaymentAllocation = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(otherOrderId, otherLineId, otherAmount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.Conflict, wrongPaymentAllocation.StatusCode);
        }
        using (var missingOtherReason = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, 0.01m, Guid.NewGuid(), "OTHER", null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingOtherReason.StatusCode);
        }
        using (var excessivePrecision = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, 0.001m, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, excessivePrecision.StatusCode);
        }
        using (var duplicateAllocation = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            new
            {
                reasonCode = "PAYMENT_ISSUE",
                reasonText = (string?)null,
                idempotencyKey = Guid.NewGuid(),
                allocations = new[]
                {
                    new { orderId, orderLineId = lineId, amount = 0.01m },
                    new { orderId, orderLineId = lineId, amount = 0.01m }
                }
            }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, duplicateAllocation.StatusCode);
        }

        using (var summary = await _client.GetAsync($"{Branch(fixture.A)}/cash/session"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            using var close = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/cash/sessions/{cashSessionId}/close",
                new
                {
                    countedAmount = amount + otherAmount,
                    differenceReasonCode = (string?)null,
                    differenceReasonText = (string?)null,
                    expectedVersion = json.RootElement.GetProperty("version").GetBytesFromBase64()
                });
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }
        using (var closedCash = await _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, amount, Guid.NewGuid(), "PAYMENT_ISSUE", null)))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedCash.StatusCode);
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Empty(await verify.Db.PaymentRefunds.AsNoTracking()
            .Where(refund => refund.PaymentId == paymentId || refund.PaymentId == otherPaymentId)
            .ToArrayAsync());
    }

    [Fact]
    public async Task ConcurrentRefundsCannotExceedOnePaymentAllocation()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = await scope.Db.OrderLines.AsNoTracking()
                .Where(line => line.OrderLineId == lineId)
                .Select(line => line.LineTotalAmount)
                .SingleAsync();
        }
        await OpenCashSessionForRefundAsync();
        Guid paymentId;
        using (var payment = await RecordOrderPaymentAsync(
            orderId, lineId, "Cash", amount, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
            using var json = await JsonDocument.ParseAsync(await payment.Content.ReadAsStreamAsync());
            paymentId = json.RootElement.GetProperty("paymentId").GetGuid();
        }
        using (var cancelled = await CancelLineAsync(
            fixture.A, orderId, lineId, "CUSTOMER_REQUEST", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }

        var first = _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, amount, Guid.NewGuid(), "PAYMENT_ISSUE", null));
        var second = _client.PostAsJsonAsync(
            PaymentRefundUrl(fixture.A, paymentId),
            RefundRequest(orderId, lineId, amount, Guid.NewGuid(), "PAYMENT_ISSUE", null));
        var responses = await Task.WhenAll(first, second);
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];
        Assert.Contains(firstResponse.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        Assert.Contains(secondResponse.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await verify.Db.PaymentRefunds.CountAsync(refund => refund.PaymentId == paymentId));
        Assert.Equal(1, await verify.Db.CashMovements.CountAsync(movement =>
            movement.RefundId.HasValue && movement.Direction == CashMovementDirection.Out));
    }

    [Fact]
    public async Task RefundEndpointsRequireRefundPermission()
    {
        var paymentId = Guid.NewGuid();
        var request = RefundRequest(Guid.NewGuid(), Guid.NewGuid(), 1m, Guid.NewGuid(), "PAYMENT_ISSUE", null);
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "payments.refund_cash",
            () => _client.GetAsync(PaymentRefundContextUrl(fixture.A, paymentId))));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "payments.refund_cash",
            () => _client.PostAsJsonAsync(PaymentRefundUrl(fixture.A, paymentId), request)));
    }

    [Fact]
    public async Task CounterPaymentsAllocatePartiallyReplayIdempotentlyAndUpdateSummary()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 2, []);
        decimal lineAmount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            lineAmount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == lineId)).LineTotalAmount;
        }

        var firstAmount = lineAmount / 2m;
        var firstKey = Guid.NewGuid();
        var firstRequest = new
        {
            method = "Card",
            amount = firstAmount,
            externalReference = "terminal-1",
            idempotencyKey = firstKey,
            allocations = new[] { new { orderId, orderLineId = lineId, amount = firstAmount } }
        };
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "payments.record",
            () => _client.PostAsJsonAsync($"{Orders(fixture.A)}/{orderId}/payments", firstRequest)));
        using var first = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments", firstRequest);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstJson = await JsonDocument.ParseAsync(await first.Content.ReadAsStreamAsync());
        var paymentId = firstJson.RootElement.GetProperty("paymentId").GetGuid();
        Assert.Equal(JsonValueKind.Null, firstJson.RootElement.GetProperty("cashMovementId").ValueKind);

        using var replay = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments", firstRequest);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayJson = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
        Assert.Equal(paymentId, replayJson.RootElement.GetProperty("paymentId").GetGuid());

        using (var mismatchedReplay = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments",
            new
            {
                method = "BankTransfer",
                amount = firstAmount,
                externalReference = "terminal-1",
                idempotencyKey = firstKey,
                allocations = new[] { new { orderId, orderLineId = lineId, amount = firstAmount } }
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatchedReplay.StatusCode);
        }

        using (var partialSummary = await _client.GetAsync(
            $"{Orders(fixture.A)}/{orderId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, partialSummary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await partialSummary.Content.ReadAsStreamAsync());
            Assert.Equal("PartiallyPaid", json.RootElement.GetProperty("paymentStatus").GetString());
            Assert.Equal(firstAmount, json.RootElement.GetProperty("paidAmount").GetDecimal());
            Assert.Equal(firstAmount, json.RootElement.GetProperty("balanceAmount").GetDecimal());
        }

        using (var overpayment = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments",
            new
            {
                method = "Card",
                amount = lineAmount,
                externalReference = (string?)null,
                idempotencyKey = Guid.NewGuid(),
                allocations = new[] { new { orderId, orderLineId = lineId, amount = lineAmount } }
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, overpayment.StatusCode);
        }

        var secondKey = Guid.NewGuid();
        using var second = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments",
            new
            {
                method = "BankTransfer",
                amount = lineAmount - firstAmount,
                externalReference = (string?)null,
                idempotencyKey = secondKey,
                allocations = new[]
                {
                    new { orderId, orderLineId = lineId, amount = lineAmount - firstAmount }
                }
            });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var secondJson = await JsonDocument.ParseAsync(await second.Content.ReadAsStreamAsync());
        var secondPaymentId = secondJson.RootElement.GetProperty("paymentId").GetGuid();
        Assert.Equal(JsonValueKind.Null, secondJson.RootElement.GetProperty("cashMovementId").ValueKind);
        using (var summary = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal("Paid", json.RootElement.GetProperty("paymentStatus").GetString());
            Assert.Equal(lineAmount, json.RootElement.GetProperty("paidAmount").GetDecimal());
            Assert.Equal(0m, json.RootElement.GetProperty("balanceAmount").GetDecimal());
            Assert.Equal(2, json.RootElement.GetProperty("payments").GetArrayLength());
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(2, await verify.Db.Payments.CountAsync(payment =>
            payment.OrganizationId == fixture.A.OrganizationId
            && payment.BranchId == fixture.A.BranchId
            && payment.RecordedByUserId == fixture.Administrator.Id
            && (payment.IdempotencyKey == firstKey || payment.IdempotencyKey == secondKey)));
        Assert.Equal(0, await verify.Db.CashMovements.CountAsync(movement =>
            movement.OrganizationId == fixture.A.OrganizationId
            && movement.PaymentId.HasValue
            && (movement.PaymentId == paymentId || movement.PaymentId == secondPaymentId)));
    }

    [Fact]
    public async Task ConcurrentCounterPaymentsCannotOverAllocateAnOrder()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, []);
        decimal amount;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            amount = (await scope.Db.OrderLines.AsNoTracking()
                .SingleAsync(line => line.OrderLineId == lineId)).LineTotalAmount;
        }

        Task<HttpResponseMessage> PostPayment(Guid key) =>
            _client.PostAsJsonAsync(
                $"{Orders(fixture.A)}/{orderId}/payments",
                new
                {
                    method = "Card",
                    amount,
                    externalReference = (string?)null,
                    idempotencyKey = key,
                    allocations = new[] { new { orderId, orderLineId = lineId, amount } }
                });

        var responses = await Task.WhenAll(PostPayment(Guid.NewGuid()), PostPayment(Guid.NewGuid()));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await verify.Db.Payments.CountAsync(payment =>
            payment.OrganizationId == fixture.A.OrganizationId
            && payment.BranchId == fixture.A.BranchId
            && payment.RecordedByUserId == fixture.Administrator.Id
            && payment.OrderId == orderId));
        Assert.Equal(OrderPaymentStatus.Paid,
            (await verify.Db.Orders.SingleAsync(order => order.OrderId == orderId)).PaymentStatus);
    }

    [Fact]
    public async Task DeliveryCorrectionCanUseItsOwnPermissionAndKeepsContextFlagsSeparate()
    {
        var otherOrderPermissions = new[]
        {
            "orders.read", "orders.create", "orders.submit", "orders.cancel_unserved_lines",
            "customers.read", "kitchen.mark_delivered"
        };
        foreach (var permission in otherOrderPermissions)
            await SetPermissionAsync(permission, granted: false);
        try
        {
            using var context = await _client.GetAsync($"/api/organizations/{fixture.A.OrganizationId}/orders/context");
            Assert.Equal(HttpStatusCode.OK, context.StatusCode);
            using var contextJson = await JsonDocument.ParseAsync(await context.Content.ReadAsStreamAsync());
            var restaurant = Assert.Single(contextJson.RootElement.EnumerateArray().ToArray());
            var branch = Assert.Single(restaurant.GetProperty("branches").EnumerateArray().ToArray());
            Assert.True(branch.GetProperty("canCorrectDeliveryError").GetBoolean());
            Assert.False(branch.GetProperty("canRead").GetBoolean());
            Assert.False(branch.GetProperty("canCreate").GetBoolean());
            Assert.False(branch.GetProperty("canSubmit").GetBoolean());
            Assert.False(branch.GetProperty("canCancelUnservedLines").GetBoolean());
            Assert.False(branch.GetProperty("canMarkDelivered").GetBoolean());

            using var catalog = await _client.GetAsync($"{Orders(fixture.A)}/delivery-correction-catalog");
            Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
            using var catalogJson = await JsonDocument.ParseAsync(await catalog.Content.ReadAsStreamAsync());
            var productIds = catalogJson.RootElement.GetProperty("categories").EnumerateArray()
                .SelectMany(category => category.GetProperty("products").EnumerateArray())
                .Select(product => product.GetProperty("productId").GetGuid());
            Assert.Contains(fixture.A.ProductId, productIds);
            Assert.DoesNotContain(fixture.B.ProductId, productIds);
        }
        finally
        {
            foreach (var permission in otherOrderPermissions)
                await SetPermissionAsync(permission, granted: true);
        }
    }

    [Fact]
    public async Task DeliveryCorrectionCreatesZeroPriceReplacementReplaysAndSubmitsNormally()
    {
        var (orderId, originalLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 2, [fixture.A.OptionId]);
        await SetOrderAndLineStateAsync(
            orderId, originalLineId, OrderStatus.Fulfilled, OrderPaymentStatus.Paid, OrderLineStatus.Delivered);
        decimal totalBefore;
        decimal subtotalBefore;
        decimal originalUnitAmount;
        decimal originalLineTotal;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            var line = await scope.Db.OrderLines.SingleAsync(item => item.OrderLineId == originalLineId);
            subtotalBefore = order.SubtotalAmount;
            totalBefore = order.TotalAmount;
            originalUnitAmount = line.UnitAmount;
            originalLineTotal = line.LineTotalAmount;
        }

        var key = Guid.NewGuid();
        var request = DeliveryCorrectionRequest(
            key,
            fixture.A.SpareProductId,
            null,
            fixture.A.ProductId,
            fixture.A.VariantId,
            [fixture.A.OptionId],
            "  Sin cebolla  ",
            "  Entrega incorrecta  ");
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "orders.read",
            () => CorrectDeliveryAsync(fixture.A, orderId, originalLineId, key, request)));
        using var created = await CorrectDeliveryAsync(fixture.A, orderId, originalLineId, key, request);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var result = createdJson.RootElement;
        var correctionId = result.GetProperty("correctionId").GetGuid();
        var replacementLineId = result.GetProperty("replacementOrderLineId").GetGuid();
        Assert.Equal(2, result.GetProperty("quantity").GetInt32());
        Assert.Equal("RESTAURANT_DELIVERY_ERROR", result.GetProperty("reasonCode").GetString());
        Assert.Equal("Entrega incorrecta", result.GetProperty("reasonText").GetString());
        Assert.Equal("Submitted", result.GetProperty("orderStatus").GetString());
        Assert.Equal("Open", result.GetProperty("replacementLineStatus").GetString());
        Assert.Equal("Paid", result.GetProperty("paymentStatus").GetString());
        Assert.Equal(subtotalBefore, result.GetProperty("subtotalAmount").GetDecimal());
        Assert.Equal(totalBefore, result.GetProperty("totalAmount").GetDecimal());
        Assert.Empty(result.GetProperty("inventoryMovementIds").EnumerateArray());

        using var replay = await CorrectDeliveryAsync(fixture.A, orderId, originalLineId, key, request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using (var replayJson = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync()))
            Assert.Equal(correctionId, replayJson.RootElement.GetProperty("correctionId").GetGuid());
        using var conflictingReplay = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            originalLineId,
            key,
            DeliveryCorrectionRequest(
                key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId,
                [fixture.A.OptionId], "Sin cebolla", "Otro motivo"));
        Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);

        using (var detail = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var detailJson = await JsonDocument.ParseAsync(await detail.Content.ReadAsStreamAsync());
            var lines = detailJson.RootElement.GetProperty("lines").EnumerateArray().ToArray();
            var original = Assert.Single(lines, line =>
                line.GetProperty("orderLineId").GetGuid() == originalLineId);
            var replacement = Assert.Single(lines, line =>
                line.GetProperty("orderLineId").GetGuid() == replacementLineId);
            foreach (var line in new[] { original, replacement })
            {
                var link = Assert.Single(line.GetProperty("deliveryCorrections").EnumerateArray());
                Assert.Equal(originalLineId, link.GetProperty("originalOrderLineId").GetGuid());
                Assert.Equal(replacementLineId, link.GetProperty("replacementOrderLineId").GetGuid());
            }
        }

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            var original = await scope.Db.OrderLines.SingleAsync(item => item.OrderLineId == originalLineId);
            var replacement = await scope.Db.OrderLines.SingleAsync(item => item.OrderLineId == replacementLineId);
            var correction = await scope.Db.OrderDeliveryCorrections.SingleAsync(item =>
                item.OrderDeliveryCorrectionId == correctionId);
            Assert.Equal(OrderStatus.Submitted, order.Status);
            Assert.Equal(OrderPaymentStatus.Paid, order.PaymentStatus);
            Assert.Equal(subtotalBefore, order.SubtotalAmount);
            Assert.Equal(totalBefore, order.TotalAmount);
            Assert.Equal(originalUnitAmount, original.UnitAmount);
            Assert.Equal(originalLineTotal, original.LineTotalAmount);
            Assert.Equal(OrderLineStatus.Delivered, original.Status);
            Assert.Equal(2, replacement.Quantity);
            Assert.Equal(0, replacement.UnitAmount);
            Assert.Equal(0, replacement.LineTotalAmount);
            Assert.Equal("Sin cebolla", replacement.Note);
            Assert.Equal("Soup", correction.ActualDeliveredProductNameSnapshot);
            Assert.Equal("RESTAURANT_DELIVERY_ERROR", correction.ReasonCode);
            Assert.Single(await scope.Db.OrderLineModifiers.Where(item =>
                item.OrderLineId == replacementLineId && item.UnitAmount == 0).ToArrayAsync());
            Assert.Single(await scope.Db.OrderStatusHistory.Where(history =>
                history.OrderId == orderId && history.FromStatus == OrderStatus.Fulfilled
                && history.ToStatus == OrderStatus.Submitted
                && history.ReasonCode == "RESTAURANT_DELIVERY_ERROR").ToArrayAsync());
            Assert.Equal(1, await scope.Db.OrganizationAuditEvents.CountAsync(audit =>
                audit.OrganizationId == fixture.A.OrganizationId
                && audit.SubjectId == correctionId
                && audit.ActionCode == "orders.delivery_correction.created"));
            Assert.Equal(1, await scope.Db.OrganizationAuditEvents.CountAsync(audit =>
                audit.OrganizationId == fixture.A.OrganizationId
                && audit.SubjectId == replacementLineId
                && audit.ActionCode == "orders.delivery_correction.replacement_line_created"));
            Assert.Equal(1, await scope.Db.OrganizationAuditEvents.CountAsync(audit =>
                audit.OrganizationId == fixture.A.OrganizationId
                && audit.SubjectId == orderId
                && audit.ActionCode == "orders.delivery_correction.order_reopened"));
        }

        await AddDefaultKitchenStationAsync();
        using var submission = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submission.StatusCode);
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderLineStatus.Queued,
            (await verify.Db.OrderLines.SingleAsync(item => item.OrderLineId == replacementLineId)).Status);
        Assert.Equal(1, await verify.Db.KitchenRounds.CountAsync(round => round.OrderId == orderId));
    }

    [Theory]
    [InlineData(OrderPaymentStatus.Unpaid)]
    [InlineData(OrderPaymentStatus.PartiallyPaid)]
    [InlineData(OrderPaymentStatus.Paid)]
    public async Task DeliveryCorrectionPreservesSubmittedOrderAndPaymentState(OrderPaymentStatus paymentStatus)
    {
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, []);
        await SetOrderAndLineStateAsync(
            orderId, lineId, OrderStatus.Submitted, paymentStatus, OrderLineStatus.Delivered);
        var key = Guid.NewGuid();
        using var response = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            lineId,
            key,
            DeliveryCorrectionRequest(
                key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Submitted", json.RootElement.GetProperty("orderStatus").GetString());
        Assert.Equal(paymentStatus.ToString(), json.RootElement.GetProperty("paymentStatus").GetString());
        await using var scope = fixture.CreateScope(fixture.A);
        Assert.Equal(0, await scope.Db.OrderStatusHistory.CountAsync(history =>
            history.OrderId == orderId && history.FromStatus == OrderStatus.Submitted
            && history.ToStatus == OrderStatus.Submitted));
    }

    [Theory]
    [InlineData(OrderStatus.Open, OrderLineStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled, OrderLineStatus.Delivered)]
    [InlineData(OrderStatus.Submitted, OrderLineStatus.Open)]
    [InlineData(OrderStatus.Submitted, OrderLineStatus.Queued)]
    [InlineData(OrderStatus.Submitted, OrderLineStatus.Preparing)]
    [InlineData(OrderStatus.Submitted, OrderLineStatus.Ready)]
    [InlineData(OrderStatus.Submitted, OrderLineStatus.Cancelled)]
    public async Task DeliveryCorrectionRejectsIneligibleOrderAndLineStates(
        OrderStatus orderStatus,
        OrderLineStatus lineStatus)
    {
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, []);
        await SetOrderAndLineStateAsync(orderId, lineId, orderStatus, OrderPaymentStatus.Unpaid, lineStatus);
        var key = Guid.NewGuid();
        using var response = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            lineId,
            key,
            DeliveryCorrectionRequest(
                key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var scope = fixture.CreateScope(fixture.A);
        Assert.False(await scope.Db.OrderDeliveryCorrections.AnyAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId && item.IdempotencyKey == key));
    }

    [Fact]
    public async Task DeliveryCorrectionRejectsOutOfScopeProductsVariantsAndInvalidOptions()
    {
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, []);
        await SetOrderAndLineStateAsync(
            orderId, lineId, OrderStatus.Fulfilled, OrderPaymentStatus.Unpaid, OrderLineStatus.Delivered);

        var foreignActualKey = Guid.NewGuid();
        var foreignActualVariantKey = Guid.NewGuid();
        var foreignReplacementKey = Guid.NewGuid();
        var foreignReplacementVariantKey = Guid.NewGuid();
        var invalidOptionKey = Guid.NewGuid();
        var invalidRequests = new[]
        {
            (Key: foreignActualKey, Request: (object)DeliveryCorrectionRequest(
                foreignActualKey, fixture.B.SpareProductId, null, fixture.A.ProductId,
                fixture.A.VariantId, [], null, null), Status: HttpStatusCode.NotFound),
            (Key: foreignActualVariantKey, Request: (object)DeliveryCorrectionRequest(
                foreignActualVariantKey, fixture.A.SpareProductId, fixture.B.VariantId, fixture.A.ProductId,
                fixture.A.VariantId, [], null, null), Status: HttpStatusCode.NotFound),
            (Key: foreignReplacementKey, Request: (object)DeliveryCorrectionRequest(
                foreignReplacementKey, fixture.A.SpareProductId, null, fixture.B.SpareProductId, null, [], null, null),
                Status: HttpStatusCode.NotFound),
            (Key: foreignReplacementVariantKey, Request: (object)DeliveryCorrectionRequest(
                foreignReplacementVariantKey, fixture.A.SpareProductId, null, fixture.A.ProductId,
                fixture.B.VariantId, [], null, null), Status: HttpStatusCode.NotFound),
            (Key: invalidOptionKey, Request: (object)DeliveryCorrectionRequest(
                invalidOptionKey, fixture.A.SpareProductId, null, fixture.A.ProductId,
                fixture.A.VariantId, [fixture.B.OptionId], null, null), Status: HttpStatusCode.BadRequest)
        };
        foreach (var item in invalidRequests)
        {
            using var response = await CorrectDeliveryAsync(
                fixture.A, orderId, lineId, item.Key, item.Request);
            Assert.Equal(item.Status, response.StatusCode);
        }
        var unknownPropertyKey = Guid.NewGuid();
        _deliveryCorrectionKeys.Add(unknownPropertyKey);
        using (var unknownProperty = await _client.PostAsJsonAsync(
            DeliveryCorrectionUrl(fixture.A, orderId, lineId),
            new
            {
                actualDeliveredProductId = fixture.A.SpareProductId,
                actualDeliveredProductVariantId = (Guid?)null,
                replacementProductId = fixture.A.ProductId,
                replacementProductVariantId = (Guid?)fixture.A.VariantId,
                replacementModifierOptionIds = Array.Empty<Guid>(),
                replacementNote = (string?)null,
                reasonText = (string?)null,
                idempotencyKey = unknownPropertyKey,
                quantity = 999
            }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownProperty.StatusCode);
        }

        await using var scope = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await scope.Db.OrderLines.CountAsync(item => item.OrderId == orderId));
        Assert.False(await scope.Db.OrderDeliveryCorrections.AnyAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId && item.OrderId == orderId));
    }

    [Fact]
    public async Task ConcurrentDeliveryCorrectionRetriesCreateOneCorrection()
    {
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, []);
        await SetOrderAndLineStateAsync(
            orderId, lineId, OrderStatus.Fulfilled, OrderPaymentStatus.Unpaid, OrderLineStatus.Delivered);
        var key = Guid.NewGuid();
        var request = DeliveryCorrectionRequest(
            key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null);
        _deliveryCorrectionKeys.Add(key);
        var url = DeliveryCorrectionUrl(fixture.A, orderId, lineId);
        using var first = await _client.PostAsJsonAsync(url, request);
        using var second = await _client.PostAsJsonAsync(url, request);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await scope.Db.OrderDeliveryCorrections.CountAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId && item.IdempotencyKey == key));
        Assert.Equal(2, await scope.Db.OrderLines.CountAsync(item => item.OrderId == orderId));
    }

    [Fact]
    public async Task DeliveryCorrectionReconcilesConsumedExpectedAndActuallyDeliveredDirectStock()
    {
        var expectedItemId = await AddDeliveryCorrectionDirectTrackingAsync(fixture.A.ProductId, 10);
        var actualItemId = await AddDeliveryCorrectionDirectTrackingAsync(fixture.A.SpareProductId, 10);
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 2, []);
        await DeliverOrderLineThroughKitchenAsync(orderId, lineId);

        var key = Guid.NewGuid();
        using var response = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            lineId,
            key,
            DeliveryCorrectionRequest(
                key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var correctionId = json.RootElement.GetProperty("correctionId").GetGuid();
        Assert.Equal(2, json.RootElement.GetProperty("inventoryMovementIds").GetArrayLength());

        await using var scope = fixture.CreateScope(fixture.A);
        var expectedBalance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == expectedItemId);
        var actualBalance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == actualItemId);
        Assert.Equal(10, expectedBalance.OnHandBaseQuantity);
        Assert.Equal(0, expectedBalance.ReservedBaseQuantity);
        Assert.Equal(8, actualBalance.OnHandBaseQuantity);
        Assert.Equal(0, actualBalance.ReservedBaseQuantity);
        var movements = await scope.Db.InventoryMovements
            .Where(item => item.OrderDeliveryCorrectionId == correctionId)
            .ToArrayAsync();
        Assert.Equal(2, movements.Length);
        Assert.Contains(movements, item =>
            item.CorrectionMovementPurpose == CorrectionMovementPurpose.ReverseExpectedConsumption
            && item.MovementType == InventoryMovementType.CountCorrection
            && item.Direction == InventoryDirection.Inbound
            && item.ReasonCode == "COUNT_CORRECTION");
        Assert.Contains(movements, item =>
            item.CorrectionMovementPurpose == CorrectionMovementPurpose.RecordActuallyDeliveredProduct
            && item.MovementType == InventoryMovementType.SaleConsumption
            && item.Direction == InventoryDirection.Outbound
            && item.ReasonCode == "SALE_CONSUMPTION");
    }

    [Fact]
    public async Task DeliveryCorrectionUsesCurrentRecipeForActuallyDeliveredProduct()
    {
        var expectedItemId = await AddDeliveryCorrectionDirectTrackingAsync(fixture.A.ProductId, 20);
        var (recipeItemId, _, secondRecipeItemId) = await AddRecipeTrackingAsync();
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 2, []);
        await DeliverOrderLineThroughKitchenAsync(orderId, lineId);

        var key = Guid.NewGuid();
        using var response = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            lineId,
            key,
            DeliveryCorrectionRequest(
                key, _baseProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var correctionId = json.RootElement.GetProperty("correctionId").GetGuid();
        Assert.Equal(3, json.RootElement.GetProperty("inventoryMovementIds").GetArrayLength());

        await using var scope = fixture.CreateScope(fixture.A);
        Assert.Equal(20, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.InventoryItemId == expectedItemId)).OnHandBaseQuantity);
        Assert.Equal(60, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.InventoryItemId == recipeItemId)).OnHandBaseQuantity);
        Assert.Equal(44, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.InventoryItemId == secondRecipeItemId)).OnHandBaseQuantity);
        Assert.Equal(2, await scope.Db.InventoryMovements.CountAsync(item =>
            item.OrderDeliveryCorrectionId == correctionId
            && item.CorrectionMovementPurpose == CorrectionMovementPurpose.RecordActuallyDeliveredProduct));
    }

    [Fact]
    public async Task DeliveryCorrectionWithInsufficientPhysicalStockRollsBackAtomically()
    {
        var expectedItemId = await AddDeliveryCorrectionDirectTrackingAsync(fixture.A.ProductId, 10);
        var actualItemId = await AddDeliveryCorrectionDirectTrackingAsync(fixture.A.SpareProductId, 1);
        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 2, []);
        await DeliverOrderLineThroughKitchenAsync(orderId, lineId);
        Guid[] correctionIdsBefore;
        await using (var before = fixture.CreateScope(fixture.A))
        {
            correctionIdsBefore = await before.Db.OrderDeliveryCorrections
                .Select(item => item.OrderDeliveryCorrectionId)
                .ToArrayAsync();
        }

        var key = Guid.NewGuid();
        using var response = await CorrectDeliveryAsync(
            fixture.A,
            orderId,
            lineId,
            key,
            DeliveryCorrectionRequest(
                key, fixture.A.SpareProductId, null, fixture.A.ProductId, fixture.A.VariantId, [], null, null));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        Assert.False(await scope.Db.OrderDeliveryCorrections.AnyAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId && item.IdempotencyKey == key));
        Assert.Equal(correctionIdsBefore.OrderBy(id => id),
            await scope.Db.OrderDeliveryCorrections.Select(item => item.OrderDeliveryCorrectionId)
                .OrderBy(id => id).ToArrayAsync());
        Assert.Equal(1, await scope.Db.OrderLines.CountAsync(item => item.OrderId == orderId));
        Assert.Equal(OrderStatus.Fulfilled,
            (await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId)).Status);
        Assert.Equal(8, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.InventoryItemId == expectedItemId)).OnHandBaseQuantity);
        Assert.Equal(1, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.InventoryItemId == actualItemId)).OnHandBaseQuantity);
        Assert.Equal(0, await scope.Db.InventoryMovements.CountAsync(item =>
            item.OrderDeliveryCorrectionId.HasValue
            && !correctionIdsBefore.Contains(item.OrderDeliveryCorrectionId.Value)));
    }

    [Fact]
    public async Task SubmissionCreatesAndReplaysRoundsAndOnlyQueuesOpenLines()
    {
        var stationId = await AddDefaultKitchenStationAsync();
        var (orderId, firstLineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 2, [fixture.A.OptionId]);
        var firstKey = Guid.NewGuid();
        var first = await SubmitAsync(fixture.A, orderId, firstKey);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstJson = await JsonDocument.ParseAsync(await first.Content.ReadAsStreamAsync());
        var firstRoundId = firstJson.RootElement.GetProperty("kitchenRoundId").GetGuid();
        Assert.Equal(1, firstJson.RootElement.GetProperty("roundNumber").GetInt32());
        Assert.Equal(stationId, Assert.Single(firstJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenStationId").GetGuid());
        Assert.Equal(firstLineId, Assert.Single(firstJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("lines").EnumerateArray().Single().GetProperty("orderLineId").GetGuid());

        var replay = await SubmitAsync(fixture.A, orderId, firstKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using (var replayJson = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync()))
            Assert.Equal(firstRoundId, replayJson.RootElement.GetProperty("kitchenRoundId").GetGuid());

        var secondLineId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var now = DateTime.UtcNow;
            scope.Db.OrderLines.Add(new OrderLine
            {
                OrderLineId = secondLineId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                OrderId = orderId,
                ProductId = fixture.A.ProductId,
                ProductVariantId = fixture.A.VariantId,
                ProductNameSnapshot = "Soup",
                VariantNameSnapshot = "Large",
                Quantity = 1,
                UnitAmount = 12000.50m,
                LineTotalAmount = 12000.50m,
                Status = OrderLineStatus.Open,
                CreatedAtUtc = now
            });
            scope.Db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
            {
                OrderLineStatusHistoryId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                OrderId = orderId,
                OrderLineId = secondLineId,
                FromStatus = null,
                ToStatus = OrderLineStatus.Open,
                ChangedByUserId = fixture.Administrator.Id,
                ChangedAtUtc = now
            });
            await scope.Db.SaveChangesAsync();
        }

        var reusedKey = await SubmitAsync(fixture.A, orderId, firstKey);
        Assert.Equal(HttpStatusCode.Conflict, reusedKey.StatusCode);
        var secondKey = Guid.NewGuid();
        var second = await SubmitAsync(fixture.A, orderId, secondKey);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var secondJson = await JsonDocument.ParseAsync(await second.Content.ReadAsStreamAsync());
        Assert.Equal(2, secondJson.RootElement.GetProperty("roundNumber").GetInt32());
        Assert.Equal(secondLineId, Assert.Single(secondJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("lines").EnumerateArray().Single().GetProperty("orderLineId").GetGuid());

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
            Assert.Equal(OrderStatus.Submitted, order.Status);
            Assert.Equal(2, await scope.Db.KitchenRounds.CountAsync(round => round.OrderId == orderId));
            Assert.All(await scope.Db.OrderLines.Where(line => line.OrderId == orderId).ToArrayAsync(),
                line => Assert.Equal(OrderLineStatus.Queued, line.Status));
            Assert.Equal(1, await scope.Db.OrderStatusHistory.CountAsync(history =>
                history.OrderId == orderId && history.ToStatus == OrderStatus.Submitted));
            Assert.True(await scope.Db.KitchenRounds.AnyAsync(round =>
                round.KitchenRoundId == firstRoundId
                && round.SentByUserId == fixture.Administrator.Id));
        }
    }

    [Fact]
    public async Task SubmissionPrefersProductThenCategoryRoutesAndGroupsTicketsByStation()
    {
        var defaultStationId = await AddDefaultKitchenStationAsync();
        var productStationId = await AddSubmissionStationAsync("Product route");
        var categoryStationId = await AddSubmissionStationAsync("Category route");
        var categoryRouteId = Guid.NewGuid();
        var productRouteId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.KitchenRoutes.AddRange(
                new KitchenRoute
                {
                    KitchenRouteId = categoryRouteId,
                    OrganizationId = fixture.A.OrganizationId,
                    RestaurantId = fixture.A.RestaurantId,
                    BranchId = fixture.A.BranchId,
                    KitchenStationId = categoryStationId,
                    CategoryId = fixture.A.CategoryId,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    CreatedByUserId = fixture.Administrator.Id,
                    UpdatedByUserId = fixture.Administrator.Id
                },
                new KitchenRoute
                {
                    KitchenRouteId = productRouteId,
                    OrganizationId = fixture.A.OrganizationId,
                    RestaurantId = fixture.A.RestaurantId,
                    BranchId = fixture.A.BranchId,
                    KitchenStationId = productStationId,
                    ProductId = fixture.A.ProductId,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    CreatedByUserId = fixture.Administrator.Id,
                    UpdatedByUserId = fixture.Administrator.Id
                });
            await scope.Db.SaveChangesAsync();
        }

        var createKey = Guid.NewGuid();
        _idempotencyKeys.Add(createKey);
        using var created = await _client.PostAsJsonAsync(Orders(fixture.A), new
        {
            channel = "Counter",
            customerId = (Guid?)null,
            note = (string?)null,
            idempotencyKey = createKey,
            lines = new[]
            {
                new
                {
                    productId = fixture.A.ProductId,
                    productVariantId = (Guid?)fixture.A.VariantId,
                    quantity = 1,
                    note = (string?)null,
                    modifierOptionIds = new[] { fixture.A.OptionId }
                },
                new
                {
                    productId = _baseProductId,
                    productVariantId = (Guid?)null,
                    quantity = 1,
                    note = (string?)null,
                    modifierOptionIds = Array.Empty<Guid>()
                },
                new
                {
                    productId = fixture.A.ProductId,
                    productVariantId = (Guid?)fixture.A.VariantId,
                    quantity = 2,
                    note = (string?)null,
                    modifierOptionIds = new[] { fixture.A.OptionId }
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var order = createdJson.RootElement;
        var orderId = order.GetProperty("orderId").GetGuid();
        var productLineIds = order.GetProperty("lines").EnumerateArray()
            .Where(line => line.GetProperty("productId").GetGuid() == fixture.A.ProductId)
            .Select(line => line.GetProperty("orderLineId").GetGuid()).OrderBy(id => id).ToArray();
        var categoryLineId = order.GetProperty("lines").EnumerateArray()
            .Single(line => line.GetProperty("productId").GetGuid() == _baseProductId)
            .GetProperty("orderLineId").GetGuid();

        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var tickets = submittedJson.RootElement.GetProperty("tickets").EnumerateArray().ToArray();
        Assert.Equal(2, tickets.Length);
        var productTicket = Assert.Single(tickets, ticket =>
            ticket.GetProperty("kitchenStationId").GetGuid() == productStationId);
        Assert.Equal(productLineIds, productTicket.GetProperty("lines").EnumerateArray()
            .Select(line => line.GetProperty("orderLineId").GetGuid()).OrderBy(id => id).ToArray());
        var categoryTicket = Assert.Single(tickets, ticket =>
            ticket.GetProperty("kitchenStationId").GetGuid() == categoryStationId);
        Assert.Equal(categoryLineId,
            categoryTicket.GetProperty("lines")[0].GetProperty("orderLineId").GetGuid());

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.KitchenRoutes.RemoveRange(scope.Db.KitchenRoutes.Where(route =>
                route.KitchenRouteId == categoryRouteId || route.KitchenRouteId == productRouteId));
            await scope.Db.SaveChangesAsync();
        }
        var (fallbackOrderId, _) = await CreateOrderAsync(_baseProductId, null, 1, []);
        using var fallback = await SubmitAsync(fixture.A, fallbackOrderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
        using var fallbackJson = await JsonDocument.ParseAsync(await fallback.Content.ReadAsStreamAsync());
        Assert.Equal(defaultStationId, Assert.Single(fallbackJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenStationId").GetGuid());
    }

    [Fact]
    public async Task OrderDetailReturnsTheUniqueKitchenTicketForEachSubmittedLine()
    {
        await AddDefaultKitchenStationAsync();
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var submissionJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submissionJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();

        using var detail = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailJson = await JsonDocument.ParseAsync(await detail.Content.ReadAsStreamAsync());
        var line = Assert.Single(detailJson.RootElement.GetProperty("lines").EnumerateArray());
        Assert.Equal(lineId, line.GetProperty("orderLineId").GetGuid());
        Assert.Equal(ticketId, line.GetProperty("kitchenTicketId").GetGuid());
    }

    [Fact]
    public async Task LineCancellationRequiresPermissionAndRejectsInvalidOrUnknownReasons()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        var url = CancelLineUrl(fixture.A, orderId, lineId);

        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "orders.cancel_unserved_lines",
            () => _client.PostAsJsonAsync(url, new { reasonCode = "CUSTOMER_REQUEST" })));
        using (var foreignTenant = await _client.PostAsJsonAsync(
            CancelLineUrl(fixture.B, orderId, lineId),
            new { reasonCode = "CUSTOMER_REQUEST" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, foreignTenant.StatusCode);
        }
        using (var foreignRestaurant = await _client.PostAsync(
            $"/api/organizations/{fixture.A.OrganizationId}/restaurants/{Guid.NewGuid()}"
                + $"/branches/{fixture.A.BranchId}/orders/{orderId}/lines/{lineId}/cancel",
            new StringContent("""{"reasonCode":"CUSTOMER_REQUEST"}""",
                System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.NotFound, foreignRestaurant.StatusCode);
        using (var foreignBranch = await _client.PostAsync(
            $"/api/organizations/{fixture.A.OrganizationId}/restaurants/{fixture.A.RestaurantId}"
                + $"/branches/{Guid.NewGuid()}/orders/{orderId}/lines/{lineId}/cancel",
            new StringContent("""{"reasonCode":"CUSTOMER_REQUEST"}""",
                System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.NotFound, foreignBranch.StatusCode);

        using (var invalidCode = await _client.PostAsJsonAsync(url, new { reasonCode = "unknown" }))
            Assert.Equal(HttpStatusCode.BadRequest, invalidCode.StatusCode);
        using (var missingCode = await _client.PostAsJsonAsync(url, new { reasonText = "Falta la categoría." }))
            Assert.Equal(HttpStatusCode.BadRequest, missingCode.StatusCode);
        using (var emptyOther = await _client.PostAsJsonAsync(url, new
        {
            reasonCode = "OTHER",
            reasonText = "  "
        }))
            Assert.Equal(HttpStatusCode.BadRequest, emptyOther.StatusCode);
        using (var tooLong = await _client.PostAsJsonAsync(url, new
        {
            reasonCode = "CUSTOMER_REQUEST",
            reasonText = new string('x', 501)
        }))
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        using (var unknownField = await _client.PostAsync(url, new StringContent(
            """{"reasonCode":"CUSTOMER_REQUEST","unexpected":true}""",
            System.Text.Encoding.UTF8,
            "application/json")))
            Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderLineStatus.Open,
            (await verify.Db.OrderLines.SingleAsync(line => line.OrderLineId == lineId)).Status);
        Assert.Equal(1, await verify.Db.OrderLineStatusHistory.CountAsync(history =>
            history.OrderId == orderId && history.OrderLineId == lineId));
        Assert.False(await verify.Db.OrganizationAuditEvents.AnyAsync(audit =>
            audit.OrganizationId == fixture.A.OrganizationId && audit.SubjectId == lineId));

        using var validCancellation = await CancelLineAsync(
            fixture.A, orderId, lineId, "OTHER", "  Error de ingreso revisado  ");
        Assert.Equal(HttpStatusCode.OK, validCancellation.StatusCode);
        using var validJson = await JsonDocument.ParseAsync(await validCancellation.Content.ReadAsStreamAsync());
        Assert.False(validJson.RootElement.TryGetProperty("customerId", out _));
        Assert.Equal("Cancelled", validJson.RootElement.GetProperty("orderStatus").GetString());
        await using var cancelled = fixture.CreateScope(fixture.A);
        var cancellationHistory = await cancelled.Db.OrderLineStatusHistory.SingleAsync(history =>
            history.OrderId == orderId && history.OrderLineId == lineId
            && history.ToStatus == OrderLineStatus.Cancelled);
        Assert.Equal(OrderLineStatus.Open, cancellationHistory.FromStatus);
        Assert.Equal("OTHER", cancellationHistory.ReasonCode);
        Assert.Equal("Error de ingreso revisado", cancellationHistory.ReasonText);
        Assert.False(await cancelled.Db.OrderLineInventoryReservations.AnyAsync(item =>
            item.OrderId == orderId));
    }

    [Fact]
    public async Task CancellingQueuedLineReleasesReservationsAndCancelsTheOrder()
    {
        await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(20m);
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var response = await CancelLineAsync(
            fixture.A, orderId, lineId, "ITEM_UNAVAILABLE", "  Ingrediente no disponible  ");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Cancelled", json.RootElement.GetProperty("lineStatus").GetString());
        Assert.Equal("Cancelled", json.RootElement.GetProperty("orderStatus").GetString());
        Assert.Empty(json.RootElement.GetProperty("movementIds").EnumerateArray());

        await using var scope = fixture.CreateScope(fixture.A);
        var reservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(OrderLineInventoryReservationStatus.Released, reservation.Status);
        Assert.NotNull(reservation.ResolvedAtUtc);
        var history = await scope.Db.OrderLineInventoryReservationHistory.SingleAsync(item =>
            item.OrderLineInventoryReservationId == reservation.OrderLineInventoryReservationId
            && item.ToStatus == OrderLineInventoryReservationStatus.Released);
        Assert.Equal(OrderLineInventoryReservationStatus.Reserved, history.FromStatus);
        Assert.Equal("ITEM_UNAVAILABLE", history.ReasonCode);
        Assert.Equal("Ingrediente no disponible", history.ReasonText);
        Assert.Equal(fixture.Administrator.Id, history.ChangedByUserId);
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(20m, balance.OnHandBaseQuantity);
        Assert.Equal(0m, balance.ReservedBaseQuantity);
        var lineHistory = await scope.Db.OrderLineStatusHistory.SingleAsync(item =>
            item.OrderId == orderId && item.OrderLineId == lineId
                && item.ToStatus == OrderLineStatus.Cancelled);
        Assert.Equal(OrderLineStatus.Queued, lineHistory.FromStatus);
        Assert.Equal("ITEM_UNAVAILABLE", lineHistory.ReasonCode);
        Assert.Equal("Ingrediente no disponible", lineHistory.ReasonText);
        Assert.Equal(1, await scope.Db.OrderStatusHistory.CountAsync(item =>
            item.OrderId == orderId && item.ToStatus == OrderStatus.Cancelled
            && item.ReasonCode == "ITEM_UNAVAILABLE"));
        Assert.True(await scope.Db.OrganizationAuditEvents.AnyAsync(audit =>
            audit.OrganizationId == fixture.A.OrganizationId
            && audit.SubjectId == lineId && audit.ActionCode == "orders.line.cancelled"));
    }

    [Theory]
    [InlineData(OrderLineStatus.Preparing)]
    [InlineData(OrderLineStatus.Ready)]
    public async Task CancellingPreparedRecipeLineSpoilsEveryReservedIngredient(OrderLineStatus status)
    {
        await AddDefaultKitchenStationAsync();
        var (firstItemId, recipeId, secondItemId) = await AddRecipeTrackingAsync();
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        if (status == OrderLineStatus.Ready)
        {
            Assert.Equal(HttpStatusCode.OK,
                (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        }

        using var cancellation = await CancelLineAsync(fixture.A, orderId, lineId, "SAFETY_OR_FRAUD", null);
        Assert.Equal(HttpStatusCode.OK, cancellation.StatusCode);
        using var json = await JsonDocument.ParseAsync(await cancellation.Content.ReadAsStreamAsync());
        var movementIds = json.RootElement.GetProperty("movementIds").EnumerateArray()
            .Select(item => item.GetGuid()).ToArray();
        Assert.Equal(2, movementIds.Length);

        await using var scope = fixture.CreateScope(fixture.A);
        var reservations = await scope.Db.OrderLineInventoryReservations
            .Where(item => item.OrderId == orderId && item.OrderLineId == lineId)
            .ToArrayAsync();
        Assert.Equal(2, reservations.Length);
        Assert.All(reservations, reservation =>
        {
            Assert.Equal(OrderLineInventoryReservationStatus.Consumed, reservation.Status);
            Assert.Equal(recipeId, reservation.InventoryRecipeId);
            Assert.Equal(1, reservation.RecipeVersionNumber);
        });
        var reservationIds = reservations.Select(item => item.OrderLineInventoryReservationId).ToArray();
        var movements = await scope.Db.InventoryMovements
            .Where(item => movementIds.Contains(item.InventoryMovementId))
            .ToArrayAsync();
        Assert.Equal(2, movements.Length);
        Assert.All(movements, movement =>
        {
            Assert.Equal(InventoryMovementType.WasteSpoilage, movement.MovementType);
            Assert.Equal(InventoryDirection.Outbound, movement.Direction);
            Assert.Equal("WASTE_SPOILAGE", movement.ReasonCode);
            Assert.Equal("Cancelación de línea por motivo SAFETY_OR_FRAUD.", movement.ReasonText);
            Assert.Equal(movement.EnteredQuantity, movement.BaseQuantity);
            Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000030002"), movement.EnteredUnitOfMeasureId);
            Assert.Equal(fixture.Administrator.Id, movement.ActorUserId);
        });
        Assert.Equal(reservationIds.OrderBy(id => id), movements.Select(item => item.IdempotencyKey).OrderBy(id => id));
        Assert.Equal(60m, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == firstItemId)).OnHandBaseQuantity);
        Assert.Equal(44m, (await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == secondItemId)).OnHandBaseQuantity);
        Assert.All(await scope.Db.InventoryBalances
            .Where(item => item.BranchId == fixture.A.BranchId
                && (item.InventoryItemId == firstItemId || item.InventoryItemId == secondItemId))
            .ToArrayAsync(), balance => Assert.Equal(0m, balance.ReservedBaseQuantity));
        Assert.Equal(2, await scope.Db.OrderLineInventoryReservationHistory.CountAsync(history =>
            reservationIds.Contains(history.OrderLineInventoryReservationId)
            && history.FromStatus == OrderLineInventoryReservationStatus.Reserved
            && history.ToStatus == OrderLineInventoryReservationStatus.Consumed
            && history.ReasonCode == "SAFETY_OR_FRAUD"));
        Assert.Equal(OrderStatus.Cancelled,
            (await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId)).Status);
    }

    [Fact]
    public async Task CancellingOneOfSeveralLinesKeepsSubmittedThenCancelsWhenAllAreUnserved()
    {
        await AddDefaultKitchenStationAsync();
        var (orderId, submittedLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        var openLineId = await AddOpenLineAsync(
            orderId, fixture.A.ProductId, fixture.A.VariantId, 1);

        using (var cancelSubmitted = await CancelLineAsync(
            fixture.A, orderId, submittedLineId, "CUSTOMER_REQUEST", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelSubmitted.StatusCode);
            using var json = await JsonDocument.ParseAsync(await cancelSubmitted.Content.ReadAsStreamAsync());
            Assert.Equal("Submitted", json.RootElement.GetProperty("orderStatus").GetString());
        }
        await using (var scope = fixture.CreateScope(fixture.A))
            Assert.Equal(OrderStatus.Submitted,
                (await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId)).Status);

        using (var cancelOpen = await CancelLineAsync(fixture.A, orderId, openLineId, "DUPLICATE_ORDER", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelOpen.StatusCode);
            using var json = await JsonDocument.ParseAsync(await cancelOpen.Content.ReadAsStreamAsync());
            Assert.Equal("Cancelled", json.RootElement.GetProperty("orderStatus").GetString());
        }
        using var kds = await TicketsAsync(fixture.A);
        using var kdsJson = await JsonDocument.ParseAsync(await kds.Content.ReadAsStreamAsync());
        Assert.Empty(kdsJson.RootElement.GetProperty("stations").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict,
            (await TransitionAsync(fixture.A, orderId, ticketId, submittedLineId, "start")).StatusCode);
    }

    [Fact]
    public async Task CancellingLastUnservedLineAfterDeliveryFulfillsSubmittedOrder()
    {
        await AddDefaultKitchenStationAsync();
        var (orderId, deliveredLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        var cancelledLineId = await AddOpenLineAsync(
            orderId, fixture.A.ProductId, fixture.A.VariantId, 1);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, deliveredLineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, deliveredLineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, deliveredLineId, "deliver")).StatusCode);

        using var cancellation = await CancelLineAsync(
            fixture.A, orderId, cancelledLineId, "ITEM_UNAVAILABLE", null);
        Assert.Equal(HttpStatusCode.OK, cancellation.StatusCode);
        using var json = await JsonDocument.ParseAsync(await cancellation.Content.ReadAsStreamAsync());
        Assert.Equal("Fulfilled", json.RootElement.GetProperty("orderStatus").GetString());
        await using var scope = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderStatus.Fulfilled,
            (await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId)).Status);
        Assert.Equal(1, await scope.Db.OrderStatusHistory.CountAsync(history =>
            history.OrderId == orderId && history.FromStatus == OrderStatus.Submitted
            && history.ToStatus == OrderStatus.Fulfilled));
        Assert.Equal(1, await scope.Db.OrganizationAuditEvents.CountAsync(audit =>
            audit.OrganizationId == fixture.A.OrganizationId
            && audit.SubjectId == orderId && audit.ActionCode == "orders.fulfilled"));
    }

    [Theory]
    [InlineData("Card")]
    [InlineData("BankTransfer")]
    public async Task CancellationRequiresCorrectionPermissionForNonCashLinePayments(string method)
    {
        var (paidOrderId, paidLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        var unpaidLineId = await AddOpenLineAsync(
            paidOrderId, fixture.A.ProductId, fixture.A.VariantId, 1);
        using (var payment = await _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{paidOrderId}/payments",
            new
            {
                method,
                amount = 1m,
                externalReference = (string?)null,
                idempotencyKey = Guid.NewGuid(),
                allocations = new[] { new { orderId = paidOrderId, orderLineId = paidLineId, amount = 1m } }
            }))
        {
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
        }
        using (var unpaid = await CancelLineAsync(
            fixture.A, paidOrderId, unpaidLineId, "ITEM_UNAVAILABLE", null))
        {
            Assert.Equal(HttpStatusCode.OK, unpaid.StatusCode);
        }
        using (var paid = await CancelLineAsync(fixture.A, paidOrderId, paidLineId, "PAYMENT_ISSUE", null))
            Assert.Equal(HttpStatusCode.Forbidden, paid.StatusCode);
        await SetPermissionAsync("orders.correct_paid_non_cash", granted: true);
        try
        {
            using var corrected = await CancelLineAsync(
                fixture.A, paidOrderId, paidLineId, "PAYMENT_ISSUE", null);
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("orders.correct_paid_non_cash", granted: false);
        }

        var (fullyPaidOrderId, fullyPaidLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await SetOrderStateAsync(fullyPaidOrderId, OrderStatus.Open, OrderPaymentStatus.Paid);
        using (var fullyPaid = await CancelLineAsync(
            fixture.A, fullyPaidOrderId, fullyPaidLineId, "PAYMENT_ISSUE", null))
            Assert.Equal(HttpStatusCode.OK, fullyPaid.StatusCode);

        var (deliveredOrderId, deliveredLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await SetOrderAndLineStateAsync(
            deliveredOrderId, deliveredLineId, OrderStatus.Submitted, OrderPaymentStatus.Unpaid,
            OrderLineStatus.Delivered);
        using (var delivered = await CancelLineAsync(
            fixture.A, deliveredOrderId, deliveredLineId, "CUSTOMER_REQUEST", null))
            Assert.Equal(HttpStatusCode.Conflict, delivered.StatusCode);

        var (cancelledLineOrderId, cancelledLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await SetOrderAndLineStateAsync(
            cancelledLineOrderId, cancelledLineId, OrderStatus.Open, OrderPaymentStatus.Unpaid,
            OrderLineStatus.Cancelled);
        using (var cancelledLine = await CancelLineAsync(
            fixture.A, cancelledLineOrderId, cancelledLineId, "CUSTOMER_REQUEST", null))
            Assert.Equal(HttpStatusCode.Conflict, cancelledLine.StatusCode);

        var (fulfilledOrderId, fulfilledLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await SetOrderAndLineStateAsync(
            fulfilledOrderId, fulfilledLineId, OrderStatus.Fulfilled, OrderPaymentStatus.Unpaid,
            OrderLineStatus.Ready);
        using (var fulfilled = await CancelLineAsync(
            fixture.A, fulfilledOrderId, fulfilledLineId, "CUSTOMER_REQUEST", null))
            Assert.Equal(HttpStatusCode.Conflict, fulfilled.StatusCode);

        var (cancelledOrderId, openLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await SetOrderStateAsync(cancelledOrderId, OrderStatus.Cancelled, OrderPaymentStatus.Unpaid);
        using (var cancelledOrder = await CancelLineAsync(
            fixture.A, cancelledOrderId, openLineId, "CUSTOMER_REQUEST", null))
            Assert.Equal(HttpStatusCode.Conflict, cancelledOrder.StatusCode);
    }

    [Fact]
    public async Task CancellationRequiresAnActiveBranchAndRestaurant()
    {
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);

        await SetScopeStatusesAsync(branch: BranchStatus.Inactive);
        try
        {
            using var inactiveBranch = await CancelLineAsync(
                fixture.A, orderId, lineId, "CUSTOMER_REQUEST", null);
            Assert.Equal(HttpStatusCode.Conflict, inactiveBranch.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(branch: _previousBranchStatus);
        }

        await SetScopeStatusesAsync(restaurant: RestaurantStatus.Inactive);
        try
        {
            using var inactiveRestaurant = await CancelLineAsync(
                fixture.A, orderId, lineId, "CUSTOMER_REQUEST", null);
            Assert.Equal(HttpStatusCode.Conflict, inactiveRestaurant.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(restaurant: _previousRestaurantStatus);
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderLineStatus.Open,
            (await verify.Db.OrderLines.SingleAsync(item => item.OrderLineId == lineId)).Status);
        Assert.False(await verify.Db.OrganizationAuditEvents.AnyAsync(audit =>
            audit.OrganizationId == fixture.A.OrganizationId && audit.SubjectId == lineId));
    }

    [Fact]
    public async Task CancellationWithInconsistentLaterBalanceRollsBackAllInventoryAndHistoryChanges()
    {
        await AddDefaultKitchenStationAsync();
        var (firstItemId, _, secondItemId) = await AddRecipeTrackingAsync();
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        await using (var setup = fixture.CreateScope(fixture.A))
        {
            var balance = await setup.Db.InventoryBalances.SingleAsync(item =>
                item.BranchId == fixture.A.BranchId && item.InventoryItemId == secondItemId);
            balance.ReservedBaseQuantity = 0m;
            await setup.Db.SaveChangesAsync();
        }

        using var cancellation = await CancelLineAsync(fixture.A, orderId, lineId, "ITEM_UNAVAILABLE", null);
        Assert.Equal(HttpStatusCode.Conflict, cancellation.StatusCode);
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderLineStatus.Ready,
            (await verify.Db.OrderLines.SingleAsync(item => item.OrderLineId == lineId)).Status);
        Assert.All(await verify.Db.OrderLineInventoryReservations
            .Where(item => item.OrderId == orderId)
            .ToArrayAsync(), reservation => Assert.Equal(
                OrderLineInventoryReservationStatus.Reserved, reservation.Status));
        Assert.Equal(100m, (await verify.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == firstItemId)).OnHandBaseQuantity);
        Assert.Equal(40m, (await verify.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == firstItemId)).ReservedBaseQuantity);
        Assert.Equal(0m, (await verify.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == secondItemId)).ReservedBaseQuantity);
        Assert.False(await verify.Db.InventoryMovements.AnyAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.MovementType == InventoryMovementType.WasteSpoilage
            && item.IdempotencyKey != Guid.Empty));
        Assert.False(await verify.Db.OrderLineStatusHistory.AnyAsync(history =>
            history.OrderId == orderId && history.OrderLineId == lineId
            && history.ToStatus == OrderLineStatus.Cancelled));
        Assert.False(await verify.Db.OrderLineInventoryReservationHistory.AnyAsync(history =>
            verify.Db.OrderLineInventoryReservations.Any(reservation =>
                reservation.OrderId == orderId
                && reservation.OrderLineInventoryReservationId == history.OrderLineInventoryReservationId)
            && (history.ToStatus == OrderLineInventoryReservationStatus.Consumed
                || history.ToStatus == OrderLineInventoryReservationStatus.Released)));
    }

    [Fact]
    public async Task ConcurrentCancellationCreatesAtMostOneWasteMovement()
    {
        await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(20m);
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);

        var responses = await Task.WhenAll(
            CancelLineAsync(fixture.A, orderId, lineId, "OPERATIONAL_ISSUE", null),
            CancelLineAsync(fixture.A, orderId, lineId, "OPERATIONAL_ISSUE", null));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        using var retry = await CancelLineAsync(
            fixture.A, orderId, lineId, "OPERATIONAL_ISSUE", null);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        await using var scope = fixture.CreateScope(fixture.A);
        var reservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.OrderLineId == lineId);
        Assert.Equal(OrderLineInventoryReservationStatus.Consumed, reservation.Status);
        Assert.Equal(1, await scope.Db.InventoryMovements.CountAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.IdempotencyKey == reservation.OrderLineInventoryReservationId
            && item.MovementType == InventoryMovementType.WasteSpoilage));
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(18m, balance.OnHandBaseQuantity);
        Assert.Equal(0m, balance.ReservedBaseQuantity);
        Assert.Equal(OrderLineStatus.Cancelled,
            (await scope.Db.OrderLines.SingleAsync(item => item.OrderLineId == lineId)).Status);
    }

    [Fact]
    public async Task SubmissionReservesDirectStockWithoutReducingOnHand()
    {
        var stationId = await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(20m);
        var (orderId, _) = await CreateOrderAsync(_baseProductId, null, 2, []);
        var response = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        var reservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(2m, reservation.BaseQuantity);
        Assert.Equal(OrderLineInventoryReservationStatus.Reserved, reservation.Status);
        Assert.Null(reservation.InventoryRecipeId);
        var history = await scope.Db.OrderLineInventoryReservationHistory.SingleAsync(item =>
            item.OrderLineInventoryReservationId == reservation.OrderLineInventoryReservationId);
        Assert.Null(history.FromStatus);
        Assert.Equal(OrderLineInventoryReservationStatus.Reserved, history.ToStatus);
        Assert.Equal(fixture.Administrator.Id, history.ChangedByUserId);
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(20m, balance.OnHandBaseQuantity);
        Assert.Equal(2m, balance.ReservedBaseQuantity);
        Assert.Contains(stationId, _submissionStationIds);
    }

    [Fact]
    public async Task SubmissionConvertsRecipeQuantitiesToBaseUnits()
    {
        await AddDefaultKitchenStationAsync();
        var (inventoryItemId, recipeId, secondInventoryItemId) = await AddRecipeTrackingAsync();
        var (orderId, _) = await CreateOrderAsync(_baseProductId, null, 2, []);
        var response = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        var reservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(40m, reservation.BaseQuantity);
        Assert.Equal(recipeId, reservation.InventoryRecipeId);
        Assert.Equal(1, reservation.RecipeVersionNumber);
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(100m, balance.OnHandBaseQuantity);
        Assert.Equal(40m, balance.ReservedBaseQuantity);
        var secondReservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.InventoryItemId == secondInventoryItemId);
        Assert.Equal(6m, secondReservation.BaseQuantity);
    }

    [Fact]
    public async Task KitchenLinesAdvanceIndependentlyAndFulfillOnlyAfterTheLastDelivery()
    {
        await AddDefaultKitchenStationAsync();
        var (orderId, firstLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        var secondLineId = await AddOpenLineAsync(
            orderId, fixture.A.ProductId, fixture.A.VariantId, 1);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();

        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, firstLineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await TransitionAsync(fixture.A, orderId, ticketId, firstLineId, "deliver")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, firstLineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, firstLineId, "deliver")).StatusCode);

        using (var kdsResponse = await TicketsAsync(fixture.A))
        {
            Assert.Equal(HttpStatusCode.OK, kdsResponse.StatusCode);
            using var kds = await JsonDocument.ParseAsync(await kdsResponse.Content.ReadAsStreamAsync());
            Assert.False(kds.RootElement.TryGetProperty("customerId", out _));
            var station = Assert.Single(kds.RootElement.GetProperty("stations").EnumerateArray());
            var partialTicket = Assert.Single(station.GetProperty("tickets").EnumerateArray());
            Assert.Equal("PartiallyDelivered", partialTicket.GetProperty("status").GetString());
            Assert.Equal(secondLineId, Assert.Single(partialTicket.GetProperty("lines").EnumerateArray())
                .GetProperty("orderLineId").GetGuid());
        }

        await using (var scope = fixture.CreateScope(fixture.A))
            Assert.Equal(OrderStatus.Submitted,
                (await scope.Db.Orders.SingleAsync(order => order.OrderId == orderId)).Status);

        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, secondLineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, secondLineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, secondLineId, "deliver")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await TransitionAsync(fixture.A, orderId, ticketId, secondLineId, "deliver")).StatusCode);

        using (var kdsResponse = await TicketsAsync(fixture.A))
        {
            using var kds = await JsonDocument.ParseAsync(await kdsResponse.Content.ReadAsStreamAsync());
            Assert.Empty(kds.RootElement.GetProperty("stations").EnumerateArray());
        }
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderStatus.Fulfilled,
            (await verify.Db.Orders.SingleAsync(order => order.OrderId == orderId)).Status);
        Assert.Equal(1, await verify.Db.OrderStatusHistory.CountAsync(history =>
            history.OrderId == orderId && history.ToStatus == OrderStatus.Fulfilled));
        Assert.Equal(6, await verify.Db.OrderLineStatusHistory.CountAsync(history =>
            history.OrderId == orderId
            && (history.ToStatus == OrderLineStatus.Preparing
                || history.ToStatus == OrderLineStatus.Ready
                || history.ToStatus == OrderLineStatus.Delivered)));
        Assert.False(await verify.Db.OrderLineInventoryReservations.AnyAsync(reservation =>
            reservation.OrderId == orderId));
    }

    [Fact]
    public async Task KitchenActionsRequireTheirOwnPermissions()
    {
        await AddDefaultKitchenStationAsync();
        var (orderId, lineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();

        using (var foreignTenantResponse = await TicketsAsync(fixture.B))
            Assert.Equal(HttpStatusCode.Forbidden, foreignTenantResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "kitchen.tickets.read", () => TicketsAsync(fixture.A)));
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "kitchen.start", () => TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")));
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "kitchen.mark_ready", () => TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")));
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "kitchen.mark_delivered", () => TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver")));
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver")).StatusCode);

        await SetScopeStatusesAsync(branch: BranchStatus.Inactive);
        try
        {
            using var inactiveBranchResponse = await TicketsAsync(fixture.A);
            Assert.Equal(HttpStatusCode.Conflict, inactiveBranchResponse.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(branch: _previousBranchStatus);
        }

        await SetScopeStatusesAsync(restaurant: RestaurantStatus.Inactive);
        try
        {
            using var inactiveRestaurantResponse = await TicketsAsync(fixture.A);
            Assert.Equal(HttpStatusCode.Conflict, inactiveRestaurantResponse.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(restaurant: RestaurantStatus.Active);
        }
    }

    [Fact]
    public async Task DeliveringTrackedLinesConsumesEachReservationExactlyOnce()
    {
        await AddDefaultKitchenStationAsync();
        var (firstItemId, recipeId, secondItemId) = await AddRecipeTrackingAsync();
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        var deliveryAttempts = await Task.WhenAll(
            TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver"),
            TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver"));
        try
        {
            Assert.Single(deliveryAttempts, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(deliveryAttempts, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in deliveryAttempts)
                response.Dispose();
        }

        await using var scope = fixture.CreateScope(fixture.A);
        var reservations = await scope.Db.OrderLineInventoryReservations
            .Where(reservation => reservation.OrderId == orderId)
            .OrderBy(reservation => reservation.InventoryItemId)
            .ToArrayAsync();
        var reservationIds = reservations
            .Select(reservation => reservation.OrderLineInventoryReservationId)
            .ToArray();
        Assert.Equal(2, reservations.Length);
        Assert.All(reservations, reservation =>
        {
            Assert.Equal(OrderLineInventoryReservationStatus.Consumed, reservation.Status);
            Assert.NotNull(reservation.ResolvedAtUtc);
            Assert.Equal(recipeId, reservation.InventoryRecipeId);
            Assert.Equal(1, reservation.RecipeVersionNumber);
        });
        var movements = await scope.Db.InventoryMovements
            .Where(movement => movement.OrganizationId == fixture.A.OrganizationId
                && reservationIds.Contains(movement.IdempotencyKey))
            .ToArrayAsync();
        Assert.Equal(2, movements.Length);
        Assert.All(movements, movement =>
        {
            Assert.Equal(InventoryMovementType.SaleConsumption, movement.MovementType);
            Assert.Equal(InventoryDirection.Outbound, movement.Direction);
            Assert.Equal("SALE_CONSUMPTION", movement.ReasonCode);
            Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000030002"), movement.EnteredUnitOfMeasureId);
            Assert.Equal(movement.EnteredQuantity, movement.BaseQuantity);
            Assert.Equal(fixture.Administrator.Id, movement.ActorUserId);
        });
        Assert.Equal(60m, (await scope.Db.InventoryBalances.SingleAsync(balance =>
            balance.BranchId == fixture.A.BranchId && balance.InventoryItemId == firstItemId)).OnHandBaseQuantity);
        Assert.Equal(44m, (await scope.Db.InventoryBalances.SingleAsync(balance =>
            balance.BranchId == fixture.A.BranchId && balance.InventoryItemId == secondItemId)).OnHandBaseQuantity);
        Assert.All(await scope.Db.InventoryBalances
            .Where(balance => balance.BranchId == fixture.A.BranchId
                && (balance.InventoryItemId == firstItemId || balance.InventoryItemId == secondItemId))
            .ToArrayAsync(), balance => Assert.Equal(0m, balance.ReservedBaseQuantity));
        Assert.Equal(OrderStatus.Fulfilled,
            (await scope.Db.Orders.SingleAsync(order => order.OrderId == orderId)).Status);
        Assert.All(await scope.Db.OrderLineInventoryReservationHistory
            .Where(history => reservationIds.Contains(history.OrderLineInventoryReservationId))
            .Where(history => history.ToStatus == OrderLineInventoryReservationStatus.Consumed)
            .ToArrayAsync(), history => Assert.Equal(OrderLineInventoryReservationStatus.Consumed, history.ToStatus));
    }

    [Fact]
    public async Task DeliveringDirectStockConsumesItsReservationAndNotTrackedLinesHaveNoReservation()
    {
        await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(20m);
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver")).StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        var reservation = await scope.Db.OrderLineInventoryReservations.SingleAsync(item =>
            item.OrderId == orderId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(OrderLineInventoryReservationStatus.Consumed, reservation.Status);
        Assert.Equal(2m, reservation.BaseQuantity);
        var movement = await scope.Db.InventoryMovements.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.IdempotencyKey == reservation.OrderLineInventoryReservationId);
        Assert.Equal(InventoryMovementType.SaleConsumption, movement.MovementType);
        Assert.Equal(InventoryDirection.Outbound, movement.Direction);
        Assert.Equal("SALE_CONSUMPTION", movement.ReasonCode);
        Assert.Equal(2m, movement.EnteredQuantity);
        Assert.Equal(2m, movement.BaseQuantity);
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(18m, balance.OnHandBaseQuantity);
        Assert.Equal(0m, balance.ReservedBaseQuantity);

        var (untrackedOrderId, untrackedLineId) = await CreateOrderAsync(
            fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        using var untrackedSubmission = await SubmitAsync(fixture.A, untrackedOrderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, untrackedSubmission.StatusCode);
        using var untrackedJson = await JsonDocument.ParseAsync(await untrackedSubmission.Content.ReadAsStreamAsync());
        var untrackedTicketId = Assert.Single(untrackedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, untrackedOrderId, untrackedTicketId, untrackedLineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, untrackedOrderId, untrackedTicketId, untrackedLineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, untrackedOrderId, untrackedTicketId, untrackedLineId, "deliver")).StatusCode);
        Assert.False(await scope.Db.OrderLineInventoryReservations.AnyAsync(item =>
            item.OrderId == untrackedOrderId));
    }

    [Fact]
    public async Task DeliveryStockConflictLeavesTheLineAndAllReservationsUnchanged()
    {
        await AddDefaultKitchenStationAsync();
        var (firstItemId, _, secondItemId) = await AddRecipeTrackingAsync();
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        using var submittedJson = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(submittedJson.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);

        await using (var setup = fixture.CreateScope(fixture.A))
        {
            var balance = await setup.Db.InventoryBalances.SingleAsync(item =>
                item.BranchId == fixture.A.BranchId && item.InventoryItemId == secondItemId);
            balance.ReservedBaseQuantity = 0m;
            await setup.Db.SaveChangesAsync();
        }

        using var delivery = await TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver");
        Assert.Equal(HttpStatusCode.Conflict, delivery.StatusCode);
        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderLineStatus.Ready,
            (await verify.Db.OrderLines.SingleAsync(item => item.OrderLineId == lineId)).Status);
        var reservationIds = await verify.Db.OrderLineInventoryReservations
            .Where(item => item.OrderId == orderId)
            .Select(item => item.OrderLineInventoryReservationId)
            .ToArrayAsync();
        Assert.Equal(2, reservationIds.Length);
        Assert.All(await verify.Db.OrderLineInventoryReservations
            .Where(item => reservationIds.Contains(item.OrderLineInventoryReservationId))
            .ToArrayAsync(), reservation => Assert.Equal(OrderLineInventoryReservationStatus.Reserved, reservation.Status));
        Assert.Equal(100m, (await verify.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == firstItemId)).OnHandBaseQuantity);
        Assert.Equal(0m, (await verify.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == secondItemId)).ReservedBaseQuantity);
        Assert.False(await verify.Db.InventoryMovements.AnyAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.MovementType == InventoryMovementType.SaleConsumption
            && reservationIds.Contains(item.IdempotencyKey)));
        Assert.Equal(2, await verify.Db.OrderLineInventoryReservationHistory.CountAsync(history =>
            reservationIds.Contains(history.OrderLineInventoryReservationId)
            && history.ToStatus == OrderLineInventoryReservationStatus.Reserved));
    }

    [Fact]
    public async Task SubmissionRejectsInsufficientStockWithoutPartialWrites()
    {
        await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(1m);
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        var response = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var scope = fixture.CreateScope(fixture.A);
        var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
        Assert.Equal(OrderStatus.Open, order.Status);
        Assert.Equal(OrderLineStatus.Open, (await scope.Db.OrderLines.SingleAsync(line =>
            line.OrderLineId == lineId)).Status);
        Assert.False(await scope.Db.KitchenRounds.AnyAsync(round => round.OrderId == orderId));
        Assert.False(await scope.Db.KitchenTickets.AnyAsync(ticket => ticket.OrderId == orderId));
        Assert.False(await scope.Db.OrderLineInventoryReservations.AnyAsync(reservation =>
            reservation.OrderId == orderId));
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(1m, balance.OnHandBaseQuantity);
        Assert.Equal(0m, balance.ReservedBaseQuantity);
    }

    [Fact]
    public async Task ConcurrentSubmissionsCannotReserveTheSameAvailableStockTwice()
    {
        await AddDefaultKitchenStationAsync();
        var inventoryItemId = await AddDirectTrackingAsync(1m);
        var (firstOrderId, _) = await CreateOrderAsync(_baseProductId, null, 1, []);
        var (secondOrderId, _) = await CreateOrderAsync(_baseProductId, null, 1, []);

        var responses = await Task.WhenAll(
            SubmitAsync(fixture.A, firstOrderId, Guid.NewGuid()),
            SubmitAsync(fixture.A, secondOrderId, Guid.NewGuid()));
        try
        {
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var scope = fixture.CreateScope(fixture.A);
        var balance = await scope.Db.InventoryBalances.SingleAsync(item =>
            item.BranchId == fixture.A.BranchId && item.InventoryItemId == inventoryItemId);
        Assert.Equal(1m, balance.OnHandBaseQuantity);
        Assert.Equal(1m, balance.ReservedBaseQuantity);
        Assert.Equal(1, await scope.Db.OrderLineInventoryReservations.CountAsync(reservation =>
            (reservation.OrderId == firstOrderId || reservation.OrderId == secondOrderId)
            && reservation.InventoryItemId == inventoryItemId));
    }

    [Fact]
    public async Task SubmissionRequiresTheBranchSubmitPermission()
    {
        var (orderId, _) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var permission = await scope.Db.OrganizationRolePermissions.SingleAsync(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "orders.submit");
            scope.Db.OrganizationRolePermissions.Remove(permission);
            await scope.Db.SaveChangesAsync();
        }

        HttpResponseMessage response;
        try
        {
            response = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        }
        finally
        {
            await using var scope = fixture.CreateScope(fixture.A);
            if (!await scope.Db.OrganizationRolePermissions.AnyAsync(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "orders.submit"))
            {
                scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
                {
                    RoleId = fixture.A.RoleId,
                    PermissionKey = "orders.submit"
                });
                await scope.Db.SaveChangesAsync();
            }
        }

        using (response)
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SubmissionRejectsMissingActiveRouteWithoutChangingOrder()
    {
        var inactiveStationId = Guid.NewGuid();
        _submissionStationIds.Add(inactiveStationId);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var now = DateTime.UtcNow;
            scope.Db.KitchenStations.Add(new KitchenStation
            {
                KitchenStationId = inactiveStationId,
                OrganizationId = fixture.A.OrganizationId,
                RestaurantId = fixture.A.RestaurantId,
                BranchId = fixture.A.BranchId,
                Code = $"INACTIVE-{inactiveStationId:N}"[..20].ToUpperInvariant(),
                Name = "Inactive station",
                IsActive = false,
                IsDefault = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                CreatedByUserId = fixture.Administrator.Id,
                UpdatedByUserId = fixture.Administrator.Id
            });
            await scope.Db.SaveChangesAsync();
        }

        var (orderId, lineId) = await CreateOrderAsync(fixture.A.ProductId, fixture.A.VariantId, 1, [fixture.A.OptionId]);
        var response = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var check = fixture.CreateScope(fixture.A);
        Assert.Equal(OrderStatus.Open, (await check.Db.Orders.SingleAsync(item => item.OrderId == orderId)).Status);
        Assert.Equal(OrderLineStatus.Open, (await check.Db.OrderLines.SingleAsync(line =>
            line.OrderLineId == lineId)).Status);
        Assert.False(await check.Db.KitchenRounds.AnyAsync(round => round.OrderId == orderId));
    }

    [Fact]
    public async Task OrdersAreCreatedPricedPaginatedAndIdempotentWithinTheirBranch()
    {
        var firstKey = Guid.NewGuid();
        _idempotencyKeys.Add(firstKey);
        var request = Request(firstKey, fixture.A.ProductId, fixture.A.VariantId, 2, [fixture.A.OptionId]);
        var created = await _client.PostAsJsonAsync(Orders(fixture.A), request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var order = createdJson.RootElement;
        var orderId = order.GetProperty("orderId").GetGuid();
        Assert.Equal("Counter", order.GetProperty("channel").GetString());
        Assert.Equal("Open", order.GetProperty("status").GetString());
        Assert.Equal("COP", order.GetProperty("currencyCode").GetString());
        Assert.False(order.GetProperty("hasCustomer").GetBoolean());
        Assert.False(order.TryGetProperty("customerId", out _));
        Assert.Equal(24251.50m, order.GetProperty("totalAmount").GetDecimal());
        var line = Assert.Single(order.GetProperty("lines").EnumerateArray());
        Assert.Equal("Soup", line.GetProperty("productName").GetString());
        Assert.Equal("Large", line.GetProperty("variantName").GetString());
        Assert.Equal(12000.50m, line.GetProperty("unitAmount").GetDecimal());
        Assert.Equal(24251.50m, line.GetProperty("lineTotalAmount").GetDecimal());
        var modifier = Assert.Single(line.GetProperty("modifiers").EnumerateArray());
        Assert.Equal("Sides", modifier.GetProperty("groupName").GetString());
        Assert.Equal(125.25m, modifier.GetProperty("unitAmount").GetDecimal());

        var replay = await _client.PostAsJsonAsync(Orders(fixture.A), request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayJson = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
        Assert.Equal(orderId, replayJson.RootElement.GetProperty("orderId").GetGuid());

        var reusedKey = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(firstKey, fixture.A.ProductId, fixture.A.VariantId, 2,
                [fixture.A.OptionId], note: "different payload"));
        Assert.Equal(HttpStatusCode.Conflict, reusedKey.StatusCode);

        var baseKey = Guid.NewGuid();
        _idempotencyKeys.Add(baseKey);
        var baseOrderResponse = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(baseKey, _baseProductId, null, 3, []));
        Assert.Equal(HttpStatusCode.Created, baseOrderResponse.StatusCode);
        using var baseOrder = await JsonDocument.ParseAsync(await baseOrderResponse.Content.ReadAsStreamAsync());
        var baseOrderId = baseOrder.RootElement.GetProperty("orderId").GetGuid();
        var baseLine = Assert.Single(baseOrder.RootElement.GetProperty("lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, baseLine.GetProperty("productVariantId").ValueKind);
        Assert.Equal(900.25m, baseLine.GetProperty("unitAmount").GetDecimal());
        Assert.Equal(2700.75m, baseLine.GetProperty("lineTotalAmount").GetDecimal());

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(1, await scope.Db.OrderStatusHistory.CountAsync(history => history.OrderId == orderId));
            Assert.Equal(1, await scope.Db.OrderLineStatusHistory.CountAsync(history => history.OrderId == orderId));
            Assert.Equal(1, await scope.Db.OrderLines.CountAsync(line => line.OrderId == orderId));
            Assert.Equal(1, await scope.Db.OrderLineModifiers.CountAsync(modifier => modifier.OrderId == orderId));
        }

        var detail = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var list = await _client.GetFromJsonAsync<JsonElement>($"{Orders(fixture.A)}?limit=1");
        Assert.True(list.GetProperty("nextCursor").ValueKind == JsonValueKind.String);
        var cursor = list.GetProperty("nextCursor").GetGuid();
        var secondPage = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}?cursor={cursor}&limit=1");
        Assert.Single(secondPage.GetProperty("items").EnumerateArray());

        var dineIn = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, [], channel: "DineIn"));
        Assert.Equal(HttpStatusCode.BadRequest, dineIn.StatusCode);
        var invalidQuantity = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1000, []));
        Assert.Equal(HttpStatusCode.BadRequest, invalidQuantity.StatusCode);
        var crossTenantProduct = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(Guid.NewGuid(), fixture.B.ProductId, fixture.B.VariantId, 1, []));
        Assert.Equal(HttpStatusCode.BadRequest, crossTenantProduct.StatusCode);

        await SetScopeStatusesAsync(branch: BranchStatus.Inactive);
        try
        {
            using var response = await _client.PostAsJsonAsync(
                Orders(fixture.A), Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(branch: _previousBranchStatus);
        }

        await SetScopeStatusesAsync(restaurant: RestaurantStatus.Inactive);
        try
        {
            using var response = await _client.GetAsync(Orders(fixture.A));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        finally
        {
            await SetScopeStatusesAsync(restaurant: _previousRestaurantStatus);
        }

        await SetPublicationAsync(isEnabled: false);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetPublicationAsync(isEnabled: true, availability: AvailabilityStatus.Available);
        }

        await SetPublicationAsync(isEnabled: true, availability: AvailabilityStatus.Unavailable);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetPublicationAsync(isEnabled: true, availability: AvailabilityStatus.Available);
        }

        await SetCatalogStatusesAsync(product: CatalogStatus.Inactive);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetCatalogStatusesAsync(product: _previousProductStatus);
        }

        await SetCatalogStatusesAsync(category: CatalogStatus.Inactive);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetCatalogStatusesAsync(category: _previousCategoryStatus);
        }

        await SetCatalogStatusesAsync(variant: CatalogStatus.Inactive);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetCatalogStatusesAsync(variant: _previousVariantStatus);
        }

        await SetVariantPriceValidityAsync(DateTime.UtcNow.AddMinutes(1), null);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetVariantPriceValidityAsync(_previousVariantPriceValidFrom, _previousVariantPriceValidTo);
        }

        await SetCatalogStatusesAsync(option: CatalogStatus.Inactive);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1,
                [fixture.A.OptionId]));
        }
        finally
        {
            await SetCatalogStatusesAsync(option: _previousOptionStatus);
        }

        await SetCatalogStatusesAsync(group: CatalogStatus.Inactive);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1,
                [fixture.A.OptionId]));
        }
        finally
        {
            await SetCatalogStatusesAsync(group: _previousGroupStatus);
        }

        await SetRuleMinimumAsync(1);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, []));
        }
        finally
        {
            await SetRuleMinimumAsync(_previousMinimumSelections);
        }

        _extraOptionId = Guid.NewGuid();
        await AddExtraOptionAsync(_extraOptionId);
        await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1,
            [fixture.A.OptionId, _extraOptionId]));
        await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1,
            [fixture.A.OptionId, fixture.A.OptionId]));

        await SetOptionPriceValidityAsync(DateTime.UtcNow.AddMinutes(1), null);
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1,
                [fixture.A.OptionId]));
        }
        finally
        {
            await SetOptionPriceValidityAsync(_previousOptionPriceValidFrom, _previousOptionPriceValidTo);
        }

        await SetBasePriceValidityAsync(_basePriceValidFrom, DateTime.UtcNow.AddSeconds(-1));
        try
        {
            await AssertRejectedAsync(Request(Guid.NewGuid(), _baseProductId, null, 1, []));
        }
        finally
        {
            await SetBasePriceValidityAsync(_basePriceValidFrom, _basePriceValidTo);
        }

        var failedKey = Guid.NewGuid();
        _idempotencyKeys.Add(failedKey);
        var invalidSecondLine = await _client.PostAsJsonAsync(Orders(fixture.A), new
        {
            channel = "Counter",
            customerId = (Guid?)null,
            note = (string?)null,
            idempotencyKey = failedKey,
            lines = new[]
            {
                new { productId = fixture.A.ProductId, productVariantId = (Guid?)fixture.A.VariantId,
                    quantity = 1, note = (string?)null, modifierOptionIds = Array.Empty<Guid>() },
                new { productId = Guid.NewGuid(), productVariantId = (Guid?)null,
                    quantity = 1, note = (string?)null, modifierOptionIds = Array.Empty<Guid>() }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidSecondLine.StatusCode);
        await using (var scope = fixture.CreateScope(fixture.A))
            Assert.False(await scope.Db.Orders.AnyAsync(order => order.IdempotencyKey == failedKey));

        var unknownProperty = await _client.PostAsJsonAsync(Orders(fixture.A), new
        {
            channel = "Counter",
            customerId = (Guid?)null,
            note = (string?)null,
            idempotencyKey = Guid.NewGuid(),
            lines = new[]
            {
                new { productId = fixture.A.ProductId, productVariantId = (Guid?)fixture.A.VariantId,
                    quantity = 1, note = (string?)null, modifierOptionIds = Array.Empty<Guid>() }
            },
            unexpected = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknownProperty.StatusCode);

        _customerId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var now = DateTime.UtcNow;
            scope.Db.Customers.Add(new Customer
            {
                CustomerId = _customerId,
                OrganizationId = fixture.A.OrganizationId,
                DisplayName = "Registered guest",
                Email = "private@example.test",
                Status = CustomerStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            scope.Db.CustomerConsents.Add(new CustomerConsent
            {
                CustomerConsentId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                CustomerId = _customerId,
                Purpose = CustomerConsentPurpose.Profile,
                PolicyVersion = "privacy-1",
                Action = CustomerConsentAction.Granted,
                Channel = CustomerConsentChannel.InPerson,
                RecordedAtUtc = now
            });
            await scope.Db.SaveChangesAsync();
        }

        var customerSearch = await _client.GetAsync($"{Orders(fixture.A)}/customers?q=Registered");
        Assert.Equal(HttpStatusCode.OK, customerSearch.StatusCode);
        using (var customerSearchJson = await JsonDocument.ParseAsync(
            await customerSearch.Content.ReadAsStreamAsync()))
        {
            var candidate = Assert.Single(customerSearchJson.RootElement.EnumerateArray());
            Assert.Equal(_customerId, candidate.GetProperty("customerId").GetGuid());
            Assert.Equal("Registered guest", candidate.GetProperty("displayName").GetString());
            Assert.Equal(new[] { "customerId", "displayName" },
                candidate.EnumerateObject().Select(property => property.Name)
                    .OrderBy(name => name).ToArray());
            Assert.DoesNotContain("private@example.test", customerSearchJson.RootElement.GetRawText());
        }
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"{Orders(fixture.A)}/customers?q=%20x%20")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"{Orders(fixture.A)}/customers?q=")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync(
                $"{Orders(fixture.A)}/customers?q={Uri.EscapeDataString(new string('a', 81))}")).StatusCode);

        _searchCustomerIds.AddRange(Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()));
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var now = DateTime.UtcNow;
            foreach (var (customerId, index) in _searchCustomerIds.Select((id, index) => (id, index)))
            {
                scope.Db.Customers.Add(new Customer
                {
                    CustomerId = customerId,
                    OrganizationId = fixture.A.OrganizationId,
                    DisplayName = $"Searchable {index:D2}",
                    Status = CustomerStatus.Active,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                scope.Db.CustomerConsents.Add(new CustomerConsent
                {
                    CustomerConsentId = Guid.NewGuid(),
                    OrganizationId = fixture.A.OrganizationId,
                    CustomerId = customerId,
                    Purpose = CustomerConsentPurpose.Profile,
                    PolicyVersion = "privacy-1",
                    Action = CustomerConsentAction.Granted,
                    Channel = CustomerConsentChannel.InPerson,
                    RecordedAtUtc = now
                });
            }
            await scope.Db.SaveChangesAsync();
        }
        var cappedSearch = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/customers?q=Searchable");
        var cappedCandidates = cappedSearch.EnumerateArray().ToArray();
        Assert.Equal(20, cappedCandidates.Length);
        Assert.Equal("Searchable 00", cappedCandidates[0].GetProperty("displayName").GetString());
        Assert.Equal("Searchable 19", cappedCandidates[^1].GetProperty("displayName").GetString());

        var customerKey = Guid.NewGuid();
        _idempotencyKeys.Add(customerKey);
        var customerOrder = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(customerKey, fixture.A.ProductId, fixture.A.VariantId, 1, [], _customerId));
        Assert.True(customerOrder.StatusCode == HttpStatusCode.Created,
            await customerOrder.Content.ReadAsStringAsync());
        using var customerOrderJson = await JsonDocument.ParseAsync(await customerOrder.Content.ReadAsStreamAsync());
        var customerOrderId = customerOrderJson.RootElement.GetProperty("orderId").GetGuid();
        Assert.Equal(_customerId, customerOrderJson.RootElement.GetProperty("customerId").GetGuid());
        Assert.DoesNotContain("private@example.test", customerOrderJson.RootElement.GetRawText());

        _inactiveCustomerId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var now = DateTime.UtcNow;
            scope.Db.Customers.Add(new Customer
            {
                CustomerId = _inactiveCustomerId,
                OrganizationId = fixture.A.OrganizationId,
                DisplayName = "Inactive customer",
                Status = CustomerStatus.Inactive,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            scope.Db.CustomerConsents.Add(new CustomerConsent
            {
                CustomerConsentId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                CustomerId = _inactiveCustomerId,
                Purpose = CustomerConsentPurpose.Profile,
                PolicyVersion = "privacy-1",
                Action = CustomerConsentAction.Granted,
                Channel = CustomerConsentChannel.InPerson,
                RecordedAtUtc = now
            });
            await scope.Db.SaveChangesAsync();
        }
        await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, [],
            _inactiveCustomerId));
        var inactiveSearch = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/customers?q=Inactive");
        Assert.Empty(inactiveSearch.EnumerateArray());

        _foreignCustomerId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.B))
        {
            var now = DateTime.UtcNow;
            scope.Db.Customers.Add(new Customer
            {
                CustomerId = _foreignCustomerId,
                OrganizationId = fixture.B.OrganizationId,
                DisplayName = "Foreign customer",
                Status = CustomerStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            scope.Db.CustomerConsents.Add(new CustomerConsent
            {
                CustomerConsentId = Guid.NewGuid(),
                OrganizationId = fixture.B.OrganizationId,
                CustomerId = _foreignCustomerId,
                Purpose = CustomerConsentPurpose.Profile,
                PolicyVersion = "privacy-1",
                Action = CustomerConsentAction.Granted,
                Channel = CustomerConsentChannel.InPerson,
                RecordedAtUtc = now
            });
            await scope.Db.SaveChangesAsync();
        }
        await AssertRejectedAsync(Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, [],
            _foreignCustomerId));
        var foreignSearch = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/customers?q=Foreign");
        Assert.Empty(foreignSearch.EnumerateArray());

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "customers.read"));
            await scope.Db.SaveChangesAsync();
        }

        var withoutCustomerRead = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/{customerOrderId}");
        Assert.True(withoutCustomerRead.GetProperty("hasCustomer").GetBoolean());
        Assert.False(withoutCustomerRead.TryGetProperty("customerId", out _));
        var cannotAttachCustomer = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, [], _customerId));
        Assert.Equal(HttpStatusCode.Forbidden, cannotAttachCustomer.StatusCode);

        var revokedAt = DateTime.UtcNow;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.CustomerConsents.Add(new CustomerConsent
            {
                CustomerConsentId = Guid.NewGuid(),
                OrganizationId = fixture.A.OrganizationId,
                CustomerId = _customerId,
                Purpose = CustomerConsentPurpose.Profile,
                PolicyVersion = "privacy-1",
                Action = CustomerConsentAction.Revoked,
                Channel = CustomerConsentChannel.InPerson,
                RecordedAtUtc = revokedAt
            });
            scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = fixture.A.RoleId,
                PermissionKey = "customers.read"
            });
            await scope.Db.SaveChangesAsync();
        }
        var revokedConsent = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(Guid.NewGuid(), fixture.A.ProductId, fixture.A.VariantId, 1, [], _customerId));
        Assert.Equal(HttpStatusCode.BadRequest, revokedConsent.StatusCode);
        var revokedSearch = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/customers?q=Registered");
        Assert.Empty(revokedSearch.EnumerateArray());

        var tiedTimestamp = revokedAt.AddMilliseconds(10);
        var grantTieId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var revokeTieId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.CustomerConsents.AddRange(
                new CustomerConsent
                {
                    CustomerConsentId = grantTieId,
                    OrganizationId = fixture.A.OrganizationId,
                    CustomerId = _customerId,
                    Purpose = CustomerConsentPurpose.Profile,
                    PolicyVersion = "privacy-1",
                    Action = CustomerConsentAction.Granted,
                    Channel = CustomerConsentChannel.InPerson,
                    RecordedAtUtc = tiedTimestamp
                },
                new CustomerConsent
                {
                    CustomerConsentId = revokeTieId,
                    OrganizationId = fixture.A.OrganizationId,
                    CustomerId = _customerId,
                    Purpose = CustomerConsentPurpose.Profile,
                    PolicyVersion = "privacy-1",
                    Action = CustomerConsentAction.Revoked,
                    Channel = CustomerConsentChannel.InPerson,
                    RecordedAtUtc = tiedTimestamp
                });
            await scope.Db.SaveChangesAsync();
        }

        var tieKey = Guid.NewGuid();
        _idempotencyKeys.Add(tieKey);
        int ordersBeforeTie;
        int orderHistoriesBeforeTie;
        int lineHistoriesBeforeTie;
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            ordersBeforeTie = await scope.Db.Orders.CountAsync(order =>
                order.OrganizationId == fixture.A.OrganizationId && order.BranchId == fixture.A.BranchId);
            orderHistoriesBeforeTie = await scope.Db.OrderStatusHistory.CountAsync(history =>
                history.OrganizationId == fixture.A.OrganizationId);
            lineHistoriesBeforeTie = await scope.Db.OrderLineStatusHistory.CountAsync(history =>
                history.OrganizationId == fixture.A.OrganizationId);
        }
        var tiedConsent = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(tieKey, fixture.A.ProductId, fixture.A.VariantId, 1, [], _customerId));
        Assert.Equal(HttpStatusCode.BadRequest, tiedConsent.StatusCode);
        var tiedSearch = await _client.GetFromJsonAsync<JsonElement>(
            $"{Orders(fixture.A)}/customers?q=Registered");
        Assert.Empty(tiedSearch.EnumerateArray());
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(ordersBeforeTie, await scope.Db.Orders.CountAsync(order =>
                order.OrganizationId == fixture.A.OrganizationId && order.BranchId == fixture.A.BranchId));
            Assert.Equal(orderHistoriesBeforeTie, await scope.Db.OrderStatusHistory.CountAsync(history =>
                history.OrganizationId == fixture.A.OrganizationId));
            Assert.Equal(lineHistoriesBeforeTie, await scope.Db.OrderLineStatusHistory.CountAsync(history =>
                history.OrganizationId == fixture.A.OrganizationId));
            Assert.False(await scope.Db.Orders.AnyAsync(order => order.IdempotencyKey == tieKey));
        }

        using var member = await _factory.LoginAsync(fixture.MemberOfB);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.GetAsync(Orders(fixture.B))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.GetAsync($"{Orders(fixture.B)}/customers?q=Registered")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync(Orders(fixture.B),
                Request(Guid.NewGuid(), fixture.B.ProductId, fixture.B.VariantId, 1, []))).StatusCode);

        var concurrentKeys = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        _idempotencyKeys.AddRange(concurrentKeys);
        var concurrentResponses = await Task.WhenAll(concurrentKeys.Select(key =>
            _client.PostAsJsonAsync(
                Orders(fixture.A), Request(key, fixture.A.ProductId, fixture.A.VariantId, 1, []))));
        Assert.All(concurrentResponses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var concurrentNumbers = new List<long>();
        foreach (var response in concurrentResponses)
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            concurrentNumbers.Add(json.RootElement.GetProperty("orderNumber").GetInt64());
        }
        Assert.Equal(concurrentNumbers.Count, concurrentNumbers.Distinct().Count());

        var sharedKey = Guid.NewGuid();
        _idempotencyKeys.Add(sharedKey);
        var sameKeyResponses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            _client.PostAsJsonAsync(
                Orders(fixture.A), Request(sharedKey, fixture.A.ProductId, fixture.A.VariantId, 1, []))));
        Assert.Single(sameKeyResponses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.All(sameKeyResponses, response =>
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.OK }));
        var sameKeyOrderIds = new List<Guid>();
        foreach (var response in sameKeyResponses)
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            sameKeyOrderIds.Add(json.RootElement.GetProperty("orderId").GetGuid());
        }
        Assert.Single(sameKeyOrderIds.Distinct());

        var locationMismatch = await _client.GetAsync(
            $"/api/organizations/{fixture.A.OrganizationId}/restaurants/{fixture.A.RestaurantId}/branches/{fixture.B.BranchId}/orders");
        Assert.Equal(HttpStatusCode.NotFound, locationMismatch.StatusCode);

        using var suspended = await _factory.LoginAsync(fixture.SuspendedInA);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await suspended.GetAsync(Orders(fixture.A))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await suspended.GetAsync($"{Orders(fixture.A)}/customers?q=Registered")).StatusCode);

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "orders.read"));
            await scope.Db.SaveChangesAsync();
        }
        var saleCatalog = await _client.GetAsync($"{Orders(fixture.A)}/sale-catalog");
        Assert.Equal(HttpStatusCode.OK, saleCatalog.StatusCode);
        Assert.Contains("Soup", await saleCatalog.Content.ReadAsStringAsync());

        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "customers.read"));
            await scope.Db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"{Orders(fixture.A)}/customers?q=Registered")).StatusCode);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = fixture.A.RoleId,
                PermissionKey = "customers.read"
            });
            scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && grant.PermissionKey == "orders.create"));
            await scope.Db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"{Orders(fixture.A)}/customers?q=Registered")).StatusCode);
    }

    private async Task AssertRejectedAsync(object request)
    {
        using var response = await _client.PostAsJsonAsync(Orders(fixture.A), request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task SetPublicationAsync(bool? isEnabled = null, AvailabilityStatus? availability = null)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var publication = await scope.Db.BranchProducts.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.BranchId == fixture.A.BranchId
            && item.ProductId == fixture.A.ProductId);
        if (isEnabled.HasValue) publication.IsEnabled = isEnabled.Value;
        if (availability.HasValue) publication.AvailabilityStatus = availability.Value;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetCatalogStatusesAsync(
        CatalogStatus? product = null,
        CatalogStatus? category = null,
        CatalogStatus? variant = null,
        CatalogStatus? option = null,
        CatalogStatus? group = null)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        if (product.HasValue)
        {
            var item = await scope.Db.Products.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.ProductId == fixture.A.ProductId);
            item.Status = product.Value;
        }
        if (category.HasValue)
        {
            var item = await scope.Db.Categories.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.CategoryId == fixture.A.CategoryId);
            item.Status = category.Value;
        }
        if (variant.HasValue)
        {
            var item = await scope.Db.ProductVariants.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.ProductVariantId == fixture.A.VariantId);
            item.Status = variant.Value;
        }
        if (option.HasValue)
        {
            var item = await scope.Db.ModifierOptions.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.ModifierOptionId == fixture.A.OptionId);
            item.Status = option.Value;
        }
        if (group.HasValue)
        {
            var item = await scope.Db.ModifierGroups.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.ModifierGroupId == fixture.A.GroupId);
            item.Status = group.Value;
        }
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetScopeStatusesAsync(
        BranchStatus? branch = null,
        RestaurantStatus? restaurant = null)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        if (branch.HasValue)
        {
            var item = await scope.Db.Branches.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.BranchId == fixture.A.BranchId);
            item.Status = branch.Value;
        }
        if (restaurant.HasValue)
        {
            var item = await scope.Db.Restaurants.SingleAsync(row =>
                row.OrganizationId == fixture.A.OrganizationId && row.RestaurantId == fixture.A.RestaurantId);
            item.Status = restaurant.Value;
        }
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetOrderStateAsync(
        Guid orderId,
        OrderStatus status,
        OrderPaymentStatus paymentStatus)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
        order.Status = status;
        order.PaymentStatus = paymentStatus;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetOrderAndLineStateAsync(
        Guid orderId,
        Guid lineId,
        OrderStatus orderStatus,
        OrderPaymentStatus paymentStatus,
        OrderLineStatus lineStatus)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var order = await scope.Db.Orders.SingleAsync(item => item.OrderId == orderId);
        var line = await scope.Db.OrderLines.SingleAsync(item => item.OrderLineId == lineId);
        order.Status = orderStatus;
        order.PaymentStatus = paymentStatus;
        line.Status = lineStatus;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetRuleMinimumAsync(short minimum)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var rule = await scope.Db.ProductModifierGroups.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId && item.ProductId == fixture.A.ProductId);
        rule.MinimumSelections = minimum;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetVariantPriceValidityAsync(DateTime validFrom, DateTime? validTo)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var price = await scope.Db.BranchPrices.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.BranchId == fixture.A.BranchId
            && item.ProductId == fixture.A.ProductId
            && item.ProductVariantId == fixture.A.VariantId);
        price.ValidFromUtc = validFrom;
        price.ValidToUtc = validTo;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetOptionPriceValidityAsync(DateTime validFrom, DateTime? validTo)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var price = await scope.Db.BranchModifierOptionPrices.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.BranchId == fixture.A.BranchId
            && item.ProductId == fixture.A.ProductId
            && item.ModifierOptionId == fixture.A.OptionId);
        price.ValidFromUtc = validFrom;
        price.ValidToUtc = validTo;
        await scope.Db.SaveChangesAsync();
    }

    private async Task SetBasePriceValidityAsync(DateTime validFrom, DateTime? validTo)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var price = await scope.Db.BranchPrices.SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.BranchId == fixture.A.BranchId
            && item.ProductId == _baseProductId
            && item.ProductVariantId == null);
        price.ValidFromUtc = validFrom;
        price.ValidToUtc = validTo;
        await scope.Db.SaveChangesAsync();
    }

    private async Task AddExtraOptionAsync(Guid optionId)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var now = DateTime.UtcNow;
        scope.Db.ModifierOptions.Add(new ModifierOption
        {
            ModifierOptionId = optionId,
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            ModifierGroupId = fixture.A.GroupId,
            Name = "Extra option",
            DisplayOrder = 2,
            Status = CatalogStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        scope.Db.BranchModifierOptionPrices.Add(new BranchModifierOptionPrice
        {
            BranchModifierOptionPriceId = Guid.NewGuid(),
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            BranchId = fixture.A.BranchId,
            ProductId = fixture.A.ProductId,
            ModifierGroupId = fixture.A.GroupId,
            ModifierOptionId = optionId,
            Amount = 0,
            ValidFromUtc = now.AddSeconds(-1),
            CreatedAtUtc = now
        });
        await scope.Db.SaveChangesAsync();
    }

    private async Task<Guid> AddDefaultKitchenStationAsync()
    {
        var stationId = Guid.NewGuid();
        _submissionStationIds.Add(stationId);
        await using var scope = fixture.CreateScope(fixture.A);
        var now = DateTime.UtcNow;
        scope.Db.KitchenStations.Add(new KitchenStation
        {
            KitchenStationId = stationId,
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            BranchId = fixture.A.BranchId,
            Code = $"TEST-{stationId:N}"[..20].ToUpperInvariant(),
            Name = "Submission test station",
            IsActive = true,
            IsDefault = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        await scope.Db.SaveChangesAsync();
        return stationId;
    }

    private async Task<Guid> AddSubmissionStationAsync(string name)
    {
        var stationId = Guid.NewGuid();
        _submissionStationIds.Add(stationId);
        await using var scope = fixture.CreateScope(fixture.A);
        var now = DateTime.UtcNow;
        scope.Db.KitchenStations.Add(new KitchenStation
        {
            KitchenStationId = stationId,
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            BranchId = fixture.A.BranchId,
            Code = $"TEST-{stationId:N}"[..20].ToUpperInvariant(),
            Name = name,
            IsActive = true,
            IsDefault = false,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        await scope.Db.SaveChangesAsync();
        return stationId;
    }

    private async Task<Guid> AddDirectTrackingAsync(decimal onHand)
    {
        var inventoryItemId = Guid.NewGuid();
        _submissionInventoryItemIds.Add(inventoryItemId);
        await using var scope = fixture.CreateScope(fixture.A);
        var unit = await scope.Db.UnitsOfMeasure.AsNoTracking()
            .Where(item => item.Dimension == UnitDimension.Count && item.Status == InventoryStatus.Active)
            .OrderBy(item => item.UnitOfMeasureId)
            .FirstAsync();
        var now = DateTime.UtcNow;
        scope.Db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = inventoryItemId,
            Name = "Submission test stock",
            ItemKind = InventoryItemKind.FinishedGood,
            BaseUnitOfMeasureId = unit.UnitOfMeasureId,
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.ProductInventoryTrackings.Add(new ProductInventoryTracking
        {
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            ProductId = _baseProductId,
            TrackingMode = InventoryTrackingMode.DirectStock,
            DirectInventoryItemId = inventoryItemId,
            UpdatedAtUtc = now,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryBalances.Add(new InventoryBalance
        {
            OrganizationId = fixture.A.OrganizationId,
            BranchId = fixture.A.BranchId,
            InventoryItemId = inventoryItemId,
            OnHandBaseQuantity = onHand,
            ReservedBaseQuantity = 0,
            UpdatedAtUtc = now
        });
        await scope.Db.SaveChangesAsync();
        return inventoryItemId;
    }

    private async Task<Guid> AddDeliveryCorrectionDirectTrackingAsync(Guid productId, decimal onHand)
    {
        var inventoryItemId = Guid.NewGuid();
        _submissionInventoryItemIds.Add(inventoryItemId);
        _deliveryCorrectionTrackingProductIds.Add(productId);
        await using var scope = fixture.CreateScope(fixture.A);
        var unit = await scope.Db.UnitsOfMeasure.AsNoTracking()
            .Where(item => item.Dimension == UnitDimension.Count && item.Status == InventoryStatus.Active)
            .OrderBy(item => item.UnitOfMeasureId)
            .FirstAsync();
        var now = DateTime.UtcNow;
        scope.Db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = inventoryItemId,
            Name = "Delivery correction test stock",
            ItemKind = InventoryItemKind.FinishedGood,
            BaseUnitOfMeasureId = unit.UnitOfMeasureId,
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.ProductInventoryTrackings.Add(new ProductInventoryTracking
        {
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            ProductId = productId,
            TrackingMode = InventoryTrackingMode.DirectStock,
            DirectInventoryItemId = inventoryItemId,
            UpdatedAtUtc = now,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryBalances.Add(new InventoryBalance
        {
            OrganizationId = fixture.A.OrganizationId,
            BranchId = fixture.A.BranchId,
            InventoryItemId = inventoryItemId,
            OnHandBaseQuantity = onHand,
            ReservedBaseQuantity = 0,
            UpdatedAtUtc = now
        });
        await scope.Db.SaveChangesAsync();
        return inventoryItemId;
    }

    private async Task<(Guid InventoryItemId, Guid RecipeId, Guid SecondInventoryItemId)> AddRecipeTrackingAsync()
    {
        var inventoryItemId = Guid.NewGuid();
        var secondInventoryItemId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        _submissionInventoryItemIds.AddRange([inventoryItemId, secondInventoryItemId]);
        _submissionRecipeIds.Add(recipeId);
        await using var scope = fixture.CreateScope(fixture.A);
        var now = DateTime.UtcNow;
        var gramId = Guid.Parse("00000000-0000-0000-0000-000000030002");
        var kilogramId = Guid.Parse("00000000-0000-0000-0000-000000030003");
        scope.Db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = inventoryItemId,
            Name = "Recipe submission ingredient",
            ItemKind = InventoryItemKind.Ingredient,
            BaseUnitOfMeasureId = gramId,
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryItems.Add(new InventoryItem
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = secondInventoryItemId,
            Name = "Second recipe submission ingredient",
            ItemKind = InventoryItemKind.Ingredient,
            BaseUnitOfMeasureId = gramId,
            Status = InventoryStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryItemUnits.Add(new InventoryItemUnit
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryItemId = inventoryItemId,
            UnitOfMeasureId = kilogramId,
            BaseQuantityPerUnit = 1000m,
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        scope.Db.InventoryBalances.Add(new InventoryBalance
        {
            OrganizationId = fixture.A.OrganizationId,
            BranchId = fixture.A.BranchId,
            InventoryItemId = inventoryItemId,
            OnHandBaseQuantity = 100m,
            ReservedBaseQuantity = 0,
            UpdatedAtUtc = now
        });
        scope.Db.InventoryBalances.Add(new InventoryBalance
        {
            OrganizationId = fixture.A.OrganizationId,
            BranchId = fixture.A.BranchId,
            InventoryItemId = secondInventoryItemId,
            OnHandBaseQuantity = 50m,
            ReservedBaseQuantity = 0,
            UpdatedAtUtc = now
        });
        scope.Db.ProductInventoryTrackings.Add(new ProductInventoryTracking
        {
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            ProductId = _baseProductId,
            TrackingMode = InventoryTrackingMode.RecipeTracked,
            UpdatedAtUtc = now,
            UpdatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryRecipes.Add(new InventoryRecipe
        {
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            InventoryRecipeId = recipeId,
            ProductId = _baseProductId,
            VersionNumber = 1,
            Status = InventoryRecipeStatus.Active,
            Name = "Submission test recipe",
            CreatedAtUtc = now,
            ActivatedAtUtc = now,
            CreatedByUserId = fixture.Administrator.Id,
            ActivatedByUserId = fixture.Administrator.Id
        });
        scope.Db.InventoryRecipeLines.Add(new InventoryRecipeLine
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryRecipeId = recipeId,
            InventoryRecipeLineId = Guid.NewGuid(),
            InventoryItemId = inventoryItemId,
            UnitOfMeasureId = kilogramId,
            Quantity = 0.02m,
            DisplayOrder = 0
        });
        scope.Db.InventoryRecipeLines.Add(new InventoryRecipeLine
        {
            OrganizationId = fixture.A.OrganizationId,
            InventoryRecipeId = recipeId,
            InventoryRecipeLineId = Guid.NewGuid(),
            InventoryItemId = secondInventoryItemId,
            UnitOfMeasureId = gramId,
            Quantity = 3m,
            DisplayOrder = 1
        });
        await scope.Db.SaveChangesAsync();
        return (inventoryItemId, recipeId, secondInventoryItemId);
    }

    [Fact]
    public async Task DiscountsApplyPerUnitRoundAwayFromZeroAndFreezeAfterPayment()
    {
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        var orderUrl = Orders(fixture.A);
        var orderVersion = await GetOrderVersionAsync(orderId);
        using var lineDiscount = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/lines/{lineId}/discount",
            new { percentage = 10m, expectedOrderVersion = orderVersion });
        Assert.Equal(HttpStatusCode.OK, lineDiscount.StatusCode);
        using var lineDiscountJson = await JsonDocument.ParseAsync(
            await lineDiscount.Content.ReadAsStreamAsync());
        var response = lineDiscountJson.RootElement;
        Assert.Equal(1800.50m, response.GetProperty("subtotalAmount").GetDecimal());
        Assert.Equal(180.06m, response.GetProperty("discountAmount").GetDecimal());
        Assert.Equal(1620.44m, response.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(10m, response.GetProperty("lines")[0].GetProperty("discountPercentage").GetDecimal());
        Assert.Equal(180.06m, response.GetProperty("lines")[0].GetProperty("discountAmount").GetDecimal());
        Assert.Equal(810.22m, response.GetProperty("lines")[0].GetProperty("netUnitAmount").GetDecimal());

        using var idempotentRetry = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/lines/{lineId}/discount",
            new { percentage = 10m, expectedOrderVersion = orderVersion });
        Assert.Equal(HttpStatusCode.OK, idempotentRetry.StatusCode);
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            Assert.Equal(1, await scope.Db.OrderDiscountHistory.CountAsync(history =>
                history.OrderId == orderId));
        }

        var currentVersion = response.GetProperty("version").GetString()!;
        using var orderDiscount = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/discount",
            new { percentage = 10m, expectedVersion = currentVersion });
        Assert.Equal(HttpStatusCode.OK, orderDiscount.StatusCode);
        using var orderDiscountJson = await JsonDocument.ParseAsync(
            await orderDiscount.Content.ReadAsStreamAsync());
        response = orderDiscountJson.RootElement;
        Assert.Equal(342.10m, response.GetProperty("discountAmount").GetDecimal());
        Assert.Equal(1458.40m, response.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(729.20m, response.GetProperty("lines")[0].GetProperty("netUnitAmount").GetDecimal());
        Assert.Equal(1458.40m, response.GetProperty("lines")[0].GetProperty("netTotalAmount").GetDecimal());

        using (var summary = await _client.GetAsync($"{orderUrl}/{orderId}/payment-summary"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var summaryJson = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            Assert.Equal(1458.40m, summaryJson.RootElement.GetProperty("amount").GetDecimal());
            Assert.Equal(729.20m, summaryJson.RootElement.GetProperty("lines")[0]
                .GetProperty("unitAmount").GetDecimal());
        }

        using var payment = await _client.PostAsJsonAsync(
            $"{orderUrl}/{orderId}/payments",
            new
            {
                method = "Card",
                amount = 1458.40m,
                externalReference = "discounted-order",
                idempotencyKey = Guid.NewGuid(),
                allocations = new[] { new { orderId, orderLineId = lineId, amount = 1458.40m } }
            });
        Assert.Equal(HttpStatusCode.OK, payment.StatusCode);

        using var blockedRemovalRequest = new HttpRequestMessage(
            HttpMethod.Delete, $"{orderUrl}/{orderId}/discount")
        {
            Content = JsonContent.Create(new
            {
                expectedVersion = response.GetProperty("version").GetString()
            })
        };
        using var blockedRemoval = await _client.SendAsync(blockedRemovalRequest);
        Assert.Equal(HttpStatusCode.Conflict, blockedRemoval.StatusCode);
        using var blockedChange = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/discount",
            new { percentage = 20m, expectedVersion = response.GetProperty("version").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, blockedChange.StatusCode);
    }

    [Fact]
    public async Task FullDiscountHasNoPayableBalanceAndCancellationRemovesLineDiscount()
    {
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 2, []);
        var orderUrl = Orders(fixture.A);
        var version = await GetOrderVersionAsync(orderId);
        using var lineDiscount = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/lines/{lineId}/discount",
            new { percentage = 10m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.OK, lineDiscount.StatusCode);
        using var lineDiscountJson = await JsonDocument.ParseAsync(
            await lineDiscount.Content.ReadAsStreamAsync());
        var nextVersion = lineDiscountJson.RootElement.GetProperty("version").GetString();
        using var fullDiscount = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/discount",
            new { percentage = 100m, expectedVersion = nextVersion });
        Assert.Equal(HttpStatusCode.OK, fullDiscount.StatusCode);
        using var fullDiscountJson = await JsonDocument.ParseAsync(
            await fullDiscount.Content.ReadAsStreamAsync());
        Assert.Equal(0m, fullDiscountJson.RootElement.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(1800.50m, fullDiscountJson.RootElement.GetProperty("discountAmount").GetDecimal());
        Assert.Equal("Paid", fullDiscountJson.RootElement.GetProperty("paymentStatus").GetString());
        using (var zeroPayment = await _client.PostAsJsonAsync(
            $"{orderUrl}/{orderId}/payments",
            new
            {
                method = "Card",
                amount = 0m,
                externalReference = (string?)null,
                idempotencyKey = Guid.NewGuid(),
                allocations = new[] { new { orderId, orderLineId = lineId, amount = 0m } }
            }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, zeroPayment.StatusCode);
        }

        using var cancelled = await _client.PostAsJsonAsync(
            CancelLineUrl(fixture.A, orderId, lineId),
            new { reasonCode = "CUSTOMER_REQUEST", reasonText = (string?)null });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        await using var scope = fixture.CreateScope(fixture.A);
        var order = await scope.Db.Orders.SingleAsync(row => row.OrderId == orderId);
        Assert.Equal(0m, order.SubtotalAmount);
        Assert.Equal(0m, order.DiscountAmount);
        Assert.Equal(0m, order.TotalAmount);
        Assert.Equal(OrderPaymentStatus.Paid, order.PaymentStatus);
        var lineDiscountRow = await scope.Db.OrderDiscounts.SingleAsync(discount =>
            discount.OrderId == orderId && discount.OrderLineId == lineId);
        Assert.False(lineDiscountRow.IsActive);
        var removed = await scope.Db.OrderDiscountHistory.SingleAsync(history =>
            history.OrderId == orderId
            && history.OrderLineId == lineId
            && history.EventType == OrderDiscountHistoryEventType.Removed);
        Assert.Equal(-1800.50m, removed.DiscountAmountDelta);
        Assert.Equal(900.25m, (await scope.Db.OrderLines.SingleAsync(line => line.OrderLineId == lineId)).UnitAmount);
    }

    [Fact]
    public async Task DiscountValidationChecksPermissionTargetAndOrderVersion()
    {
        var (orderId, lineId) = await CreateOrderAsync(_baseProductId, null, 1, []);
        var (otherOrderId, otherLineId) = await CreateOrderAsync(_baseProductId, null, 1, []);
        var orderUrl = Orders(fixture.A);
        var version = await GetOrderVersionAsync(orderId);
        var url = $"{orderUrl}/{orderId}/lines/{lineId}/discount";
        Assert.Equal(HttpStatusCode.Forbidden, await WithoutPermissionAsync(
            "discounts.apply",
            () => _client.PutAsJsonAsync(url, new { percentage = 5m, expectedOrderVersion = version })));

        using var zero = await _client.PutAsJsonAsync(
            url, new { percentage = 0m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        using var tooLarge = await _client.PutAsJsonAsync(
            url, new { percentage = 100.01m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.BadRequest, tooLarge.StatusCode);
        using var wrongOrderLine = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/lines/{otherLineId}/discount",
            new { percentage = 5m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.NotFound, wrongOrderLine.StatusCode);

        using var applied = await _client.PutAsJsonAsync(
            url, new { percentage = 25m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        using var stale = await _client.PutAsJsonAsync(
            url, new { percentage = 30m, expectedOrderVersion = version });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var appliedJson = await JsonDocument.ParseAsync(await applied.Content.ReadAsStreamAsync());
        using var removeLineRequest = new HttpRequestMessage(HttpMethod.Delete, url)
        {
            Content = JsonContent.Create(new
            {
                expectedOrderVersion = appliedJson.RootElement.GetProperty("version").GetString()
            })
        };
        using var removedLine = await _client.SendAsync(removeLineRequest);
        Assert.Equal(HttpStatusCode.OK, removedLine.StatusCode);
        Assert.NotEqual(orderId, otherOrderId);
    }

    [Fact]
    public async Task GeneralDiscountChangesAndRemovalsRecordSignedAuditDeltas()
    {
        var (orderId, _) = await CreateOrderAsync(_baseProductId, null, 1, []);
        var orderUrl = Orders(fixture.A);
        var version = await GetOrderVersionAsync(orderId);
        using var applied = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/discount",
            new { percentage = 10m, expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        using var appliedJson = await JsonDocument.ParseAsync(await applied.Content.ReadAsStreamAsync());
        Assert.Equal(90.03m, appliedJson.RootElement.GetProperty("discountAmount").GetDecimal());

        using var changed = await _client.PutAsJsonAsync(
            $"{orderUrl}/{orderId}/discount",
            new
            {
                percentage = 20m,
                expectedVersion = appliedJson.RootElement.GetProperty("version").GetString()
            });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var changedJson = await JsonDocument.ParseAsync(await changed.Content.ReadAsStreamAsync());
        Assert.Equal(180.05m, changedJson.RootElement.GetProperty("discountAmount").GetDecimal());

        using var removeRequest = new HttpRequestMessage(HttpMethod.Delete, $"{orderUrl}/{orderId}/discount")
        {
            Content = JsonContent.Create(new
            {
                expectedVersion = changedJson.RootElement.GetProperty("version").GetString()
            })
        };
        using var removed = await _client.SendAsync(removeRequest);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        using var removedJson = await JsonDocument.ParseAsync(await removed.Content.ReadAsStreamAsync());
        Assert.Equal(0m, removedJson.RootElement.GetProperty("discountAmount").GetDecimal());
        Assert.Equal(900.25m, removedJson.RootElement.GetProperty("totalAmount").GetDecimal());

        await using var scope = fixture.CreateScope(fixture.A);
        var history = await scope.Db.OrderDiscountHistory
            .Where(item => item.OrderId == orderId)
            .ToArrayAsync();
        Assert.Equal(3, history.Length);
        var appliedEvent = Assert.Single(history, item =>
            item.EventType == OrderDiscountHistoryEventType.Applied);
        Assert.Null(appliedEvent.PreviousPercentage);
        Assert.Equal(10m, appliedEvent.NewPercentage);
        Assert.Equal(90.03m, appliedEvent.DiscountAmountDelta);
        var changedEvent = Assert.Single(history, item =>
            item.EventType == OrderDiscountHistoryEventType.Changed);
        Assert.Equal(10m, changedEvent.PreviousPercentage);
        Assert.Equal(20m, changedEvent.NewPercentage);
        Assert.Equal(90.02m, changedEvent.DiscountAmountDelta);
        var removedEvent = Assert.Single(history, item =>
            item.EventType == OrderDiscountHistoryEventType.Removed);
        Assert.Equal(20m, removedEvent.PreviousPercentage);
        Assert.Null(removedEvent.NewPercentage);
        Assert.Equal(-180.05m, removedEvent.DiscountAmountDelta);
    }

    [Fact]
    public async Task ConcurrentDiscountUpdatesWithOneOrderVersionOnlyAllowOneMutation()
    {
        var (orderId, _) = await CreateOrderAsync(_baseProductId, null, 1, []);
        var url = $"{Orders(fixture.A)}/{orderId}/discount";
        var version = await GetOrderVersionAsync(orderId);
        using var firstRequest = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new { percentage = 15m, expectedVersion = version })
        };
        using var secondRequest = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new { percentage = 25m, expectedVersion = version })
        };
        var responses = await Task.WhenAll(
            _client.SendAsync(firstRequest),
            _client.SendAsync(secondRequest));
        try
        {
            Assert.Equal(
                [HttpStatusCode.OK, HttpStatusCode.Conflict],
                responses.Select(response => response.StatusCode).OrderBy(status => status).ToArray());
            await using var scope = fixture.CreateScope(fixture.A);
            Assert.Equal(1, await scope.Db.OrderDiscountHistory.CountAsync(item => item.OrderId == orderId));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    private async Task<string> GetOrderVersionAsync(Guid orderId)
    {
        using var response = await _client.GetAsync($"{Orders(fixture.A)}/{orderId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("version").GetString()!;
    }

    private async Task<(Guid OrderId, Guid LineId)> CreateOrderAsync(
        Guid productId,
        Guid? variantId,
        int quantity,
        Guid[] optionIds)
    {
        var key = Guid.NewGuid();
        _idempotencyKeys.Add(key);
        using var response = await _client.PostAsJsonAsync(
            Orders(fixture.A), Request(key, productId, variantId, quantity, optionIds));
        Assert.True(response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync());
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var order = json.RootElement;
        return (
            order.GetProperty("orderId").GetGuid(),
            order.GetProperty("lines").EnumerateArray().Single().GetProperty("orderLineId").GetGuid());
    }

    private async Task<Guid> OpenCashSessionForRefundAsync()
    {
        using var response = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 0m });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = json.RootElement;
        var registerId = root.GetProperty("cashRegisterId").GetGuid();
        var sessionId = root.GetProperty("cashSessionId").GetGuid();
        _cashRegisterIds.Add(registerId);
        _cashSessionIds.Add(sessionId);
        return sessionId;
    }

    private Task<HttpResponseMessage> RecordOrderPaymentAsync(
        Guid orderId,
        Guid lineId,
        string method,
        decimal amount,
        Guid idempotencyKey) =>
        _client.PostAsJsonAsync(
            $"{Orders(fixture.A)}/{orderId}/payments",
            new
            {
                method,
                amount,
                externalReference = (string?)null,
                idempotencyKey,
                allocations = new[] { new { orderId, orderLineId = lineId, amount } }
            });

    private static object RefundRequest(
        Guid orderId,
        Guid lineId,
        decimal amount,
        Guid idempotencyKey,
        string reasonCode,
        string? reasonText) =>
        new
        {
            reasonCode,
            reasonText,
            idempotencyKey,
            allocations = new[] { new { orderId, orderLineId = lineId, amount } }
        };

    private static string PaymentRefundContextUrl(SeededTenant tenant, Guid paymentId) =>
        $"{Branch(tenant)}/payments/{paymentId}/refund-context";

    private static string PaymentRefundUrl(SeededTenant tenant, Guid paymentId) =>
        $"{Branch(tenant)}/payments/{paymentId}/refunds";

    private Task<HttpResponseMessage> SubmitAsync(SeededTenant tenant, Guid orderId, Guid idempotencyKey) =>
        _client.PostAsJsonAsync(
            $"{Orders(tenant)}/{orderId}/submit",
            new { idempotencyKey });

    private Task<HttpResponseMessage> CancelLineAsync(
        SeededTenant tenant,
        Guid orderId,
        Guid lineId,
        string reasonCode,
        string? reasonText) =>
        _client.PostAsJsonAsync(
            CancelLineUrl(tenant, orderId, lineId),
            new { reasonCode, reasonText });

    private Task<HttpResponseMessage> CorrectDeliveryAsync(
        SeededTenant tenant,
        Guid orderId,
        Guid lineId,
        Guid idempotencyKey,
        object request)
    {
        _deliveryCorrectionKeys.Add(idempotencyKey);
        return _client.PostAsJsonAsync(DeliveryCorrectionUrl(tenant, orderId, lineId), request);
    }

    private static string CancelLineUrl(SeededTenant tenant, Guid orderId, Guid lineId) =>
        $"{Orders(tenant)}/{orderId}/lines/{lineId}/cancel";

    private static string DeliveryCorrectionUrl(SeededTenant tenant, Guid orderId, Guid lineId) =>
        $"{Orders(tenant)}/{orderId}/lines/{lineId}/delivery-corrections";

    private Task<HttpResponseMessage> TicketsAsync(SeededTenant tenant) =>
        _client.GetAsync($"{Kitchen(tenant)}/tickets");

    private Task<HttpResponseMessage> TransitionAsync(
        SeededTenant tenant,
        Guid orderId,
        Guid ticketId,
        Guid orderLineId,
        string transition) =>
        _client.PostAsync(
            $"{Kitchen(tenant)}/orders/{orderId}/tickets/{ticketId}/lines/{orderLineId}/{transition}",
            content: null);

    private async Task DeliverOrderLineThroughKitchenAsync(Guid orderId, Guid lineId)
    {
        await AddDefaultKitchenStationAsync();
        using var submitted = await SubmitAsync(fixture.A, orderId, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        using var json = await JsonDocument.ParseAsync(await submitted.Content.ReadAsStreamAsync());
        var ticketId = Assert.Single(json.RootElement.GetProperty("tickets").EnumerateArray())
            .GetProperty("kitchenTicketId").GetGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await TransitionAsync(fixture.A, orderId, ticketId, lineId, "deliver")).StatusCode);
    }

    private async Task<Guid> AddOpenLineAsync(
        Guid orderId,
        Guid productId,
        Guid? variantId,
        int quantity)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var product = await scope.Db.Products.AsNoTracking().SingleAsync(item =>
            item.OrganizationId == fixture.A.OrganizationId
            && item.RestaurantId == fixture.A.RestaurantId
            && item.ProductId == productId);
        var variantName = variantId.HasValue
            ? await scope.Db.ProductVariants.AsNoTracking()
                .Where(item => item.OrganizationId == fixture.A.OrganizationId
                    && item.RestaurantId == fixture.A.RestaurantId
                    && item.ProductId == productId
                    && item.ProductVariantId == variantId.Value)
                .Select(item => item.Name)
                .SingleAsync()
            : null;
        var lineId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        scope.Db.OrderLines.Add(new OrderLine
        {
            OrderLineId = lineId,
            OrganizationId = fixture.A.OrganizationId,
            RestaurantId = fixture.A.RestaurantId,
            BranchId = fixture.A.BranchId,
            OrderId = orderId,
            ProductId = productId,
            ProductVariantId = variantId,
            ProductNameSnapshot = product.Name,
            VariantNameSnapshot = variantName,
            Quantity = quantity,
            UnitAmount = 100m,
            LineTotalAmount = 100m * quantity,
            Status = OrderLineStatus.Open,
            CreatedAtUtc = now
        });
        scope.Db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
        {
            OrderLineStatusHistoryId = Guid.NewGuid(),
            OrganizationId = fixture.A.OrganizationId,
            OrderId = orderId,
            OrderLineId = lineId,
            FromStatus = null,
            ToStatus = OrderLineStatus.Open,
            ChangedByUserId = fixture.Administrator.Id,
            ChangedAtUtc = now
        });
        await scope.Db.SaveChangesAsync();
        return lineId;
    }

    private async Task<HttpStatusCode> WithoutPermissionAsync(
        string permissionKey,
        Func<Task<HttpResponseMessage>> request)
    {
        await SetPermissionAsync(permissionKey, granted: false);
        try
        {
            using var response = await request();
            return response.StatusCode;
        }
        finally
        {
            await SetPermissionAsync(permissionKey, granted: true);
        }
    }

    private async Task SetPermissionAsync(string permissionKey, bool granted)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var existing = await scope.Db.OrganizationRolePermissions.SingleOrDefaultAsync(grant =>
            grant.RoleId == fixture.A.RoleId && grant.PermissionKey == permissionKey);
        if (granted && existing is null)
        {
            scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = fixture.A.RoleId,
                PermissionKey = permissionKey
            });
        }
        else if (!granted && existing is not null)
        {
            scope.Db.OrganizationRolePermissions.Remove(existing);
        }
        await scope.Db.SaveChangesAsync();
    }

    private static string Kitchen(SeededTenant tenant) =>
        $"/api/organizations/{tenant.OrganizationId}/restaurants/{tenant.RestaurantId}/branches/{tenant.BranchId}/kitchen";

    private static object Request(
        Guid key,
        Guid productId,
        Guid? variantId,
        int quantity,
        Guid[] optionIds,
        Guid? customerId = null,
        string? note = null,
        string channel = "Counter") => new
    {
        channel,
        customerId,
        note,
        idempotencyKey = key,
        lines = new[]
        {
            new
            {
                productId,
                productVariantId = variantId,
                quantity,
                note = (string?)null,
                modifierOptionIds = optionIds
            }
        }
    };

    private static object DeliveryCorrectionRequest(
        Guid key,
        Guid actualProductId,
        Guid? actualVariantId,
        Guid replacementProductId,
        Guid? replacementVariantId,
        Guid[] modifierOptionIds,
        string? replacementNote,
        string? reasonText) => new
    {
        actualDeliveredProductId = actualProductId,
        actualDeliveredProductVariantId = actualVariantId,
        replacementProductId,
        replacementProductVariantId = replacementVariantId,
        replacementModifierOptionIds = modifierOptionIds,
        replacementNote,
        reasonText,
        idempotencyKey = key
    };

    private static string Branch(SeededTenant tenant) =>
        $"/api/organizations/{tenant.OrganizationId}/restaurants/{tenant.RestaurantId}/branches/{tenant.BranchId}";

    private static string Orders(SeededTenant tenant) => $"{Branch(tenant)}/orders";
}
