import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom, of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService, AuthenticatedSession, OrganizationSummary } from './auth-api.service';
import { SessionService } from './session.service';

describe('SessionService', () => {
  const user: AuthenticatedSession = {
    userId: 'user-1',
    email: 'user@example.test',
    displayName: 'Test User',
  };
  const api = {
    clearAntiforgeryToken: vi.fn(),
    createInitialOrganization: vi.fn(),
    getOrganizations: vi.fn(),
    getSession: vi.fn(),
    login: vi.fn(),
    logout: vi.fn(),
    refreshAntiforgeryToken: vi.fn(),
  };
  let session: SessionService;

  beforeEach(() => {
    sessionStorage.clear();
    vi.resetAllMocks();
    TestBed.configureTestingModule({
      providers: [
        SessionService,
        { provide: AuthApiService, useValue: api },
      ],
    });
    session = TestBed.inject(SessionService);
  });

  it('clears local session state only when the API reports unauthorized', async () => {
    session.currentUser.set(user);
    session.organizations.set([{ organizationId: 'org-1', legalName: 'Org', commercialName: null }]);
    api.getSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));

    expect(await firstValueFrom(session.loadSession())).toBeNull();
    expect(session.currentUser()).toBeNull();
    expect(session.organizations()).toEqual([]);
  });

  it('refreshes antiforgery state before and after login before loading the session', async () => {
    api.refreshAntiforgeryToken.mockReturnValue(of(undefined));
    api.login.mockReturnValue(of(undefined));
    api.getSession.mockReturnValue(of(user));

    expect(await firstValueFrom(session.login({ email: user.email, password: 'synthetic' }))).toEqual(user);
    expect(api.refreshAntiforgeryToken).toHaveBeenCalledTimes(2);
    expect(api.login).toHaveBeenCalledOnce();
    expect(api.getSession).toHaveBeenCalledOnce();
    expect(session.currentUser()).toEqual(user);
  });

  it('creates the first organization with antiforgery refreshes and initializes the owner session', async () => {
    api.refreshAntiforgeryToken.mockReturnValue(of(undefined));
    api.createInitialOrganization.mockReturnValue(of({ organizationId: 'org-1' }));
    api.getSession.mockReturnValue(of(user));

    const result = await firstValueFrom(session.createInitialOrganization({
      email: user.email,
      displayName: user.displayName,
      password: 'NaacTest-password1!',
      legalName: 'First organization',
      commercialName: null,
    }));

    expect(result).toEqual({ organizationId: 'org-1' });
    expect(api.refreshAntiforgeryToken).toHaveBeenCalledTimes(2);
    expect(api.createInitialOrganization).toHaveBeenCalledOnce();
    expect(api.getSession).toHaveBeenCalledOnce();
    expect(session.currentUser()).toEqual(user);
  });

  it('reconciles saved organization selection against the active API list', async () => {
    const organizations: OrganizationSummary[] = [
      { organizationId: 'org-1', legalName: 'First', commercialName: null },
      { organizationId: 'org-2', legalName: 'Second', commercialName: null },
    ];
    api.getOrganizations.mockReturnValue(of(organizations));
    sessionStorage.setItem('naac.selectedOrganizationId', 'revoked-org');

    await firstValueFrom(session.loadOrganizations());

    expect(session.selectedOrganizationId()).toBeNull();
    expect(sessionStorage.getItem('naac.selectedOrganizationId')).toBeNull();
    expect(session.selectOrganization('revoked-org')).toBe(false);
    expect(session.selectOrganization('org-2')).toBe(true);
    expect(session.selectedOrganizationId()).toBe('org-2');
  });

  it('automatically selects the only organization returned by the API', async () => {
    api.getOrganizations.mockReturnValue(of([
      { organizationId: 'org-1', legalName: 'Only Org', commercialName: null },
    ]));

    await firstValueFrom(session.loadOrganizations());

    expect(session.selectedOrganizationId()).toBe('org-1');
    expect(sessionStorage.getItem('naac.selectedOrganizationId')).toBe('org-1');
  });
});
