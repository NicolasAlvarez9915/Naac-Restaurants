using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed record DiscountedOrderLine(
    decimal? ProductDiscountPercentage,
    decimal? OrderDiscountPercentage,
    decimal GrossUnitAmount,
    decimal ProductDiscountUnitAmount,
    decimal OrderDiscountUnitAmount,
    decimal NetUnitAmount,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal NetAmount);

internal sealed record OrderDiscountCalculation(
    decimal? OrderDiscountPercentage,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    IReadOnlyDictionary<Guid, DiscountedOrderLine> Lines);

internal static class OrderDiscountCalculations
{
    internal static OrderDiscountCalculation Calculate(
        IEnumerable<OrderLine> orderLines,
        IEnumerable<OrderDiscount> discounts)
    {
        var discountRows = discounts.Where(discount => discount.IsActive).ToArray();
        var orderPercentage = discountRows
            .Where(discount => discount.OrderLineId is null)
            .Select(discount => (decimal?)discount.Percentage)
            .SingleOrDefault();
        var linePercentages = discountRows
            .Where(discount => discount.OrderLineId.HasValue)
            .ToDictionary(discount => discount.OrderLineId!.Value, discount => discount.Percentage);

        var results = new Dictionary<Guid, DiscountedOrderLine>();
        decimal subtotal = 0m;
        decimal discountTotal = 0m;
        foreach (var line in orderLines)
        {
            var linePercentage = linePercentages.GetValueOrDefault(line.OrderLineId);
            var activeLinePercentage = linePercentages.ContainsKey(line.OrderLineId)
                ? linePercentage
                : (decimal?)null;
            var amounts = CalculateLine(line, orderPercentage, activeLinePercentage);
            results.Add(line.OrderLineId, amounts);
            if (line.Status == OrderLineStatus.Cancelled)
                continue;

            subtotal = checked(subtotal + amounts.GrossAmount);
            discountTotal = checked(discountTotal + amounts.DiscountAmount);
        }

        return new OrderDiscountCalculation(
            orderPercentage,
            subtotal,
            discountTotal,
            checked(subtotal - discountTotal),
            results);
    }

    internal static DiscountedOrderLine CalculateLine(
        OrderLine line,
        decimal? orderPercentage,
        decimal? productPercentage)
    {
        var grossUnit = line.LineTotalAmount / line.Quantity;
        if (line.Status == OrderLineStatus.Cancelled)
        {
            return new DiscountedOrderLine(
                null,
                orderPercentage,
                grossUnit,
                0m,
                0m,
                0m,
                line.LineTotalAmount,
                0m,
                0m);
        }

        var productDiscountUnit = DiscountUnit(grossUnit, productPercentage);
        var afterProduct = checked(grossUnit - productDiscountUnit);
        var orderDiscountUnit = DiscountUnit(afterProduct, orderPercentage);
        var netUnit = checked(afterProduct - orderDiscountUnit);
        var grossAmount = line.LineTotalAmount;
        var netAmount = checked(netUnit * line.Quantity);
        return new DiscountedOrderLine(
            productPercentage,
            orderPercentage,
            grossUnit,
            productDiscountUnit,
            orderDiscountUnit,
            netUnit,
            grossAmount,
            checked(grossAmount - netAmount),
            netAmount);
    }

    private static decimal DiscountUnit(decimal amount, decimal? percentage) =>
        percentage.HasValue
            ? decimal.Round(checked(amount * percentage.Value / 100m), 2, MidpointRounding.AwayFromZero)
            : 0m;
}
