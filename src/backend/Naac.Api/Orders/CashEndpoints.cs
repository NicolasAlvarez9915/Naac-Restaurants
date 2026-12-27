using System.Text.Json.Serialization;

namespace Naac.Api.Orders;

internal static class CashEndpoints
{
    internal static void MapCashEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapCashContextEndpoints();

        var branch = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}")
            .RequireAuthorization();

        branch.MapGet("/cash/session", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            HttpContext http) => service.CashSessionSummaryAsync(
                organizationId, restaurantId, branchId, http));
        branch.MapPost("/cash/sessions/open", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            OpenCashSessionRequest request,
            HttpContext http) => service.OpenCashSessionAsync(
                organizationId, restaurantId, branchId, request, http));
        branch.MapPost("/cash/sessions/{cashSessionId:guid}/movements", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid cashSessionId,
            RecordCashMovementRequest request,
            HttpContext http) => service.RecordCashMovementAsync(
                organizationId, restaurantId, branchId, cashSessionId, request, http));
        branch.MapPost("/cash/sessions/{cashSessionId:guid}/close", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid cashSessionId,
            CloseCashSessionRequest request,
            HttpContext http) => service.CloseCashSessionAsync(
                organizationId, restaurantId, branchId, cashSessionId, request, http));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpenCashSessionRequest(
    [property: JsonRequired] decimal OpeningAmount);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordCashMovementRequest(
    [property: JsonRequired] string? Direction,
    [property: JsonRequired] string? ReasonCode,
    [property: JsonRequired] decimal Amount,
    string? ReasonText,
    [property: JsonRequired] Guid IdempotencyKey);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CloseCashSessionRequest(
    [property: JsonRequired] decimal CountedAmount,
    string? DifferenceReasonCode,
    string? DifferenceReasonText,
    [property: JsonRequired] byte[]? ExpectedVersion);
