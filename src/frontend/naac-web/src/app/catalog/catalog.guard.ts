import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export function hasCatalogAccess(grants: EffectivePermissionGrant[]) {
  return grants.some(
    (g) =>
      (g.permissionKey === 'catalog.products.manage' && g.scopeType !== 'Branch') ||
      ['catalog.read', 'catalog.prices.manage', 'catalog.availability.manage'].includes(
        g.permissionKey,
      ),
  );
}

export const catalogGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const selection = inject(Router).createUrlTree(['/organizations']);
  const api = inject(AuthApiService);
  return session.loadOrganizations().pipe(
    switchMap(() => {
      const id = session.selectedOrganizationId();
      return id ? api.getEffectivePermissions(id) : of([]);
    }),
    map((grants) => hasCatalogAccess(grants) || selection),
    catchError(() => of(selection)),
  );
};
