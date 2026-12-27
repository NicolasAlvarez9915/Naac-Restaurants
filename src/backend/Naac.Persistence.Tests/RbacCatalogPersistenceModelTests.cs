using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class RbacCatalogPersistenceModelTests
{
    private static readonly PermissionExpectation[] ExpectedPermissions =
    [
        new("cities.manage", "platform", "Crear, editar, activar/desactivar y consultar ciudades."),
        new("organizations.manage", "platform", "Crear, configurar, activar/suspender y consultar organizaciones."),
        new("platform.audit.read", "platform", "Consultar auditoría administrativa global. No implica acceso a datos operativos de clientes."),
        new("organization.settings.manage", "organization", "Consultar y modificar configuración de organización dentro del ámbito."),
        new("restaurants.manage", "organization", "Crear, configurar, activar/desactivar y consultar restaurantes del ámbito."),
        new("branches.manage", "organization", "Crear, configurar, activar/desactivar y consultar sucursales del ámbito."),
        new("memberships.manage", "organization", "Consultar, invitar, cambiar estado y revocar membresías del ámbito."),
        new("roles.manage", "organization", "Clonar plantillas, crear/editar roles personalizados y asignar/revocar roles dentro de la autoridad del usuario."),
        new("catalog.read", "catalog", "Consultar categorías y catálogo permitido."),
        new("catalog.products.manage", "catalog", "Crear, editar y desactivar categorías, productos, variantes y complementos."),
        new("catalog.prices.manage", "catalog", "Modificar precios dentro del ámbito."),
        new("catalog.availability.manage", "catalog", "Cambiar disponibilidad por sucursal."),
        new("orders.read", "orders", "Consultar pedidos del ámbito."),
        new("orders.create", "orders", "Crear pedidos y agregar líneas mientras el flujo lo permita."),
        new("orders.submit", "orders", "Enviar pedido/comanda al flujo de preparación."),
        new("orders.cancel", "orders", "Cancelar pedido completo antes de que existan líneas entregadas; exige motivo."),
        new("orders.cancel_unserved_lines", "orders", "Cancelar líneas no entregadas de pedido en curso; exige motivo."),
        new("kitchen.tickets.read", "kitchen", "Consultar comandas asignadas al ámbito/estación."),
        new("kitchen.start", "kitchen", "Iniciar preparación."),
        new("kitchen.mark_ready", "kitchen", "Marcar línea/comanda lista."),
        new("kitchen.mark_delivered", "kitchen", "Registrar entrega de productos al servicio/cliente."),
        new("tables.read", "tables", "Consultar mesas y sesiones."),
        new("tables.open_session", "tables", "Ocupar mesa e iniciar cuenta/sesión."),
        new("tables.move_session", "tables", "Trasladar sesión/cuenta a otra mesa permitida."),
        new("tables.request_bill", "tables", "Solicitar cuenta."),
        new("tables.split_bill", "tables", "Dividir cuenta de acuerdo con las reglas aprobadas."),
        new("tables.close_session", "tables", "Cerrar sesión de mesa, sujeto a validación de pago y servicio."),
        new("tables.manage", "tables", "Configurar mesas físicas de la sucursal."),
        new("tables.mark_clean", "tables", "Registrar que una mesa terminó de limpiarse."),
        new("sales.create", "pos", "Registrar venta y líneas confirmadas."),
        new("payments.record", "pos", "Registrar pago válido (efectivo u otro método disponible)."),
        new("payments.refund_cash", "pos", "Registrar devolución parcial/total de un pago original en efectivo."),
        new("discounts.apply", "pos", "Aplicar descuento sin límite numérico configurado, si el usuario tiene este permiso. Registrar actor e importe; el total de la venta no puede ser negativo."),
        new("cash.open", "cash", "Abrir sesión de caja y registrar base inicial."),
        new("cash.record_movement", "cash", "Registrar entrada/salida de efectivo autorizada con motivo."),
        new("cash.close", "cash", "Cerrar caja cuando el efectivo contado coincide con el esperado. Una caja cerrada no puede reabrirse."),
        new("cash.close_with_difference", "cash", "Cerrar con diferencia; exige motivo obligatorio y auditoría."),
        new("inventory.read", "inventory", "Consultar existencias y movimientos."),
        new("inventory.record_movement", "inventory", "Registrar entradas, salidas o transferencias autorizadas."),
        new("inventory.adjust", "inventory", "Ajustar existencia; exige motivo y auditoría."),
        new("recipes.manage", "inventory", "Crear/editar recetas y cantidades por producto."),
        new("reports.sales.read", "reports", "Consultar informes de venta."),
        new("reports.cash.read", "reports", "Consultar cierres, movimientos y diferencias de caja."),
        new("reports.inventory.read", "reports", "Consultar informes de inventario."),
        new("audit.operations.read", "reports", "Consultar historial operativo dentro del ámbito."),
        new("customers.read", "customers", "Consultar perfiles registrados de clientes de la organización dentro del ámbito autorizado."),
        new("customers.create", "customers", "Crear un perfil de cliente con su consentimiento."),
        new("customers.update", "customers", "Actualizar un perfil de cliente."),
        new("customers.deactivate", "customers", "Desactivar un perfil conservando referencias e historial."),
        new("delivery.orders.read", "delivery", "Consultar pedidos a domicilio.", true),
        new("delivery.assign_driver", "delivery", "Asignar o cambiar repartidor.", true),
        new("delivery.update_status", "delivery", "Actualizar estados permitidos de despacho/entrega.", true),
        new("delivery.zones.manage", "delivery", "Administrar zonas de cobertura.", true),
        new("delivery.fees.manage", "delivery", "Administrar tarifas de domicilio.", true),
        new("pickup.orders.read", "pickup", "Consultar pedidos para recoger.", true),
        new("pickup.update_status", "pickup", "Actualizar estados de preparación/entrega en recogida.", true),
        new("orders.correct_paid_non_cash", "orders", "Registrar cancelación administrativa de una línea pagada con medio no cash; no emite devolución ni altera el pago original."),
        new("orders.correct_delivery_error", "orders", "Corregir entrega de un producto distinto al solicitado, vinculando reposición, motivo y consumos de inventario."),
        new("kitchen.routing.manage", "kitchen", "Crear, configurar, activar/desactivar estaciones y rutas de preparación por sucursal.")
    ];

    private static readonly TemplateExpectation[] ExpectedTemplates =
    [
        new("platform-admin", "012A0000-0000-5000-8000-000000000001", "Administrador de plataforma", 1),
        new("organization-admin", "012A0000-0000-5000-8000-000000000002", "Administrador de organización", 2),
        new("restaurant-admin", "012A0000-0000-5000-8000-000000000003", "Administrador de restaurante", 4),
        new("branch-admin", "012A0000-0000-5000-8000-000000000004", "Administrador de sucursal", 8),
        new("cashier", "012A0000-0000-5000-8000-000000000005", "Cajero", 8),
        new("waiter", "012A0000-0000-5000-8000-000000000006", "Mesero", 8),
        new("kitchen", "012A0000-0000-5000-8000-000000000007", "Cocina", 8),
        new("inventory-manager", "012A0000-0000-5000-8000-000000000008", "Encargado de inventario", 12),
        new("delivery-coordinator", "012A0000-0000-5000-8000-000000000009", "Coordinador de domicilios (P1)", 12),
        new("auditor-read-only", "012A0000-0000-5000-8000-000000000010", "Auditor/consulta", 14)
    ];

    private static readonly IReadOnlyDictionary<string, string[]> ExpectedGrants =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["platform-admin"] =
            [
                "cities.manage", "organizations.manage", "platform.audit.read"
            ],
            ["organization-admin"] =
            [
                "organization.settings.manage", "restaurants.manage", "branches.manage",
                "memberships.manage", "roles.manage", "reports.sales.read", "reports.cash.read",
                "reports.inventory.read", "audit.operations.read"
            ],
            ["restaurant-admin"] =
            [
                "restaurants.manage", "branches.manage", "catalog.read", "catalog.products.manage",
                "catalog.prices.manage", "catalog.availability.manage", "customers.read",
                "customers.create", "customers.update", "customers.deactivate", "reports.sales.read",
                "reports.cash.read", "reports.inventory.read", "audit.operations.read",
                "payments.refund_cash", "cash.close_with_difference", "orders.correct_paid_non_cash",
                "kitchen.routing.manage"
            ],
            ["branch-admin"] =
            [
                "orders.read", "orders.create", "orders.submit", "orders.cancel",
                "orders.cancel_unserved_lines", "orders.correct_paid_non_cash",
                "orders.correct_delivery_error", "kitchen.tickets.read", "kitchen.start",
                "kitchen.routing.manage", "kitchen.mark_ready", "kitchen.mark_delivered", "tables.read",
                "tables.open_session", "tables.move_session", "tables.request_bill",
                "tables.split_bill", "tables.close_session", "tables.manage", "tables.mark_clean",
                "sales.create", "payments.record",
                "payments.refund_cash", "discounts.apply", "cash.open", "cash.record_movement",
                "cash.close", "cash.close_with_difference", "inventory.read",
                "inventory.record_movement", "inventory.adjust", "recipes.manage", "customers.read",
                "customers.create", "customers.update", "customers.deactivate", "reports.sales.read",
                "reports.cash.read", "reports.inventory.read", "audit.operations.read"
            ],
            ["cashier"] =
            [
                "orders.read", "orders.create", "orders.submit", "sales.create", "payments.record",
                "tables.read", "tables.split_bill", "cash.open", "cash.record_movement",
                "cash.close", "discounts.apply"
            ],
            ["waiter"] =
            [
                "orders.read", "orders.create", "orders.submit", "tables.read", "tables.open_session",
                "tables.move_session", "tables.request_bill", "tables.split_bill", "tables.mark_clean",
                "kitchen.mark_delivered"
            ],
            ["kitchen"] =
            [
                "kitchen.tickets.read", "kitchen.start", "kitchen.mark_ready"
            ],
            ["inventory-manager"] =
            [
                "inventory.read", "inventory.record_movement", "inventory.adjust",
                "recipes.manage", "reports.inventory.read"
            ],
            ["delivery-coordinator"] =
            [
                "delivery.orders.read", "delivery.assign_driver", "delivery.update_status",
                "delivery.zones.manage", "delivery.fees.manage", "customers.read"
            ],
            ["auditor-read-only"] =
            [
                "reports.sales.read", "reports.cash.read", "reports.inventory.read",
                "audit.operations.read"
            ]
        };

    private readonly IModel _model;

    public RbacCatalogPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacRbacModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void PermissionHasSpecifiedColumnsPrimaryKeyAndP1SeedCatalog()
    {
        var permission = _model.FindEntityType(typeof(Permission))!;

        Assert.Equal("Permission", permission.GetTableName());
        Assert.Equal(
            nameof(Permission.PermissionKey),
            Assert.Single(permission.FindPrimaryKey()!.Properties).Name);
        AssertColumn(permission, nameof(Permission.PermissionKey), "varchar(100)", 100);
        AssertColumn(permission, nameof(Permission.ModuleCode), "varchar(40)", 40);
        AssertColumn(permission, nameof(Permission.Description), "nvarchar(300)", 300);
        Assert.Equal("bit", permission.FindProperty(nameof(Permission.IsP1))!.GetColumnType());
        Assert.Equal(false, permission.FindProperty(nameof(Permission.IsP1))!.GetDefaultValue());

        var actual = permission.GetSeedData().ToDictionary(
            seed => (string)seed[nameof(Permission.PermissionKey)]!,
            seed => new PermissionExpectation(
                (string)seed[nameof(Permission.PermissionKey)]!,
                (string)seed[nameof(Permission.ModuleCode)]!,
                (string)seed[nameof(Permission.Description)]!,
                (bool)seed[nameof(Permission.IsP1)]!));

        Assert.Equal(ExpectedPermissions.Length, actual.Count);
        Assert.Equal(
            ExpectedPermissions.Select(item => item.Key).OrderBy(key => key),
            actual.Keys.OrderBy(key => key));
        foreach (var expected in ExpectedPermissions)
        {
            Assert.Equal(expected, actual[expected.Key]);
            Assert.Matches("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$", expected.Key);
        }

        Assert.Equal(7, actual.Values.Count(permissionSeed => permissionSeed.IsP1));
        Assert.DoesNotContain(actual.Keys, key => key.Contains('*'));
    }

    [Fact]
    public void RoleTemplatesHaveSpecifiedKeysChecksDefaultsAndDeterministicSeeds()
    {
        var template = _model.FindEntityType(typeof(RoleTemplate))!;

        Assert.Equal("RoleTemplate", template.GetTableName());
        Assert.Equal(
            nameof(RoleTemplate.RoleTemplateId),
            Assert.Single(template.FindPrimaryKey()!.Properties).Name);
        AssertColumn(template, nameof(RoleTemplate.Code), "varchar(80)", 80);
        AssertColumn(template, nameof(RoleTemplate.Name), "nvarchar(120)", 120);
        AssertColumn(template, nameof(RoleTemplate.Description), "nvarchar(300)", 300, nullable: true);
        Assert.Equal("tinyint", template.FindProperty(nameof(RoleTemplate.AllowedScopeMask))!.GetColumnType());
        Assert.Equal("bit", template.FindProperty(nameof(RoleTemplate.IsReadOnly))!.GetColumnType());
        Assert.Equal(true, template.FindProperty(nameof(RoleTemplate.IsReadOnly))!.GetDefaultValue());
        AssertDateColumn(template, nameof(RoleTemplate.CreatedAtUtc));
        AssertDateColumn(template, nameof(RoleTemplate.UpdatedAtUtc));

        var codeIndex = Assert.Single(template.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_RoleTemplate_Code");
        Assert.True(codeIndex.IsUnique);
        Assert.Equal(nameof(RoleTemplate.Code), Assert.Single(codeIndex.Properties).Name);
        Assert.Contains(template.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_RoleTemplate_AllowedScopeMask"
            && constraint.Sql == "[AllowedScopeMask] BETWEEN 1 AND 15");
        Assert.Contains(template.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_RoleTemplate_IsReadOnly"
            && constraint.Sql == "[IsReadOnly] = 1");

        var actual = template.GetSeedData().ToDictionary(
            seed => (string)seed[nameof(RoleTemplate.Code)]!,
            seed => new
            {
                Id = (Guid)seed[nameof(RoleTemplate.RoleTemplateId)]!,
                Name = (string)seed[nameof(RoleTemplate.Name)]!,
                Scope = (byte)seed[nameof(RoleTemplate.AllowedScopeMask)]!,
                IsReadOnly = (bool)seed[nameof(RoleTemplate.IsReadOnly)]!
            });

        Assert.Equal(10, actual.Count);
        Assert.Equal(ExpectedTemplates.Select(item => item.Code).OrderBy(code => code), actual.Keys.OrderBy(code => code));
        foreach (var expected in ExpectedTemplates)
        {
            Assert.Equal(expected.Id, actual[expected.Code].Id);
            Assert.Equal(expected.Name, actual[expected.Code].Name);
            Assert.Equal(expected.ScopeMask, actual[expected.Code].Scope);
            Assert.True(actual[expected.Code].IsReadOnly);
        }
    }

    [Fact]
    public void TemplatePermissionHasCompositePrimaryKeyAndNoActionForeignKeys()
    {
        var grants = _model.FindEntityType(typeof(RoleTemplatePermission))!;

        Assert.Equal("RoleTemplatePermission", grants.GetTableName());
        Assert.Equal(
            new[] { nameof(RoleTemplatePermission.RoleTemplateId), nameof(RoleTemplatePermission.PermissionKey) },
            grants.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal("uniqueidentifier", grants.FindProperty(nameof(RoleTemplatePermission.RoleTemplateId))!.GetColumnType());
        AssertColumn(grants, nameof(RoleTemplatePermission.PermissionKey), "varchar(100)", 100);

        var templateForeignKey = Assert.Single(grants.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(RoleTemplate));
        Assert.Equal("FK_RoleTemplatePermission_RoleTemplate_RoleTemplateId", templateForeignKey.GetConstraintName());
        Assert.Equal(DeleteBehavior.NoAction, templateForeignKey.DeleteBehavior);
        var permissionForeignKey = Assert.Single(grants.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Permission));
        Assert.Equal("FK_RoleTemplatePermission_Permission_PermissionKey", permissionForeignKey.GetConstraintName());
        Assert.Equal(DeleteBehavior.NoAction, permissionForeignKey.DeleteBehavior);

        var templatesById = _model.FindEntityType(typeof(RoleTemplate))!.GetSeedData()
            .ToDictionary(
                seed => (Guid)seed[nameof(RoleTemplate.RoleTemplateId)]!,
                seed => (string)seed[nameof(RoleTemplate.Code)]!);
        var actualGrants = grants.GetSeedData()
            .Select(seed => (
                TemplateCode: templatesById[(Guid)seed[nameof(RoleTemplatePermission.RoleTemplateId)]!],
                PermissionKey: (string)seed[nameof(RoleTemplatePermission.PermissionKey)]!))
            .ToArray();

        Assert.Equal(109, actualGrants.Length);
        Assert.Equal(actualGrants.Length, actualGrants.Distinct().Count());
        foreach (var expected in ExpectedGrants)
        {
            var actual = actualGrants
                .Where(grant => grant.TemplateCode == expected.Key)
                .Select(grant => grant.PermissionKey)
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(expected.Value.ToHashSet(StringComparer.Ordinal).SetEquals(actual), expected.Key);
            Assert.DoesNotContain(actual, key => key.Contains('*'));
        }
    }

    private static void AssertColumn(
        IEntityType entity,
        string propertyName,
        string columnType,
        int maxLength,
        bool nullable = false)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal(columnType, property.GetColumnType());
        Assert.Equal(maxLength, property.GetMaxLength());
        Assert.Equal(nullable, property.IsNullable);
    }

    private static void AssertDateColumn(IEntityType entity, string propertyName)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal("datetime2(3)", property.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", property.GetDefaultValueSql());
    }

    private sealed record PermissionExpectation(
        string Key,
        string Module,
        string Description,
        bool IsP1 = false);

    private sealed record TemplateExpectation(
        string Code,
        string IdText,
        string Name,
        byte ScopeMask)
    {
        public Guid Id { get; } = Guid.Parse(IdText);
    }
}
