using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal async Task<IResult> CustomersAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        string? query,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.create", http);
        if (denial is not null) return denial;

        if (!await HasPermissionAsync(organizationId, branchId, "customers.read", Principal))
            return Results.Forbid();

        var prefix = query?.Trim();
        if (prefix is null || prefix.Length is < 2 or > 80)
            return Results.BadRequest(new { error = "La búsqueda debe tener entre 2 y 80 caracteres." });

        var candidates = await (
            from customer in db.Customers.AsNoTracking()
            where customer.OrganizationId == organizationId
                && customer.Status == CustomerStatus.Active
                && customer.DisplayName.StartsWith(prefix)
            let latestProfileTimestamp = (
                from consent in db.CustomerConsents.AsNoTracking()
                where consent.OrganizationId == organizationId
                    && consent.CustomerId == customer.CustomerId
                    && consent.Purpose == CustomerConsentPurpose.Profile
                select (DateTime?)consent.RecordedAtUtc).Max()
            where latestProfileTimestamp.HasValue
                && db.CustomerConsents.AsNoTracking().Any(consent =>
                    consent.OrganizationId == organizationId
                    && consent.CustomerId == customer.CustomerId
                    && consent.Purpose == CustomerConsentPurpose.Profile
                    && consent.RecordedAtUtc == latestProfileTimestamp.Value
                    && consent.Action == CustomerConsentAction.Granted)
                && !db.CustomerConsents.AsNoTracking().Any(consent =>
                    consent.OrganizationId == organizationId
                    && consent.CustomerId == customer.CustomerId
                    && consent.Purpose == CustomerConsentPurpose.Profile
                    && consent.RecordedAtUtc == latestProfileTimestamp.Value
                    && consent.Action == CustomerConsentAction.Revoked)
            orderby customer.DisplayName, customer.CustomerId
            select new CustomerCandidate(customer.CustomerId, customer.DisplayName))
            .Take(20)
            .ToListAsync(Ct);

        return Results.Ok(candidates);
    }
}

internal sealed record CustomerCandidate(Guid CustomerId, string DisplayName);
