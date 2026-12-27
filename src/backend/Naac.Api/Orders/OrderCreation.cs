using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    private const decimal MaximumAmount = 99999999999999999.99m;

    internal async Task<IResult> CreateAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        CreateOrderRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.create", http);
        if (denial is not null) return denial;

        var normalized = Normalize(request);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });

        if (normalized.Channel == OrderChannel.DineIn
            && !await HasPermissionAsync(organizationId, branchId, "tables.read", Principal))
            return Results.Forbid();

        var canReadCustomers = await HasPermissionAsync(
            organizationId, branchId, "customers.read", Principal);
        if (normalized.CustomerId.HasValue && !canReadCustomers)
            return Results.Forbid();

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);

            var activeScope = await (
                from branch in db.Branches.AsNoTracking()
                join restaurant in db.Restaurants.AsNoTracking()
                    on new { branch.OrganizationId, branch.RestaurantId }
                    equals new { restaurant.OrganizationId, restaurant.RestaurantId }
                where branch.OrganizationId == organizationId
                    && branch.RestaurantId == restaurantId
                    && branch.BranchId == branchId
                    && branch.Status == BranchStatus.Active
                    && restaurant.Status == RestaurantStatus.Active
                select branch.BranchId).AnyAsync(Ct);
            if (!activeScope)
                return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });

            var existing = await FindIdempotentOrderAsync(
                organizationId, branchId, tenant.UserId!.Value, normalized.IdempotencyKey);
            if (existing is not null)
            {
                if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, normalized.RequestHash))
                    return IdempotencyConflict();

                return Results.Ok(await FullResponseAsync(existing, canReadCustomers));
            }

            TableSession? tableSession = null;
            TableBill? primaryBill = null;
            if (normalized.Channel == OrderChannel.DineIn)
            {
                tableSession = await LockTableSessionAsync(
                    organizationId, restaurantId, branchId, normalized.TableSessionId!.Value);
                if (tableSession is null) return Results.NotFound();
                if (tableSession.Status is not (TableSessionStatus.Active or TableSessionStatus.BillRequested))
                    return Results.Conflict(new { error = "La sesión de mesa no admite nuevos pedidos." });

                primaryBill = await db.TableBills.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.TableBill WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND RestaurantId = {restaurantId}
                            AND BranchId = {branchId}
                            AND TableSessionId = {tableSession.TableSessionId}
                            AND Number = 1
                        """)
                    .SingleOrDefaultAsync(Ct);
                if (primaryBill is null || primaryBill.Status != TableBillStatus.Open)
                    return Results.Conflict(new { error = "La cuenta principal de la sesión no está abierta." });
            }

            if (normalized.CustomerId.HasValue)
            {
                var customerError = await ValidateCustomerAsync(organizationId, normalized.CustomerId.Value);
                if (customerError is not null)
                    return Results.BadRequest(new { error = customerError });
            }

            var now = UtcNow();
            var preparedLines = new List<PreparedLine>(normalized.Lines.Count);
            decimal total = 0;
            foreach (var line in normalized.Lines)
            {
                var prepared = await PrepareLineAsync(
                    organizationId, restaurantId, branchId, line, now);
                if (prepared.Error is not null)
                    return Results.BadRequest(new { error = prepared.Error });

                try
                {
                    total = checked(total + prepared.Line!.LineTotalAmount);
                }
                catch (OverflowException)
                {
                    return Results.BadRequest(new { error = "El total excede el máximo permitido en COP." });
                }

                if (total > MaximumAmount)
                    return Results.BadRequest(new { error = "El total excede el máximo permitido en COP." });
                preparedLines.Add(prepared.Line);
            }

            var nextNumber = await ReserveOrderNumberAsync(organizationId, branchId);
            if (nextNumber is null)
                return Results.Conflict(new { error = "No se pudo asignar un número de pedido a la sucursal." });

            var order = new Order
            {
                OrderId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderNumber = nextNumber.Value,
                Channel = normalized.Channel,
                Status = OrderStatus.Open,
                PaymentStatus = OrderPaymentStatus.Unpaid,
                CustomerId = normalized.CustomerId,
                CurrencyCode = "COP",
                SubtotalAmount = total,
                DiscountAmount = 0m,
                TotalAmount = total,
                Note = normalized.Note,
                IdempotencyKey = normalized.IdempotencyKey,
                RequestHash = normalized.RequestHash,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                CreatedByUserId = tenant.UserId.Value
            };
            db.Orders.Add(order);
            if (tableSession is not null)
            {
                db.TableSessionOrders.Add(new TableSessionOrder
                {
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSession.TableSessionId,
                    OrderId = order.OrderId,
                    CreatedAtUtc = now,
                    CreatedByUserId = tenant.UserId.Value
                });
            }

            foreach (var item in preparedLines)
            {
                var line = new OrderLine
                {
                    OrderLineId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    OrderId = order.OrderId,
                    ProductId = item.ProductId,
                    ProductVariantId = item.ProductVariantId,
                    ProductNameSnapshot = item.ProductName,
                    VariantNameSnapshot = item.VariantName,
                    Quantity = item.Quantity,
                    UnitAmount = item.UnitAmount,
                    LineTotalAmount = item.LineTotalAmount,
                    Note = item.Note,
                    Status = OrderLineStatus.Open,
                    CreatedAtUtc = now
                };
                db.OrderLines.Add(line);
                if (tableSession is not null && primaryBill is not null)
                {
                    var assignment = new TableBillLine
                    {
                        TableBillLineId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        TableSessionId = tableSession.TableSessionId,
                        TableBillId = primaryBill.TableBillId,
                        OrderId = order.OrderId,
                        OrderLineId = line.OrderLineId,
                        Quantity = line.Quantity,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    };
                    db.TableBillLines.Add(assignment);
                    db.TableBillLineHistory.Add(new TableBillLineHistory
                    {
                        TableBillLineHistoryId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        TableSessionId = tableSession.TableSessionId,
                        OrderId = order.OrderId,
                        OrderLineId = line.OrderLineId,
                        EventType = TableBillLineHistoryEventType.Assigned,
                        ToTableBillId = primaryBill.TableBillId,
                        Quantity = line.Quantity,
                        OccurredAtUtc = now,
                        ActorUserId = tenant.UserId.Value
                    });
                }
                foreach (var modifier in item.Modifiers)
                {
                    db.OrderLineModifiers.Add(new OrderLineModifier
                    {
                        OrderLineModifierId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        OrderId = order.OrderId,
                        OrderLineId = line.OrderLineId,
                        ProductId = item.ProductId,
                        ModifierGroupId = modifier.ModifierGroupId,
                        ModifierOptionId = modifier.ModifierOptionId,
                        GroupNameSnapshot = modifier.GroupName,
                        OptionNameSnapshot = modifier.OptionName,
                        UnitAmount = modifier.UnitAmount
                    });
                }
                db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
                {
                    OrderLineStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderId = order.OrderId,
                    OrderLineId = line.OrderLineId,
                    FromStatus = null,
                    ToStatus = OrderLineStatus.Open,
                    ChangedByUserId = tenant.UserId.Value,
                    ChangedAtUtc = now
                });
            }

            db.OrderStatusHistory.Add(new OrderStatusHistory
            {
                OrderStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                OrderId = order.OrderId,
                FromStatus = null,
                ToStatus = OrderStatus.Open,
                ChangedByUserId = tenant.UserId.Value,
                ChangedAtUtc = now
            });

            if (tableSession?.Status == TableSessionStatus.BillRequested)
            {
                tableSession.Status = TableSessionStatus.Active;
                db.TableSessionHistory.Add(new TableSessionHistory
                {
                    TableSessionHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSession.TableSessionId,
                    EventType = TableSessionHistoryEventType.Reactivated,
                    PreviousStatus = TableSessionStatus.BillRequested,
                    NewStatus = TableSessionStatus.Active,
                    OccurredAtUtc = now,
                    ActorUserId = tenant.UserId!.Value
                });
            }

            await db.SaveChangesAsync(Ct);
            var response = await FullResponseAsync(order, canReadCustomers);
            await transaction.CommitAsync(Ct);
            return Results.Created(
                $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}/orders/{order.OrderId}",
                response);
        }
        catch (Exception exception) when (IsIdempotencyRace(exception))
        {
            return await ResolveIdempotencyRaceAsync(
                organizationId, branchId, tenant.UserId!.Value,
                normalized.IdempotencyKey, normalized.RequestHash, canReadCustomers);
        }
    }

    private async Task<string?> ValidateCustomerAsync(Guid organizationId, Guid customerId)
    {
        if (!await db.Customers.AsNoTracking().AnyAsync(customer =>
            customer.OrganizationId == organizationId
            && customer.CustomerId == customerId
            && customer.Status == CustomerStatus.Active, Ct))
        {
            return "El cliente debe estar activo y pertenecer a la organización.";
        }

        var latestProfileTimestamp = await db.CustomerConsents.AsNoTracking()
            .Where(consent => consent.OrganizationId == organizationId
                && consent.CustomerId == customerId
                && consent.Purpose == CustomerConsentPurpose.Profile)
            .Select(consent => (DateTime?)consent.RecordedAtUtc)
            .MaxAsync(Ct);
        if (latestProfileTimestamp is null)
            return "El cliente no tiene consentimiento vigente para la finalidad de perfil.";

        var latestProfileActions = await db.CustomerConsents.AsNoTracking()
            .Where(consent => consent.OrganizationId == organizationId
                && consent.CustomerId == customerId
                && consent.Purpose == CustomerConsentPurpose.Profile
                && consent.RecordedAtUtc == latestProfileTimestamp.Value)
            .Select(consent => consent.Action)
            .Distinct()
            .ToListAsync(Ct);
        return latestProfileActions.Contains(CustomerConsentAction.Granted)
            && !latestProfileActions.Contains(CustomerConsentAction.Revoked)
            ? null
            : "El cliente no tiene consentimiento vigente para la finalidad de perfil.";
    }

    private async Task<(PreparedLine? Line, string? Error)> PrepareLineAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        NormalizedLine request,
        DateTime now)
    {
        var product = await (
            from item in db.Products.AsNoTracking()
            join category in db.Categories.AsNoTracking()
                on new { item.OrganizationId, item.RestaurantId, item.CategoryId }
                equals new { category.OrganizationId, category.RestaurantId, category.CategoryId }
            where item.OrganizationId == organizationId
                && item.RestaurantId == restaurantId
                && item.ProductId == request.ProductId
            select new
            {
                item.ProductId,
                item.Name,
                item.Status,
                CategoryStatus = category.Status
            }).SingleOrDefaultAsync(Ct);
        if (product is null || product.Status != CatalogStatus.Active
            || product.CategoryStatus != CatalogStatus.Active)
        {
            return (null, "El producto o su categoría no están activos en esta sucursal.");
        }

        var publicationIsAvailable = await db.BranchProducts.AsNoTracking().AnyAsync(publication =>
            publication.OrganizationId == organizationId
            && publication.RestaurantId == restaurantId
            && publication.BranchId == branchId
            && publication.ProductId == request.ProductId
            && publication.IsEnabled
            && publication.AvailabilityStatus == AvailabilityStatus.Available, Ct);
        if (!publicationIsAvailable)
            return (null, "El producto no está habilitado y disponible en esta sucursal.");

        var variants = await db.ProductVariants.AsNoTracking()
            .Where(variant => variant.OrganizationId == organizationId
                && variant.RestaurantId == restaurantId
                && variant.ProductId == request.ProductId
                && variant.Status == CatalogStatus.Active)
            .Select(variant => new { variant.ProductVariantId, variant.Name })
            .ToListAsync(Ct);

        Guid? variantId = null;
        string? variantName = null;
        if (variants.Count == 0)
        {
            if (request.ProductVariantId.HasValue)
                return (null, "El producto no tiene variantes activas; no envíes una variante.");
        }
        else
        {
            var selectedVariant = variants.SingleOrDefault(variant =>
                variant.ProductVariantId == request.ProductVariantId);
            if (selectedVariant is null)
                return (null, "Selecciona una variante activa del producto.");
            variantId = selectedVariant.ProductVariantId;
            variantName = selectedVariant.Name;
        }

        var productPrice = await CurrentProductPriceAsync(
            organizationId, restaurantId, branchId, request.ProductId, variantId, now);
        if (productPrice.Error is not null)
            return (null, productPrice.Error);

        var rules = await (
            from rule in db.ProductModifierGroups.AsNoTracking()
            join modifierGroup in db.ModifierGroups.AsNoTracking()
                on new { rule.OrganizationId, rule.RestaurantId, rule.ModifierGroupId }
                equals new { modifierGroup.OrganizationId, modifierGroup.RestaurantId, modifierGroup.ModifierGroupId }
            where rule.OrganizationId == organizationId
                && rule.RestaurantId == restaurantId
                && rule.ProductId == request.ProductId
                && modifierGroup.Status == CatalogStatus.Active
            select new ActiveModifierRule(
                rule.ModifierGroupId, modifierGroup.Name, rule.MinimumSelections, rule.MaximumSelections))
            .ToListAsync(Ct);

        var selectedOptions = request.ModifierOptionIds.Length == 0
            ? []
            : await (
                from rule in db.ProductModifierGroups.AsNoTracking()
                join modifierGroup in db.ModifierGroups.AsNoTracking()
                    on new { rule.OrganizationId, rule.RestaurantId, rule.ModifierGroupId }
                    equals new { modifierGroup.OrganizationId, modifierGroup.RestaurantId, modifierGroup.ModifierGroupId }
                join option in db.ModifierOptions.AsNoTracking()
                    on new { modifierGroup.OrganizationId, modifierGroup.RestaurantId, modifierGroup.ModifierGroupId }
                    equals new { option.OrganizationId, option.RestaurantId, option.ModifierGroupId }
                where rule.OrganizationId == organizationId
                    && rule.RestaurantId == restaurantId
                    && rule.ProductId == request.ProductId
                    && modifierGroup.Status == CatalogStatus.Active
                    && option.Status == CatalogStatus.Active
                    && request.ModifierOptionIds.Contains(option.ModifierOptionId)
                select new SelectedModifierOption(
                    rule.ModifierGroupId, modifierGroup.Name, option.ModifierOptionId, option.Name))
                .ToListAsync(Ct);
        if (selectedOptions.Count != request.ModifierOptionIds.Length)
            return (null, "Una o más opciones no están activas o no pertenecen a los grupos de este producto.");

        foreach (var rule in rules)
        {
            var count = selectedOptions.Count(option => option.ModifierGroupId == rule.ModifierGroupId);
            if (count < rule.MinimumSelections || count > rule.MaximumSelections)
                return (null, "Las opciones seleccionadas no cumplen los mínimos y máximos del producto.");
        }

        var optionIds = request.ModifierOptionIds;
        var currentOptionPrices = optionIds.Length == 0
            ? []
            : await db.BranchModifierOptionPrices.AsNoTracking()
                .Where(price => price.OrganizationId == organizationId
                    && price.RestaurantId == restaurantId
                    && price.BranchId == branchId
                    && price.ProductId == request.ProductId
                    && optionIds.Contains(price.ModifierOptionId)
                    && price.ValidFromUtc <= now
                    && (price.ValidToUtc == null || now < price.ValidToUtc))
                .Select(price => new
                {
                    price.ModifierGroupId,
                    price.ModifierOptionId,
                    price.Amount
                })
                .ToListAsync(Ct);
        var pricesByOption = currentOptionPrices.GroupBy(price => price.ModifierOptionId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var modifiers = new List<PreparedModifier>(selectedOptions.Count);
        foreach (var option in selectedOptions)
        {
            if (!pricesByOption.TryGetValue(option.ModifierOptionId, out var matches)
                || matches.Length != 1
                || matches[0].ModifierGroupId != option.ModifierGroupId)
            {
                return (null, "Una o más opciones no tienen un único precio vigente en esta sucursal.");
            }

            modifiers.Add(new PreparedModifier(
                option.ModifierGroupId,
                option.ModifierOptionId,
                option.GroupName,
                option.Name,
                matches[0].Amount));
        }

        decimal unitAmount;
        decimal lineTotalAmount;
        try
        {
            unitAmount = checked(productPrice.Amount!.Value + modifiers.Sum(modifier => modifier.UnitAmount));
            lineTotalAmount = checked(unitAmount * request.Quantity);
        }
        catch (OverflowException)
        {
            return (null, "El importe de la línea excede el máximo permitido en COP.");
        }

        if (unitAmount > MaximumAmount || lineTotalAmount > MaximumAmount)
            return (null, "El importe de la línea excede el máximo permitido en COP.");

        return (new PreparedLine(
            request.ProductId,
            variantId,
            product.Name,
            variantName,
            request.Quantity,
            productPrice.Amount.Value,
            lineTotalAmount,
            request.Note,
            modifiers), null);
    }

    private async Task<(decimal? Amount, string? Error)> CurrentProductPriceAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid productId,
        Guid? variantId,
        DateTime now)
    {
        var matches = await db.BranchPrices.AsNoTracking()
            .Where(price => price.OrganizationId == organizationId
                && price.RestaurantId == restaurantId
                && price.BranchId == branchId
                && price.ProductId == productId
                && price.ProductVariantId == variantId
                && price.ValidFromUtc <= now
                && (price.ValidToUtc == null || now < price.ValidToUtc))
            .Select(price => price.Amount)
            .Take(2)
            .ToListAsync(Ct);
        return matches.Count switch
        {
            0 => (null, "El producto no tiene un precio vigente en esta sucursal."),
            1 => (matches[0], null),
            _ => (null, "El producto tiene más de un precio vigente en esta sucursal.")
        };
    }

    private async Task<long?> ReserveOrderNumberAsync(Guid organizationId, Guid branchId)
    {
        // The range lock also serializes first use when the branch has no counter row yet.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            IF NOT EXISTS
            (
                SELECT 1
                FROM dbo.BranchOrderCounter WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId} AND BranchId = {branchId}
            )
                INSERT dbo.BranchOrderCounter (OrganizationId, BranchId, NextOrderNumber)
                VALUES ({organizationId}, {branchId}, 1);
            """, Ct);

        var counter = await db.BranchOrderCounters
            .FromSqlInterpolated($"""
                SELECT *
                FROM dbo.BranchOrderCounter WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId} AND BranchId = {branchId}
                """)
            .SingleOrDefaultAsync(Ct);
        if (counter is null || counter.NextOrderNumber <= 0 || counter.NextOrderNumber == long.MaxValue)
            return null;

        var reserved = counter.NextOrderNumber;
        counter.NextOrderNumber++;
        return reserved;
    }

    private async Task<Order?> FindIdempotentOrderAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid idempotencyKey) =>
        await db.Orders.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.[Order] WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND BranchId = {branchId}
                    AND CreatedByUserId = {actorId}
                    AND IdempotencyKey = {idempotencyKey}
                """)
            .SingleOrDefaultAsync(Ct);

    private async Task<IResult> ResolveIdempotencyRaceAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid idempotencyKey,
        byte[] requestHash,
        bool canReadCustomers)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, Ct);
        var existing = await db.Orders.AsNoTracking().SingleOrDefaultAsync(order =>
            order.OrganizationId == organizationId
            && order.BranchId == branchId
            && order.CreatedByUserId == actorId
            && order.IdempotencyKey == idempotencyKey, Ct);
        if (existing is null)
            return Results.Conflict(new { error = "La creación coincidió con otra escritura. Reintenta la solicitud." });
        if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, requestHash))
            return IdempotencyConflict();

        var response = await FullResponseAsync(existing, canReadCustomers);
        await transaction.CommitAsync(Ct);
        return Results.Ok(response);
    }

    private static bool IsIdempotencyRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };

    private static IResult IdempotencyConflict() =>
        Results.Conflict(new { error = "La clave de idempotencia ya se usó con un contenido diferente." });

    private static NormalizedOrder Normalize(CreateOrderRequest request)
    {
        var channel = request.Channel switch
        {
            "Counter" => OrderChannel.Counter,
            "DineIn" => OrderChannel.DineIn,
            _ => (OrderChannel?)null
        };
        if (channel is null)
            return NormalizedOrder.Invalid("Channel debe ser Counter o DineIn.");
        if (channel == OrderChannel.Counter && request.TableSessionId.HasValue)
            return NormalizedOrder.Invalid("Un pedido Counter no puede incluir tableSessionId.");
        if (channel == OrderChannel.DineIn
            && (!request.TableSessionId.HasValue || request.TableSessionId == Guid.Empty))
            return NormalizedOrder.Invalid("Un pedido DineIn requiere un tableSessionId no vacío.");
        if (request.CustomerId == Guid.Empty || request.IdempotencyKey == Guid.Empty)
            return NormalizedOrder.Invalid("CustomerId e IdempotencyKey deben ser GUID no vacíos cuando se envían.");
        if (request.Lines is null || request.Lines.Length == 0)
            return NormalizedOrder.Invalid("El pedido debe contener al menos una línea.");

        var note = NormalizeNote(request.Note);
        if (note.Error is not null) return NormalizedOrder.Invalid(note.Error);

        var lines = new List<NormalizedLine>(request.Lines.Length);
        foreach (var line in request.Lines)
        {
            if (line.ProductId == Guid.Empty || line.ProductVariantId == Guid.Empty)
                return NormalizedOrder.Invalid("Los identificadores de producto y variante deben ser GUID no vacíos.");
            if (line.Quantity is < 1 or > 999)
                return NormalizedOrder.Invalid("La cantidad de cada línea debe estar entre 1 y 999.");
            if (line.ModifierOptionIds is null || line.ModifierOptionIds.Any(id => id == Guid.Empty)
                || line.ModifierOptionIds.Distinct().Count() != line.ModifierOptionIds.Length)
                return NormalizedOrder.Invalid("Las opciones deben ser una colección sin GUID vacíos ni duplicados.");

            var lineNote = NormalizeNote(line.Note);
            if (lineNote.Error is not null) return NormalizedOrder.Invalid(lineNote.Error);
            lines.Add(new NormalizedLine(
                line.ProductId,
                line.ProductVariantId,
                line.Quantity,
                lineNote.Value,
                line.ModifierOptionIds.OrderBy(id => id).ToArray()));
        }

        var normalizedLines = lines.Select(line => new
        {
            productId = line.ProductId,
            productVariantId = line.ProductVariantId,
            quantity = line.Quantity,
            note = line.Note,
            modifierOptionIds = line.ModifierOptionIds
        });
        var normalizedBytes = channel == OrderChannel.Counter
            ? JsonSerializer.SerializeToUtf8Bytes(new
            {
                channel = "Counter",
                customerId = request.CustomerId,
                note = note.Value,
                lines = normalizedLines
            })
            : JsonSerializer.SerializeToUtf8Bytes(new
            {
                channel = "DineIn",
                tableSessionId = request.TableSessionId,
                customerId = request.CustomerId,
                note = note.Value,
                lines = normalizedLines
            });
        return new NormalizedOrder(
            channel.Value,
            request.TableSessionId,
            request.CustomerId,
            note.Value,
            request.IdempotencyKey,
            lines,
            SHA256.HashData(normalizedBytes),
            null);
    }

    private static (string? Value, string? Error) NormalizeNote(string? value)
    {
        var note = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return note?.Length > 500
            ? (null, "Las notas admiten hasta 500 caracteres.")
            : (note, null);
    }

    private static DateTime UtcNow()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    private sealed record NormalizedOrder(
        OrderChannel Channel,
        Guid? TableSessionId,
        Guid? CustomerId,
        string? Note,
        Guid IdempotencyKey,
        IReadOnlyList<NormalizedLine> Lines,
        byte[] RequestHash,
        string? Error)
    {
        public static NormalizedOrder Invalid(string error) =>
            new(OrderChannel.Counter, null, null, null, Guid.Empty, [], [], error);
    }

    private sealed record NormalizedLine(
        Guid ProductId,
        Guid? ProductVariantId,
        int Quantity,
        string? Note,
        Guid[] ModifierOptionIds);

    private sealed record ActiveModifierRule(
        Guid ModifierGroupId,
        string GroupName,
        short MinimumSelections,
        short MaximumSelections);

    private sealed record SelectedModifierOption(
        Guid ModifierGroupId,
        string GroupName,
        Guid ModifierOptionId,
        string Name);

    private sealed record PreparedModifier(
        Guid ModifierGroupId,
        Guid ModifierOptionId,
        string GroupName,
        string OptionName,
        decimal UnitAmount);

    private sealed record PreparedLine(
        Guid ProductId,
        Guid? ProductVariantId,
        string ProductName,
        string? VariantName,
        int Quantity,
        decimal UnitAmount,
        decimal LineTotalAmount,
        string? Note,
        IReadOnlyList<PreparedModifier> Modifiers);
}
