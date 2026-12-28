import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { Observable, firstValueFrom, of } from 'rxjs';
import { beforeEach, describe, expect, it } from 'vitest';
import { SessionService } from '../auth/session.service';
import { PlatformApiService } from './platform-api.service';
import { platformGuard } from './platform.guard';

async function evaluateGuard() {
  const result = TestBed.runInInjectionContext(() =>
    platformGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
  );
  return result instanceof Observable ? firstValueFrom(result) : result;
}

describe('platformGuard', () => {
  beforeEach(() => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
  });

  it('allows global platform permission without requiring an organization', async () => {
    TestBed.configureTestingModule({
      providers: [
        { provide: SessionService, useValue: { loadSession: () => of({ userId: 'user-1' }) } },
        { provide: PlatformApiService, useValue: { effectivePermissions: () => of(['platform.audit.read']) } },
      ],
    });

    expect(await evaluateGuard()).toBe(true);
  });

  it('allows organizations.manage without cities or audit permissions', async () => {
    TestBed.configureTestingModule({
      providers: [
        { provide: SessionService, useValue: { loadSession: () => of({ userId: 'user-1' }) } },
        { provide: PlatformApiService, useValue: { effectivePermissions: () => of(['organizations.manage']) } },
      ],
    });

    expect(await evaluateGuard()).toBe(true);
  });

  it('redirects accounts without platform permissions to organization selection', async () => {
    TestBed.configureTestingModule({
      providers: [
        { provide: SessionService, useValue: { loadSession: () => of({ userId: 'user-1' }) } },
        { provide: PlatformApiService, useValue: { effectivePermissions: () => of([]) } },
      ],
    });
    const result = await evaluateGuard() as UrlTree;

    expect(TestBed.inject(Router).serializeUrl(result)).toBe('/organizations?platformAccess=denied');
  });
});
