namespace Naac.Api.Kitchen;

internal static class KitchenWorkflowEndpoints
{
    internal static void MapKitchenWorkflowEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/organizations/{organizationId:guid}/kitchen")
            .RequireAuthorization()
            .MapGet("/tickets-context", (
                KitchenWorkflowService service,
                Guid organizationId,
                HttpContext http) => service.TicketsContextAsync(organizationId, http));

        var kitchen = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}/kitchen")
            .RequireAuthorization();

        kitchen.MapGet("/tickets", (KitchenWorkflowService service, Guid organizationId, Guid restaurantId,
            Guid branchId, HttpContext http) =>
            service.TicketsAsync(organizationId, restaurantId, branchId, http));

        var lines = kitchen.MapGroup(
            "/orders/{orderId:guid}/tickets/{ticketId:guid}/lines/{orderLineId:guid}");
        lines.MapPost("/start", (KitchenWorkflowService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId, HttpContext http) =>
            service.StartAsync(organizationId, restaurantId, branchId, orderId, ticketId, orderLineId, http));
        lines.MapPost("/ready", (KitchenWorkflowService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId, HttpContext http) =>
            service.MarkReadyAsync(organizationId, restaurantId, branchId, orderId, ticketId, orderLineId, http));
        lines.MapPost("/deliver", (KitchenWorkflowService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId, HttpContext http) =>
            service.DeliverAsync(organizationId, restaurantId, branchId, orderId, ticketId, orderLineId, http));
    }
}
