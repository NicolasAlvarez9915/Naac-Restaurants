using Naac.Persistence.Entities;

namespace Naac.Persistence.Seed;

internal static class RbacCatalogSeeds
{
    private static readonly DateTime SeededAtUtc =
        new(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

    internal static readonly Guid PlatformAdminId =
        new("012A0000-0000-5000-8000-000000000001");
    internal static readonly Guid OrganizationAdminId =
        new("012A0000-0000-5000-8000-000000000002");
    internal static readonly Guid RestaurantAdminId =
        new("012A0000-0000-5000-8000-000000000003");
    internal static readonly Guid BranchAdminId =
        new("012A0000-0000-5000-8000-000000000004");
    internal static readonly Guid CashierId =
        new("012A0000-0000-5000-8000-000000000005");
    internal static readonly Guid WaiterId =
        new("012A0000-0000-5000-8000-000000000006");
    internal static readonly Guid KitchenId =
        new("012A0000-0000-5000-8000-000000000007");
    internal static readonly Guid InventoryManagerId =
        new("012A0000-0000-5000-8000-000000000008");
    internal static readonly Guid DeliveryCoordinatorId =
        new("012A0000-0000-5000-8000-000000000009");
    internal static readonly Guid AuditorId =
        new("012A0000-0000-5000-8000-000000000010");

    internal static readonly Permission[] Permissions =
    [
        Permission("cities.manage", "platform", "Crear, editar, activar/desactivar y consultar ciudades."),
        Permission("organizations.manage", "platform", "Crear, configurar, activar/suspender y consultar organizaciones."),
        Permission("platform.audit.read", "platform", "Consultar auditoría administrativa global. No implica acceso a datos operativos de clientes."),
        Permission("organization.settings.manage", "organization", "Consultar y modificar configuración de organización dentro del ámbito."),
        Permission("restaurants.manage", "organization", "Crear, configurar, activar/desactivar y consultar restaurantes del ámbito."),
        Permission("branches.manage", "organization", "Crear, configurar, activar/desactivar y consultar sucursales del ámbito."),
        Permission("memberships.manage", "organization", "Consultar, invitar, cambiar estado y revocar membresías del ámbito."),
        Permission("roles.manage", "organization", "Clonar plantillas, crear/editar roles personalizados y asignar/revocar roles dentro de la autoridad del usuario."),
        Permission("catalog.read", "catalog", "Consultar categorías y catálogo permitido."),
        Permission("catalog.products.manage", "catalog", "Crear, editar y desactivar categorías, productos, variantes y complementos."),
        Permission("catalog.prices.manage", "catalog", "Modificar precios dentro del ámbito."),
        Permission("catalog.availability.manage", "catalog", "Cambiar disponibilidad por sucursal."),
        Permission("orders.read", "orders", "Consultar pedidos del ámbito."),
        Permission("orders.create", "orders", "Crear pedidos y agregar líneas mientras el flujo lo permita."),
        Permission("orders.submit", "orders", "Enviar pedido/comanda al flujo de preparación."),
        Permission("orders.cancel", "orders", "Cancelar pedido completo antes de que existan líneas entregadas; exige motivo."),
        Permission("orders.cancel_unserved_lines", "orders", "Cancelar líneas no entregadas de pedido en curso; exige motivo."),
        Permission("kitchen.tickets.read", "kitchen", "Consultar comandas asignadas al ámbito/estación."),
        Permission("kitchen.start", "kitchen", "Iniciar preparación."),
        Permission("kitchen.mark_ready", "kitchen", "Marcar línea/comanda lista."),
        Permission("kitchen.mark_delivered", "kitchen", "Registrar entrega de productos al servicio/cliente."),
        Permission("tables.read", "tables", "Consultar mesas y sesiones."),
        Permission("tables.open_session", "tables", "Ocupar mesa e iniciar cuenta/sesión."),
        Permission("tables.move_session", "tables", "Trasladar sesión/cuenta a otra mesa permitida."),
        Permission("tables.request_bill", "tables", "Solicitar cuenta."),
        Permission("tables.split_bill", "tables", "Dividir cuenta de acuerdo con las reglas aprobadas."),
        Permission("tables.close_session", "tables", "Cerrar sesión de mesa, sujeto a validación de pago y servicio."),
        Permission("tables.manage", "tables", "Configurar mesas físicas de la sucursal."),
        Permission("tables.mark_clean", "tables", "Registrar que una mesa terminó de limpiarse."),
        Permission("sales.create", "pos", "Registrar venta y líneas confirmadas."),
        Permission("payments.record", "pos", "Registrar pago válido (efectivo u otro método disponible)."),
        Permission("payments.refund_cash", "pos", "Registrar devolución parcial/total de un pago original en efectivo."),
        Permission("discounts.apply", "pos", "Aplicar descuento sin límite numérico configurado, si el usuario tiene este permiso. Registrar actor e importe; el total de la venta no puede ser negativo."),
        Permission("cash.open", "cash", "Abrir sesión de caja y registrar base inicial."),
        Permission("cash.record_movement", "cash", "Registrar entrada/salida de efectivo autorizada con motivo."),
        Permission("cash.close", "cash", "Cerrar caja cuando el efectivo contado coincide con el esperado. Una caja cerrada no puede reabrirse."),
        Permission("cash.close_with_difference", "cash", "Cerrar con diferencia; exige motivo obligatorio y auditoría."),
        Permission("inventory.read", "inventory", "Consultar existencias y movimientos."),
        Permission("inventory.record_movement", "inventory", "Registrar entradas, salidas o transferencias autorizadas."),
        Permission("inventory.adjust", "inventory", "Ajustar existencia; exige motivo y auditoría."),
        Permission("recipes.manage", "inventory", "Crear/editar recetas y cantidades por producto."),
        Permission("reports.sales.read", "reports", "Consultar informes de venta."),
        Permission("reports.cash.read", "reports", "Consultar cierres, movimientos y diferencias de caja."),
        Permission("reports.inventory.read", "reports", "Consultar informes de inventario."),
        Permission("audit.operations.read", "reports", "Consultar historial operativo dentro del ámbito."),
        Permission("customers.read", "customers", "Consultar perfiles registrados de clientes de la organización dentro del ámbito autorizado."),
        Permission("customers.create", "customers", "Crear un perfil de cliente con su consentimiento."),
        Permission("customers.update", "customers", "Actualizar un perfil de cliente."),
        Permission("customers.deactivate", "customers", "Desactivar un perfil conservando referencias e historial."),
        Permission("delivery.orders.read", "delivery", "Consultar pedidos a domicilio.", isP1: true),
        Permission("delivery.assign_driver", "delivery", "Asignar o cambiar repartidor.", isP1: true),
        Permission("delivery.update_status", "delivery", "Actualizar estados permitidos de despacho/entrega.", isP1: true),
        Permission("delivery.zones.manage", "delivery", "Administrar zonas de cobertura.", isP1: true),
        Permission("delivery.fees.manage", "delivery", "Administrar tarifas de domicilio.", isP1: true),
        Permission("pickup.orders.read", "pickup", "Consultar pedidos para recoger.", isP1: true),
        Permission("pickup.update_status", "pickup", "Actualizar estados de preparación/entrega en recogida.", isP1: true),
        Permission("orders.correct_paid_non_cash", "orders", "Registrar cancelación administrativa de una línea pagada con medio no cash; no emite devolución ni altera el pago original."),
        Permission("orders.correct_delivery_error", "orders", "Corregir entrega de un producto distinto al solicitado, vinculando reposición, motivo y consumos de inventario."),
        Permission("kitchen.routing.manage", "kitchen", "Crear, configurar, activar/desactivar estaciones y rutas de preparación por sucursal.")
    ];

    internal static readonly RoleTemplate[] RoleTemplates =
    [
        Template(PlatformAdminId, "platform-admin", "Administrador de plataforma", 1),
        Template(OrganizationAdminId, "organization-admin", "Administrador de organización", 2),
        Template(RestaurantAdminId, "restaurant-admin", "Administrador de restaurante", 4),
        Template(BranchAdminId, "branch-admin", "Administrador de sucursal", 8),
        Template(CashierId, "cashier", "Cajero", 8),
        Template(WaiterId, "waiter", "Mesero", 8),
        Template(KitchenId, "kitchen", "Cocina", 8),
        Template(InventoryManagerId, "inventory-manager", "Encargado de inventario", 12),
        Template(DeliveryCoordinatorId, "delivery-coordinator", "Coordinador de domicilios (P1)", 12),
        Template(AuditorId, "auditor-read-only", "Auditor/consulta", 14)
    ];

    internal static readonly RoleTemplatePermission[] RoleTemplatePermissions =
        CreateRoleTemplatePermissions();

    private static Permission Permission(
        string key,
        string module,
        string description,
        bool isP1 = false) => new()
    {
        PermissionKey = key,
        ModuleCode = module,
        Description = description,
        IsP1 = isP1
    };

    private static RoleTemplate Template(
        Guid id,
        string code,
        string name,
        byte scopeMask) => new()
    {
        RoleTemplateId = id,
        Code = code,
        Name = name,
        AllowedScopeMask = scopeMask,
        IsReadOnly = true,
        CreatedAtUtc = SeededAtUtc,
        UpdatedAtUtc = SeededAtUtc
    };

    private static RoleTemplatePermission[] CreateRoleTemplatePermissions()
    {
        var grants = new List<RoleTemplatePermission>();
        Add(grants, PlatformAdminId,
            "cities.manage",
            "organizations.manage",
            "platform.audit.read");
        Add(grants, OrganizationAdminId,
            "organization.settings.manage",
            "restaurants.manage",
            "branches.manage",
            "memberships.manage",
            "roles.manage",
            "reports.sales.read",
            "reports.cash.read",
            "reports.inventory.read",
            "audit.operations.read");
        Add(grants, RestaurantAdminId,
            "restaurants.manage",
            "branches.manage",
            "catalog.read",
            "catalog.products.manage",
            "catalog.prices.manage",
            "catalog.availability.manage",
            "customers.read",
            "customers.create",
            "customers.update",
            "customers.deactivate",
            "reports.sales.read",
            "reports.cash.read",
            "reports.inventory.read",
            "audit.operations.read",
            "payments.refund_cash",
            "cash.close_with_difference",
            "orders.correct_paid_non_cash",
            "kitchen.routing.manage");
        Add(grants, BranchAdminId,
            "orders.read",
            "orders.create",
            "orders.submit",
            "orders.cancel",
            "orders.cancel_unserved_lines",
            "orders.correct_paid_non_cash",
            "orders.correct_delivery_error",
            "kitchen.tickets.read",
            "kitchen.routing.manage",
            "kitchen.start",
            "kitchen.mark_ready",
            "kitchen.mark_delivered",
            "tables.read",
            "tables.open_session",
            "tables.move_session",
            "tables.request_bill",
            "tables.split_bill",
            "tables.close_session",
            "tables.manage",
            "tables.mark_clean",
            "sales.create",
            "payments.record",
            "payments.refund_cash",
            "discounts.apply",
            "cash.open",
            "cash.record_movement",
            "cash.close",
            "cash.close_with_difference",
            "inventory.read",
            "inventory.record_movement",
            "inventory.adjust",
            "recipes.manage",
            "customers.read",
            "customers.create",
            "customers.update",
            "customers.deactivate",
            "reports.sales.read",
            "reports.cash.read",
            "reports.inventory.read",
            "audit.operations.read");
        Add(grants, CashierId,
            "orders.read",
            "orders.create",
            "orders.submit",
            "sales.create",
            "payments.record",
            "tables.read",
            "tables.split_bill",
            "cash.open",
            "cash.record_movement",
            "cash.close",
            "discounts.apply");
        Add(grants, WaiterId,
            "orders.read",
            "orders.create",
            "orders.submit",
            "tables.read",
            "tables.open_session",
            "tables.move_session",
            "tables.request_bill",
            "tables.split_bill",
            "tables.mark_clean",
            "kitchen.mark_delivered");
        Add(grants, KitchenId,
            "kitchen.tickets.read",
            "kitchen.start",
            "kitchen.mark_ready");
        Add(grants, InventoryManagerId,
            "inventory.read",
            "inventory.record_movement",
            "inventory.adjust",
            "recipes.manage",
            "reports.inventory.read");
        Add(grants, DeliveryCoordinatorId,
            "delivery.orders.read",
            "delivery.assign_driver",
            "delivery.update_status",
            "delivery.zones.manage",
            "delivery.fees.manage",
            "customers.read");
        Add(grants, AuditorId,
            "reports.sales.read",
            "reports.cash.read",
            "reports.inventory.read",
            "audit.operations.read");
        return grants.ToArray();
    }

    private static void Add(
        ICollection<RoleTemplatePermission> grants,
        Guid roleTemplateId,
        params string[] permissionKeys)
    {
        foreach (var permissionKey in permissionKeys)
        {
            grants.Add(new RoleTemplatePermission
            {
                RoleTemplateId = roleTemplateId,
                PermissionKey = permissionKey
            });
        }
    }
}
