using System.Text.Json.Serialization;
using Naac.Api.Organizations;

namespace Naac.Api.Kitchen;

internal static class KitchenConfigurationEndpoints
{
    internal static void MapKitchenConfigurationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/organizations/{organizationId:guid}/kitchen")
            .RequireAuthorization()
            .MapGet("/context", (KitchenRoutingService service, Guid organizationId, HttpContext http) =>
                service.BranchContextAsync(organizationId, http));

        var kitchen = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}/kitchen")
            .RequireAuthorization();

        kitchen.MapGet("/routing-context", (KitchenRoutingService service, HttpContext http) =>
            service.RoutingContextAsync(http));

        var writes = kitchen.MapGroup("").AddEndpointFilter(OrganizationManagementEndpoints.SaveAtomicallyAsync);
        writes.MapPost("/stations", (KitchenRoutingService service, CreateStationRequest request, HttpContext http) =>
            service.CreateStationAsync(request, http));
        writes.MapPut("/stations/{stationId:guid}",
            (KitchenRoutingService service, Guid stationId, UpdateStationRequest request, HttpContext http) =>
                service.UpdateStationAsync(stationId, request, http));
        writes.MapPost("/routes", (KitchenRoutingService service, CreateRouteRequest request, HttpContext http) =>
            service.CreateRouteAsync(request, http));
        writes.MapPut("/routes/{routeId:guid}",
            (KitchenRoutingService service, Guid routeId, UpdateRouteRequest request, HttpContext http) =>
                service.UpdateRouteAsync(routeId, request, http));
        writes.MapDelete("/routes/{routeId:guid}",
            (KitchenRoutingService service, Guid routeId, HttpContext http) =>
                service.DeleteRouteAsync(routeId, http));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateStationRequest(
    string? Code,
    string? Name,
    [property: JsonRequired] int DisplayOrder,
    bool? IsDefault);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdateStationRequest(
    string? Code,
    string? Name,
    [property: JsonRequired] int DisplayOrder,
    [property: JsonRequired] bool IsActive,
    [property: JsonRequired] bool IsDefault,
    [property: JsonRequired] byte[]? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateRouteRequest(
    [property: JsonRequired] Guid StationId,
    Guid? ProductId,
    Guid? CategoryId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdateRouteRequest(
    [property: JsonRequired] Guid StationId,
    Guid? ProductId,
    Guid? CategoryId,
    [property: JsonRequired] byte[]? ExpectedVersion);
