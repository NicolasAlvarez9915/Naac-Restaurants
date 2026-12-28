import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionService } from '../auth/session.service';
import { routes } from '../app.routes';
import { PlatformApiService } from './platform-api.service';
import { OrganizationOwnerInvitationAcceptanceComponent } from './organization-owner-invitation-acceptance.component';

const invitation = {
  email: 'owner@example.test',
  displayName: 'Organization Owner',
  isValid: true,
};

const invitedUser = {
  userId: 'owner-user',
  email: 'owner@example.test',
  displayName: 'Organization Owner',
};

function createApi(overrides: Record<string, unknown> = {}) {
  return {
    ownerInvitation: vi.fn(() => of(invitation)),
    acceptOwnerInvitation: vi.fn(() => of(undefined)),
    ...overrides,
  };
}

function createSession(overrides: Record<string, unknown> = {}) {
  return {
    loadSession: vi.fn(() => of(null)),
    logout: vi.fn(() => of(undefined)),
    ...overrides,
  };
}

async function createPage(
  api: ReturnType<typeof createApi>,
  session: ReturnType<typeof createSession>,
  token = 'owner-invite-token',
) {
  TestBed.configureTestingModule({
    imports: [OrganizationOwnerInvitationAcceptanceComponent],
    providers: [
      provideRouter([]),
      {
        provide: ActivatedRoute,
        useValue: { snapshot: { queryParamMap: convertToParamMap({ token }) } },
      },
      { provide: PlatformApiService, useValue: api },
      { provide: SessionService, useValue: session },
    ],
  });
  const fixture = TestBed.createComponent(OrganizationOwnerInvitationAcceptanceComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

describe('OrganizationOwnerInvitationAcceptanceComponent', () => {
  beforeEach(() => TestBed.resetTestingModule());
  afterEach(() => vi.restoreAllMocks());

  it('lets a new invitee configure and confirm a password, then verifies session before navigating', async () => {
    const session = createSession({
      loadSession: vi.fn()
        .mockReturnValueOnce(of(null))
        .mockReturnValueOnce(of(invitedUser)),
    });
    const api = createApi();
    const fixture = await createPage(api, session);
    const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const host = fixture.nativeElement as HTMLElement;

    expect(api.ownerInvitation).toHaveBeenCalledWith('owner-invite-token');
    expect(component.state()).toBe('choose-account');
    expect(host.textContent).toContain('owner@example.test');
    expect(host.querySelector('input[type="password"]')).toBeNull();

    component.startNewAccount();
    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'DifferentPassword-1!',
    });
    component.acceptNewAccount();
    expect(component.passwordMismatch()).toBe(true);
    expect(api.acceptOwnerInvitation).not.toHaveBeenCalled();

    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'NaacExample-1!',
    });
    component.acceptNewAccount();

    expect(api.acceptOwnerInvitation).toHaveBeenCalledWith(
      'owner-invite-token',
      { password: 'NaacExample-1!' },
    );
    expect(session.loadSession).toHaveBeenCalledTimes(2);
    expect(navigate).toHaveBeenCalledWith('/organizations', { replaceUrl: true });
  });

  it('accepts for an existing matching identity without sending a password', async () => {
    const api = createApi();
    const session = createSession({
      loadSession: vi.fn(() => of(invitedUser)),
    });
    const fixture = await createPage(api, session);
    const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    expect(component.state()).toBe('existing-account');
    expect((fixture.nativeElement as HTMLElement).querySelector('input[type="password"]')).toBeNull();
    component.acceptExistingAccount();

    expect(api.acceptOwnerInvitation).toHaveBeenCalledWith(
      'owner-invite-token',
      { password: null },
    );
    expect(session.loadSession).toHaveBeenCalledTimes(2);
    expect(navigate).toHaveBeenCalledWith('/organizations', { replaceUrl: true });
  });

  it('does not replace a different session and offers logout before reopening the link', async () => {
    const session = createSession({
      loadSession: vi.fn(() => of({ ...invitedUser, email: 'other@example.test' })),
    });
    const fixture = await createPage(createApi(), session);
    const component = fixture.componentInstance;

    expect(component.state()).toBe('session-mismatch');
    expect((fixture.nativeElement as HTMLElement).textContent)
      .toContain('vuelve a abrir el enlace');
    component.logoutAndContinue();
    expect(session.logout).toHaveBeenCalledOnce();
    expect(component.state()).toBe('choose-account');
  });

  it('requires an existing account to sign in when account creation is rejected', async () => {
    const api = createApi({
      acceptOwnerInvitation: vi.fn(() => throwError(() =>
        new HttpErrorResponse({ status: 403 }))),
    });
    const fixture = await createPage(api, createSession());
    const component = fixture.componentInstance;
    component.startNewAccount();
    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'NaacExample-1!',
    });
    component.acceptNewAccount();

    expect(component.state()).toBe('choose-account');
    expect(component.accountMustSignIn()).toBe(true);
    expect(component.passwordForm.getRawValue()).toEqual({
      password: '',
      passwordConfirmation: '',
    });
    expect(component.message()).toContain('Ya existe una cuenta');
  });

  it('handles an unauthenticated acceptance response without retaining password input', async () => {
    const api = createApi({
      acceptOwnerInvitation: vi.fn(() => throwError(() =>
        new HttpErrorResponse({ status: 401 }))),
    });
    const fixture = await createPage(api, createSession());
    const component = fixture.componentInstance;
    component.startNewAccount();
    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'NaacExample-1!',
    });
    component.acceptNewAccount();

    expect(component.state()).toBe('choose-account');
    expect(component.accountMustSignIn()).toBe(true);
    expect(component.passwordForm.getRawValue()).toEqual({
      password: '',
      passwordConfirmation: '',
    });
    expect(component.message()).toContain('Inicia sesión');
  });

  it('handles invalid and consumed invitations without exposing token details', async () => {
    const invalidApi = createApi({
      ownerInvitation: vi.fn(() => of({ ...invitation, isValid: false })),
    });
    const invalidSession = createSession();
    const invalidFixture = await createPage(invalidApi, invalidSession);
    expect(invalidFixture.componentInstance.state()).toBe('invalid');
    expect(invalidSession.loadSession).not.toHaveBeenCalled();

    TestBed.resetTestingModule();
    const usedApi = createApi({
      acceptOwnerInvitation: vi.fn(() => throwError(() =>
        new HttpErrorResponse({ status: 409 }))),
    });
    const usedFixture = await createPage(usedApi, createSession());
    const usedComponent = usedFixture.componentInstance;
    usedComponent.startNewAccount();
    usedComponent.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'NaacExample-1!',
    });
    usedComponent.acceptNewAccount();
    expect(usedComponent.state()).toBe('invalid');
    expect(usedComponent.message()).toContain('ya se utilizó');
    expect(usedComponent.message()).not.toContain('owner-invite-token');
  });

  it('registers the owner acceptance page as a public route', () => {
    const acceptanceRoute = routes.find((route) =>
      route.path === 'platform/accept-organization-owner-invitation');

    expect(acceptanceRoute).toBeDefined();
    expect(acceptanceRoute?.canActivate).toBeUndefined();
  });
});
