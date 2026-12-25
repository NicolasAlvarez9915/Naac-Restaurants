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
    private readonly List<string> _addedPermissions = [];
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
            foreach (var permission in new[] { "orders.read", "orders.create", "customers.read" })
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
            db.OrderLineModifiers.RemoveRange(db.OrderLineModifiers.Where(modifier =>
                modifier.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(modifier.OrderId)));
            db.OrderLineStatusHistory.RemoveRange(db.OrderLineStatusHistory.Where(history =>
                history.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(history.OrderId)));
            db.OrderStatusHistory.RemoveRange(db.OrderStatusHistory.Where(history =>
                history.OrganizationId == fixture.A.OrganizationId && orderIds.Contains(history.OrderId)));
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

            if (_baseProductId != Guid.Empty)
            {
                db.BranchPrices.RemoveRange(db.BranchPrices.Where(price =>
                    price.OrganizationId == fixture.A.OrganizationId && price.ProductId == _baseProductId));
                db.BranchProducts.RemoveRange(db.BranchProducts.Where(publication =>
                    publication.OrganizationId == fixture.A.OrganizationId && publication.ProductId == _baseProductId));
                db.Products.RemoveRange(db.Products.Where(product =>
                    product.OrganizationId == fixture.A.OrganizationId && product.ProductId == _baseProductId));
            }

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

    private static string Orders(SeededTenant tenant) =>
        $"/api/organizations/{tenant.OrganizationId}/restaurants/{tenant.RestaurantId}/branches/{tenant.BranchId}/orders";
}
