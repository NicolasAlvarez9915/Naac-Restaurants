using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC012A_RbacCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Permission",
                columns: table => new
                {
                    PermissionKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ModuleCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    IsP1 = table.Column<bool>(type: "bit", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Permission", x => x.PermissionKey);
                });

            migrationBuilder.CreateTable(
                name: "RoleTemplate",
                columns: table => new
                {
                    RoleTemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    AllowedScopeMask = table.Column<byte>(type: "tinyint", nullable: false),
                    IsReadOnly = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleTemplate", x => x.RoleTemplateId);
                    table.CheckConstraint("CK_RoleTemplate_AllowedScopeMask", "[AllowedScopeMask] BETWEEN 1 AND 15");
                    table.CheckConstraint("CK_RoleTemplate_IsReadOnly", "[IsReadOnly] = 1");
                });

            migrationBuilder.CreateTable(
                name: "RoleTemplatePermission",
                columns: table => new
                {
                    RoleTemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermissionKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleTemplatePermission", x => new { x.RoleTemplateId, x.PermissionKey });
                    table.ForeignKey(
                        name: "FK_RoleTemplatePermission_Permission_PermissionKey",
                        column: x => x.PermissionKey,
                        principalTable: "Permission",
                        principalColumn: "PermissionKey");
                    table.ForeignKey(
                        name: "FK_RoleTemplatePermission_RoleTemplate_RoleTemplateId",
                        column: x => x.RoleTemplateId,
                        principalTable: "RoleTemplate",
                        principalColumn: "RoleTemplateId");
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "ModuleCode" },
                values: new object[,]
                {
                    { "audit.operations.read", "Consultar historial operativo dentro del ámbito.", "reports" },
                    { "branches.manage", "Crear, configurar, activar/desactivar y consultar sucursales del ámbito.", "organization" },
                    { "cash.close", "Cerrar caja cuando el efectivo contado coincide con el esperado. Una caja cerrada no puede reabrirse.", "cash" },
                    { "cash.close_with_difference", "Cerrar con diferencia; exige motivo obligatorio y auditoría.", "cash" },
                    { "cash.open", "Abrir sesión de caja y registrar base inicial.", "cash" },
                    { "cash.record_movement", "Registrar entrada/salida de efectivo autorizada con motivo.", "cash" },
                    { "catalog.availability.manage", "Cambiar disponibilidad por sucursal.", "catalog" },
                    { "catalog.prices.manage", "Modificar precios dentro del ámbito.", "catalog" },
                    { "catalog.products.manage", "Crear, editar y desactivar categorías, productos, variantes y complementos.", "catalog" },
                    { "catalog.read", "Consultar categorías y catálogo permitido.", "catalog" },
                    { "cities.manage", "Crear, editar, activar/desactivar y consultar ciudades.", "platform" },
                    { "customers.create", "Crear un perfil de cliente con su consentimiento.", "customers" },
                    { "customers.deactivate", "Desactivar un perfil conservando referencias e historial.", "customers" },
                    { "customers.read", "Consultar perfiles registrados de clientes de la organización dentro del ámbito autorizado.", "customers" },
                    { "customers.update", "Actualizar un perfil de cliente.", "customers" }
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "IsP1", "ModuleCode" },
                values: new object[,]
                {
                    { "delivery.assign_driver", "Asignar o cambiar repartidor.", true, "delivery" },
                    { "delivery.fees.manage", "Administrar tarifas de domicilio.", true, "delivery" },
                    { "delivery.orders.read", "Consultar pedidos a domicilio.", true, "delivery" },
                    { "delivery.update_status", "Actualizar estados permitidos de despacho/entrega.", true, "delivery" },
                    { "delivery.zones.manage", "Administrar zonas de cobertura.", true, "delivery" }
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "ModuleCode" },
                values: new object[,]
                {
                    { "discounts.apply", "Aplicar descuento sin límite numérico configurado, si el usuario tiene este permiso. Registrar actor e importe; el total de la venta no puede ser negativo.", "pos" },
                    { "inventory.adjust", "Ajustar existencia; exige motivo y auditoría.", "inventory" },
                    { "inventory.read", "Consultar existencias y movimientos.", "inventory" },
                    { "inventory.record_movement", "Registrar entradas, salidas o transferencias autorizadas.", "inventory" },
                    { "kitchen.mark_delivered", "Registrar entrega de productos al servicio/cliente.", "kitchen" },
                    { "kitchen.mark_ready", "Marcar línea/comanda lista.", "kitchen" },
                    { "kitchen.start", "Iniciar preparación.", "kitchen" },
                    { "kitchen.tickets.read", "Consultar comandas asignadas al ámbito/estación.", "kitchen" },
                    { "memberships.manage", "Consultar, invitar, cambiar estado y revocar membresías del ámbito.", "organization" },
                    { "orders.cancel", "Cancelar pedido completo antes de que existan líneas entregadas; exige motivo.", "orders" },
                    { "orders.cancel_unserved_lines", "Cancelar líneas no entregadas de pedido en curso; exige motivo.", "orders" },
                    { "orders.correct_delivery_error", "Corregir entrega de un producto distinto al solicitado, vinculando reposición, motivo y consumos de inventario.", "orders" },
                    { "orders.correct_paid_non_cash", "Registrar cancelación administrativa de una línea pagada con medio no cash; no emite devolución ni altera el pago original.", "orders" },
                    { "orders.create", "Crear pedidos y agregar líneas mientras el flujo lo permita.", "orders" },
                    { "orders.read", "Consultar pedidos del ámbito.", "orders" },
                    { "orders.submit", "Enviar pedido/comanda al flujo de preparación.", "orders" },
                    { "organization.settings.manage", "Consultar y modificar configuración de organización dentro del ámbito.", "organization" },
                    { "organizations.manage", "Crear, configurar, activar/suspender y consultar organizaciones.", "platform" },
                    { "payments.record", "Registrar pago válido (efectivo u otro método disponible).", "pos" },
                    { "payments.refund_cash", "Registrar devolución parcial/total de un pago original en efectivo.", "pos" }
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "IsP1", "ModuleCode" },
                values: new object[,]
                {
                    { "pickup.orders.read", "Consultar pedidos para recoger.", true, "pickup" },
                    { "pickup.update_status", "Actualizar estados de preparación/entrega en recogida.", true, "pickup" }
                });

            migrationBuilder.InsertData(
                table: "Permission",
                columns: new[] { "PermissionKey", "Description", "ModuleCode" },
                values: new object[,]
                {
                    { "platform.audit.read", "Consultar auditoría administrativa global. No implica acceso a datos operativos de clientes.", "platform" },
                    { "recipes.manage", "Crear/editar recetas y cantidades por producto.", "inventory" },
                    { "reports.cash.read", "Consultar cierres, movimientos y diferencias de caja.", "reports" },
                    { "reports.inventory.read", "Consultar informes de inventario.", "reports" },
                    { "reports.sales.read", "Consultar informes de venta.", "reports" },
                    { "restaurants.manage", "Crear, configurar, activar/desactivar y consultar restaurantes del ámbito.", "organization" },
                    { "roles.manage", "Clonar plantillas, crear/editar roles personalizados y asignar/revocar roles dentro de la autoridad del usuario.", "organization" },
                    { "sales.create", "Registrar venta y líneas confirmadas.", "pos" },
                    { "tables.close_session", "Cerrar sesión de mesa, sujeto a validación de pago y servicio.", "tables" },
                    { "tables.move_session", "Trasladar sesión/cuenta a otra mesa permitida.", "tables" },
                    { "tables.open_session", "Ocupar mesa e iniciar cuenta/sesión.", "tables" },
                    { "tables.read", "Consultar mesas y sesiones.", "tables" },
                    { "tables.request_bill", "Solicitar cuenta.", "tables" },
                    { "tables.split_bill", "Dividir cuenta de acuerdo con las reglas aprobadas.", "tables" }
                });

            migrationBuilder.InsertData(
                table: "RoleTemplate",
                columns: new[] { "RoleTemplateId", "AllowedScopeMask", "Code", "CreatedAtUtc", "Description", "IsReadOnly", "Name", "UpdatedAtUtc" },
                values: new object[,]
                {
                    { new Guid("012a0000-0000-5000-8000-000000000001"), (byte)1, "platform-admin", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Administrador de plataforma", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000002"), (byte)2, "organization-admin", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Administrador de organización", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000003"), (byte)4, "restaurant-admin", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Administrador de restaurante", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000004"), (byte)8, "branch-admin", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Administrador de sucursal", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000005"), (byte)8, "cashier", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Cajero", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000006"), (byte)8, "waiter", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Mesero", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000007"), (byte)8, "kitchen", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Cocina", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000008"), (byte)12, "inventory-manager", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Encargado de inventario", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000009"), (byte)12, "delivery-coordinator", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Coordinador de domicilios (P1)", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("012a0000-0000-5000-8000-000000000010"), (byte)14, "auditor-read-only", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc), null, true, "Auditor/consulta", new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.InsertData(
                table: "RoleTemplatePermission",
                columns: new[] { "PermissionKey", "RoleTemplateId" },
                values: new object[,]
                {
                    { "cities.manage", new Guid("012a0000-0000-5000-8000-000000000001") },
                    { "organizations.manage", new Guid("012a0000-0000-5000-8000-000000000001") },
                    { "platform.audit.read", new Guid("012a0000-0000-5000-8000-000000000001") },
                    { "audit.operations.read", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "branches.manage", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "memberships.manage", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "organization.settings.manage", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "reports.cash.read", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "reports.inventory.read", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "reports.sales.read", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "restaurants.manage", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "roles.manage", new Guid("012a0000-0000-5000-8000-000000000002") },
                    { "audit.operations.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "branches.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "cash.close_with_difference", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "catalog.availability.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "catalog.prices.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "catalog.products.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "catalog.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "customers.create", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "customers.deactivate", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "customers.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "customers.update", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "orders.correct_paid_non_cash", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "payments.refund_cash", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "reports.cash.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "reports.inventory.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "reports.sales.read", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "restaurants.manage", new Guid("012a0000-0000-5000-8000-000000000003") },
                    { "audit.operations.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "cash.close", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "cash.close_with_difference", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "cash.open", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "cash.record_movement", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "customers.create", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "customers.deactivate", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "customers.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "customers.update", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "discounts.apply", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "inventory.adjust", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "inventory.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "inventory.record_movement", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "kitchen.mark_delivered", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "kitchen.mark_ready", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "kitchen.start", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "kitchen.tickets.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.cancel", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.cancel_unserved_lines", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.correct_delivery_error", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.correct_paid_non_cash", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.create", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "orders.submit", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "payments.record", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "payments.refund_cash", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "recipes.manage", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "reports.cash.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "reports.inventory.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "reports.sales.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "sales.create", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.close_session", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.move_session", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.open_session", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.read", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.request_bill", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "tables.split_bill", new Guid("012a0000-0000-5000-8000-000000000004") },
                    { "cash.close", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "cash.open", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "cash.record_movement", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "discounts.apply", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "orders.create", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "orders.read", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "orders.submit", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "payments.record", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "sales.create", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "tables.read", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "tables.split_bill", new Guid("012a0000-0000-5000-8000-000000000005") },
                    { "kitchen.mark_delivered", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "orders.create", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "orders.read", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "orders.submit", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "tables.move_session", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "tables.open_session", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "tables.read", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "tables.request_bill", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "tables.split_bill", new Guid("012a0000-0000-5000-8000-000000000006") },
                    { "kitchen.mark_ready", new Guid("012a0000-0000-5000-8000-000000000007") },
                    { "kitchen.start", new Guid("012a0000-0000-5000-8000-000000000007") },
                    { "kitchen.tickets.read", new Guid("012a0000-0000-5000-8000-000000000007") },
                    { "inventory.adjust", new Guid("012a0000-0000-5000-8000-000000000008") },
                    { "inventory.read", new Guid("012a0000-0000-5000-8000-000000000008") },
                    { "inventory.record_movement", new Guid("012a0000-0000-5000-8000-000000000008") },
                    { "recipes.manage", new Guid("012a0000-0000-5000-8000-000000000008") },
                    { "reports.inventory.read", new Guid("012a0000-0000-5000-8000-000000000008") },
                    { "customers.read", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "delivery.assign_driver", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "delivery.fees.manage", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "delivery.orders.read", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "delivery.update_status", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "delivery.zones.manage", new Guid("012a0000-0000-5000-8000-000000000009") },
                    { "audit.operations.read", new Guid("012a0000-0000-5000-8000-000000000010") },
                    { "reports.cash.read", new Guid("012a0000-0000-5000-8000-000000000010") },
                    { "reports.inventory.read", new Guid("012a0000-0000-5000-8000-000000000010") },
                    { "reports.sales.read", new Guid("012a0000-0000-5000-8000-000000000010") }
                });

            migrationBuilder.CreateIndex(
                name: "UQ_RoleTemplate_Code",
                table: "RoleTemplate",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RoleTemplatePermission_PermissionKey",
                table: "RoleTemplatePermission",
                column: "PermissionKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RoleTemplatePermission");

            migrationBuilder.DropTable(
                name: "Permission");

            migrationBuilder.DropTable(
                name: "RoleTemplate");
        }
    }
}
