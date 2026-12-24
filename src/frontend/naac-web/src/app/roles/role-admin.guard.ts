import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { SessionService } from '../auth/session.service';

export const ROLES_MANAGE_PERMISSION = 'roles.manage';

// Angular runs sibling guards concurrently, so this guard validates the session itself.
export const roleAdminGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);

  return session.loadSession().pipe(
    switchMap((user) =>
      user
        ? session.loadOrganizations().pipe(
            switchMap(() => session.hasOrganizationPermission(ROLES_MANAGE_PERMISSION)),
            map((allowed) => allowed || router.createUrlTree(['/organizations'])),
          )
        : of(router.createUrlTree(['/login'])),
    ),
    catchError(() => of(router.createUrlTree(['/organizations']))),
  );
};
