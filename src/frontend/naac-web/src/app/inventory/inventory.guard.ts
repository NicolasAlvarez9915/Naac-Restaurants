import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export function hasInventoryAccess(grants: EffectivePermissionGrant[]) {
  return grants.some(
    ({ permissionKey, scopeType }) =>
      (scopeType === 'Organization' &&
        ['inventory.read', 'inventory.record_movement'].includes(permissionKey)) ||
      (permissionKey === 'recipes.manage' && scopeType !== 'Branch'),
  );
}

export const inventoryGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(AuthApiService);
  const selection = inject(Router).createUrlTree(['/organizations']);
  return session.loadOrganizations().pipe(
    switchMap(() => {
      const id = session.selectedOrganizationId();
      return id ? api.getEffectivePermissions(id) : of([]);
    }),
    map((grants) => hasInventoryAccess(grants) || selection),
    catchError(() => of(selection)),
  );
};
