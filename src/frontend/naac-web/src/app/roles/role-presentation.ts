import { HttpErrorResponse } from '@angular/common/http';
import { RoleAdminPermission, RoleScopeType } from './roles-api.service';

export interface RoleScope {
  type: RoleScopeType;
  mask: number;
  label: string;
}

export interface PermissionGroup {
  moduleCode: string;
  label: string;
  permissions: RoleAdminPermission[];
}

export const ROLE_SCOPES: readonly RoleScope[] = [
  { type: 'Organization', mask: 2, label: 'Organización' },
  { type: 'Restaurant', mask: 4, label: 'Restaurante' },
  { type: 'Branch', mask: 8, label: 'Sucursal' },
];

const MODULE_LABELS: Readonly<Record<string, string>> = {
  organization: 'Organización',
  catalog: 'Catálogo',
  orders: 'Pedidos',
  kitchen: 'Cocina',
  tables: 'Mesas',
  pos: 'Ventas y pagos',
  cash: 'Caja',
  inventory: 'Inventario',
  reports: 'Informes y auditoría',
  customers: 'Clientes',
  delivery: 'Domicilios',
  pickup: 'Recogida',
};

export function scopesFromMask(mask: number): RoleScope[] {
  return ROLE_SCOPES.filter((scope) => (mask & scope.mask) !== 0);
}

export function describeScopes(mask: number): string {
  return scopesFromMask(mask)
    .map((scope) => scope.label)
    .join(', ');
}

export function groupPermissions(permissions: readonly RoleAdminPermission[]): PermissionGroup[] {
  const groups = new Map<string, PermissionGroup>();
  for (const permission of permissions) {
    const { moduleCode } = permission;
    const group = groups.get(moduleCode) ?? {
      moduleCode,
      label: MODULE_LABELS[moduleCode] ?? moduleCode,
      permissions: [],
    };
    group.permissions.push(permission);
    groups.set(moduleCode, group);
  }
  return [...groups.values()].sort((a, b) => a.label.localeCompare(b.label, 'es'));
}

export function roleErrorMessage(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    return 'No se pudo completar la operación. Inténtalo nuevamente.';
  }

  switch (error.status) {
    case 400:
      return 'No se aceptaron los datos enviados. Revísalos e inténtalo nuevamente.';
    case 401:
      return 'Tu sesión terminó. Inicia sesión nuevamente.';
    case 403:
      return 'No tienes permiso para realizar esta acción en la organización.';
    case 404:
      return 'El rol, la persona o el recurso ya no está disponible. Actualiza los datos.';
    case 409:
      // Conflict bodies are user-facing domain messages written in Spanish by the API.
      return typeof error.error?.error === 'string'
        ? error.error.error
        : 'El cambio entra en conflicto con la configuración actual. Revisa los datos.';
    default:
      return 'No se pudo completar la operación. Inténtalo nuevamente.';
  }
}
