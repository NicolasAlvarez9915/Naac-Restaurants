import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';

export function managementAccess(grants: EffectivePermissionGrant[]) {
  const settings = grants.some(
    (g) => g.permissionKey === 'organization.settings.manage' && g.scopeType === 'Organization',
  );
  const restaurants = grants.some(
    (g) => g.permissionKey === 'restaurants.manage' && g.scopeType !== 'Branch',
  );
  const createRestaurant = grants.some(
    (g) => g.permissionKey === 'restaurants.manage' && g.scopeType === 'Organization',
  );
  const branches = grants.some((g) => g.permissionKey === 'branches.manage');
  const createBranch = grants.some(
    (g) => g.permissionKey === 'branches.manage' && g.scopeType !== 'Branch',
  );
  return {
    settings,
    restaurants,
    createRestaurant,
    branches,
    createBranch,
    allowed: settings || restaurants || branches,
  };
}

export const managementGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(AuthApiService);
  const router = inject(Router);
  const selection = router.createUrlTree(['/organizations']);

  return session.loadSession().pipe(
    switchMap((user) => {
      if (!user) return of(router.createUrlTree(['/login']));
      return session.loadOrganizations().pipe(
        switchMap(() => {
          const id = session.selectedOrganizationId();
          return id ? api.getEffectivePermissions(id) : of([]);
        }),
        map((grants) => managementAccess(grants).allowed || selection),
      );
    }),
    catchError(() => of(selection)),
  );
};
