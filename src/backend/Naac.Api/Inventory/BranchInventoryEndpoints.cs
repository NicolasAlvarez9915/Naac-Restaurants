using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal static class BranchInventoryEndpoints
{
    internal static void MapBranchInventory(this RouteGroupBuilder organization)
    {
        var branch = organization.MapGroup("/restaurants/{restaurantId:guid}/branches/{branchId:guid}/inventory")
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                var service = http.RequestServices.GetRequiredService<InventoryService>();
                return await service.AuthorizeBranchAsync(http) ?? await next(context);
            });
        branch.MapGet("/balances", (InventoryService s) => s.BalancesAsync());
        branch.MapGet("/items/{inventoryItemId:guid}/movements",
            (InventoryService s, Guid inventoryItemId, DateTimeOffset? from, DateTimeOffset? to, Guid? cursor, int? limit) =>
                s.MovementsAsync(inventoryItemId, from, to, cursor, limit ?? 50));
        branch.MapPost("/movements", (InventoryService s, MovementRequest request) => s.RecordAsync(request));

        var transfers = branch.MapGroup("/transfers");
        transfers.MapGet("", (InventoryService s, Guid? cursor, int? limit) => s.TransfersAsync(cursor, limit ?? 50));
        transfers.MapPost("", (InventoryService s, CreateTransferRequest request) => s.CreateTransferAsync(request));
        var transfer = transfers.MapGroup("/{transferId:guid}");
        transfer.MapGet("", (InventoryService s, Guid transferId) => s.TransferAsync(transferId));
        transfer.MapPut("/lines", (InventoryService s, Guid transferId, TransferLinesRequest request) =>
            s.ChangeTransferAsync(transferId, request.ExpectedVersion, TransferOperation.Edit, request.Lines));
        transfer.MapPost("/cancel", (InventoryService s, Guid transferId, TransferVersionRequest request) =>
            s.ChangeTransferAsync(transferId, request.ExpectedVersion, TransferOperation.Cancel));
        transfer.MapPost("/dispatch", (InventoryService s, Guid transferId, TransferVersionRequest request) =>
            s.ChangeTransferAsync(transferId, request.ExpectedVersion, TransferOperation.Dispatch));
        transfer.MapPost("/receive", (InventoryService s, Guid transferId, ReceiveRequest request) =>
            s.ChangeTransferAsync(transferId, request.ExpectedVersion, TransferOperation.Receive, receipts: request.Lines));
    }
}

internal sealed partial class InventoryService
{
    private Guid BranchId { get; set; }
    private ClaimsPrincipal Principal { get; set; } = null!;

    internal async Task<IResult?> AuthorizeBranchAsync(HttpContext http)
    {
        Ct = http.RequestAborted;
        Principal = http.User;
        if (tenant.OrganizationId is null || tenant.UserId is null) return Results.Forbid();
        if (!Guid.TryParse(http.GetRouteValue("restaurantId")?.ToString(), out var restaurantId)
            || !Guid.TryParse(http.GetRouteValue("branchId")?.ToString(), out var branchId)) return Results.NotFound();
        RestaurantId = restaurantId;
        BranchId = branchId;
        var transferRead = HttpMethods.IsGet(http.Request.Method) &&
            (http.GetRouteValue("transferId") is not null ||
             http.Request.Path.Value?.EndsWith("/transfers", StringComparison.OrdinalIgnoreCase) == true);
        var permission = HttpMethods.IsGet(http.Request.Method) ? "inventory.read" : "inventory.record_movement";
        return await CheckBranchAsync(branchId, restaurantId, permission,
            transferRead ? "inventory.record_movement" : null);
    }

    private Task<bool> AllowedAsync(Guid branch, string permission) =>
        resolver.HasOrganizationPermissionAsync(Principal, permission, new(Org, new BranchAuthorizationResource(branch)), Ct);

    private async Task<IResult?> CheckBranchAsync(
        Guid branch, Guid? restaurant, string permission, string? alternativePermission = null)
    {
        var resource = await (
            from b in db.Branches.AsNoTracking()
            join r in db.Restaurants.AsNoTracking() on b.RestaurantId equals r.RestaurantId
            where b.OrganizationId == Org && r.OrganizationId == Org && b.BranchId == branch
                && (restaurant == null || b.RestaurantId == restaurant)
            select new { b.Status, Parent = r.Status }).SingleOrDefaultAsync(Ct);
        if (resource is null) return Results.NotFound();
        if (!await AllowedAsync(branch, permission) &&
            (alternativePermission is null || !await AllowedAsync(branch, alternativePermission)))
            return Results.Forbid();
        return resource.Status == BranchStatus.Active && resource.Parent == RestaurantStatus.Active
            ? null : Conflict("La sucursal y su restaurante deben estar activos.");
    }

    private static string? CleanText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MovementRequest([property: JsonRequired] Guid InventoryItemId, string? MovementType,
    string? Direction, [property: JsonRequired] decimal Quantity, [property: JsonRequired] Guid UnitOfMeasureId,
    string? ReasonCode, string? ReasonText, [property: JsonRequired] Guid IdempotencyKey);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record TransferLineRequest([property: JsonRequired] Guid InventoryItemId,
    [property: JsonRequired] decimal RequestedBaseQuantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateTransferRequest([property: JsonRequired] Guid DestinationBranchId,
    string? ReasonCode, string? ReasonText, TransferLineRequest[]? Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record TransferLinesRequest(byte[]? ExpectedVersion, TransferLineRequest[]? Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record TransferVersionRequest(byte[]? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptLineRequest([property: JsonRequired] Guid InventoryTransferLineId,
    [property: JsonRequired] decimal ReceivedBaseQuantity, string? DiscrepancyCode, string? DiscrepancyText);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiveRequest(byte[]? ExpectedVersion, ReceiptLineRequest[]? Lines);

internal enum TransferOperation { Edit, Cancel, Dispatch, Receive }
