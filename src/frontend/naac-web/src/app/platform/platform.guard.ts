import { HttpErrorResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { PlatformApiService } from './platform-api.service';

export const CITIES_MANAGE_PERMISSION = 'cities.manage';
export const PLATFORM_AUDIT_READ_PERMISSION = 'platform.audit.read';
export const ORGANIZATIONS_MANAGE_PERMISSION = 'organizations.manage';

export const platformGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const api = inject(PlatformApiService);
  const router = inject(Router);
  const login = router.createUrlTree(['/login']);
  const denied = router.createUrlTree(['/organizations'], {
    queryParams: { platformAccess: 'denied' },
  });
  const unavailable = router.createUrlTree(['/organizations'], {
    queryParams: { platformAccess: 'unavailable' },
  });

  return session.loadSession().pipe(
    switchMap((user) => {
      if (!user) return of(login);

      return api.effectivePermissions().pipe(
        map((permissions) =>
          permissions.some((permission) =>
            permission === CITIES_MANAGE_PERMISSION
            || permission === PLATFORM_AUDIT_READ_PERMISSION
            || permission === ORGANIZATIONS_MANAGE_PERMISSION)
            ? true
            : denied,
        ),
        catchError((error: unknown) =>
          of(error instanceof HttpErrorResponse && error.status === 401 ? login : unavailable),
        ),
      );
    }),
    catchError((error: unknown) =>
      of(error instanceof HttpErrorResponse && error.status === 401 ? login : unavailable),
    ),
  );
};
