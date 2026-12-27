import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export function hasKitchenTicketsAccess(grants: EffectivePermissionGrant[]) {
  return grants.some((grant) => grant.permissionKey === 'kitchen.tickets.read');
}

export const kitchenBoardGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(AuthApiService);
  const selection = inject(Router).createUrlTree(['/organizations']);
  return session.loadOrganizations().pipe(
    switchMap(() => {
      const organizationId = session.selectedOrganizationId();
      return organizationId ? api.getEffectivePermissions(organizationId) : of([]);
    }),
    map((grants) => hasKitchenTicketsAccess(grants) || selection),
    catchError(() => of(selection)),
  );
};
