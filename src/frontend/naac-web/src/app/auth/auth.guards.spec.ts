import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, provideRouter, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { Observable, firstValueFrom, of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { SessionService } from './session.service';
import { anonymousGuard, authenticatedGuard } from './auth.guards';

describe('authentication guards', () => {
  it('redirects unauthenticated users from protected pages to login', async () => {
    const session = { loadSession: vi.fn(() => of(null)) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: SessionService, useValue: session },
      ],
    });

    const result = TestBed.runInInjectionContext(() =>
      authenticatedGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot));
    const decision = await firstValueFrom(result as Observable<boolean | UrlTree>);

    if (!(decision instanceof UrlTree)) {
      throw new Error('Expected navigation to login.');
    }
    expect(TestBed.inject(Router).serializeUrl(decision)).toBe('/login');
  });

  it('redirects authenticated users away from login to organization selection', async () => {
    const session = { loadSession: vi.fn(() => of({ userId: 'user-1' })) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: SessionService, useValue: session },
      ],
    });

    const result = TestBed.runInInjectionContext(() =>
      anonymousGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot));
    const decision = await firstValueFrom(result as Observable<boolean | UrlTree>);

    if (!(decision instanceof UrlTree)) {
      throw new Error('Expected navigation to organization selection.');
    }
    expect(TestBed.inject(Router).serializeUrl(decision)).toBe('/organizations');
  });
});
