import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export function hasOrdersAccess(grants: EffectivePermissionGrant[]) {
  return grants.some(
    ({ permissionKey }) => permissionKey === 'orders.read' || permissionKey === 'orders.create',
  );
}

export const ordersGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(AuthApiService);
  const selection = inject(Router).createUrlTree(['/organizations']);
  return session.loadOrganizations().pipe(
    switchMap(() => {
      const organizationId = session.selectedOrganizationId();
      return organizationId ? api.getEffectivePermissions(organizationId) : of([]);
    }),
    map((grants) => hasOrdersAccess(grants) || selection),
    catchError(() => of(selection)),
  );
};
