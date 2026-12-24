import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import {
  ActivatedRouteSnapshot,
  Router,
  RouterStateSnapshot,
  UrlTree,
  provideRouter,
} from '@angular/router';
import { Observable, firstValueFrom, of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService } from '../auth/auth-api.service';
import { roleAdminGuard } from './role-admin.guard';

describe('roleAdminGuard', () => {
  const api = {
    getEffectivePermissions: vi.fn(),
    getOrganizations: vi.fn(),
    getSession: vi.fn(),
  };

  beforeEach(() => {
    sessionStorage.clear();
    vi.resetAllMocks();
    api.getSession.mockReturnValue(of({ userId: 'user-1', email: 'a@b.test', displayName: 'A' }));
    api.getOrganizations.mockReturnValue(
      of([
        { organizationId: 'org-1', legalName: 'First', commercialName: null },
        { organizationId: 'org-2', legalName: 'Second', commercialName: null },
      ]),
    );
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
  });

  async function runGuard(): Promise<true | string> {
    const result = TestBed.runInInjectionContext(() =>
      roleAdminGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
    );
    const decision = await firstValueFrom(result as Observable<boolean | UrlTree>);
    return decision instanceof UrlTree
      ? TestBed.inject(Router).serializeUrl(decision)
      : (decision as true);
  }

  it('redirects anonymous users to login without requesting organizations', async () => {
    api.getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));

    expect(await runGuard()).toBe('/login');
    expect(api.getOrganizations).not.toHaveBeenCalled();
  });

  it('ignores a stored organization that the API no longer returns', async () => {
    sessionStorage.setItem('naac.selectedOrganizationId', 'revoked-org');

    expect(await runGuard()).toBe('/organizations');
    expect(api.getEffectivePermissions).not.toHaveBeenCalled();
  });

  it('allows only roles.manage granted over the whole organization', async () => {
    sessionStorage.setItem('naac.selectedOrganizationId', 'org-2');
    const grant = { permissionKey: 'roles.manage', scopeType: 'Restaurant', resourceId: 'r-1' };
    api.getEffectivePermissions.mockReturnValue(of([grant]));
    expect(await runGuard()).toBe('/organizations');

    api.getEffectivePermissions.mockReturnValue(
      of([{ ...grant, scopeType: 'Organization', resourceId: 'org-2' }]),
    );
    expect(await runGuard()).toBe(true);
    expect(api.getEffectivePermissions).toHaveBeenLastCalledWith('org-2');
  });

  it.each([403, 500])('denies access when the permission query fails with %i', async (status) => {
    sessionStorage.setItem('naac.selectedOrganizationId', 'org-1');
    api.getEffectivePermissions.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status })),
    );

    expect(await runGuard()).toBe('/organizations');
  });
});
