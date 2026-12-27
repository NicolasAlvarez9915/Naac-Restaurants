import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export const CASH_PERMISSIONS = [
  'cash.open',
  'cash.record_movement',
  'cash.close',
  'cash.close_with_difference',
] as const;

export function hasCashAccess(grants: EffectivePermissionGrant[]) {
  return grants.some(({ permissionKey }) =>
    CASH_PERMISSIONS.some((permission) => permissionKey === permission),
  );
}

export const cashGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(AuthApiService);
  const selection = inject(Router).createUrlTree(['/organizations']);
  return session.loadOrganizations().pipe(
    switchMap(() => {
      const organizationId = session.selectedOrganizationId();
      return organizationId ? api.getEffectivePermissions(organizationId) : of([]);
    }),
    map((grants) => hasCashAccess(grants) || selection),
    catchError(() => of(selection)),
  );
};
