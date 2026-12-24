import { CanActivateFn, Router } from '@angular/router';
import { inject } from '@angular/core';
import { map } from 'rxjs';
import { SessionService } from './session.service';

export const authenticatedGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);

  return session.loadSession().pipe(
    map((user) => user ? true : router.createUrlTree(['/login'])),
  );
};

export const anonymousGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);

  return session.loadSession().pipe(
    map((user) => user ? router.createUrlTree(['/organizations']) : true),
  );
};
