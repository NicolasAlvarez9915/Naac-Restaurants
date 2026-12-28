import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionService } from '../auth/session.service';
import { routes } from '../app.routes';
import { PlatformApiService } from './platform-api.service';
import { PlatformInvitationAcceptanceComponent } from './platform-invitation-acceptance.component';

const invitation = {
  email: 'invited@example.test',
  displayName: 'Invited Admin',
  isValid: true,
};

const invitedUser = {
  userId: 'invited-user',
  email: 'invited@example.test',
  displayName: 'Invited Admin',
};

function createApi(overrides: Record<string, unknown> = {}) {
  return {
    adminInvitation: vi.fn(() => of(invitation)),
    acceptAdminInvitation: vi.fn(() => of(undefined)),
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
  token = 'invite-token',
) {
  TestBed.configureTestingModule({
    imports: [PlatformInvitationAcceptanceComponent],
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
  const fixture = TestBed.createComponent(PlatformInvitationAcceptanceComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

describe('PlatformInvitationAcceptanceComponent', () => {
  beforeEach(() => TestBed.resetTestingModule());

  it('lets an anonymous invitee choose account creation and verifies both passwords', async () => {
    const session = createSession({
      loadSession: vi.fn()
        .mockReturnValueOnce(of(null))
        .mockReturnValueOnce(of(invitedUser)),
    });
    const api = createApi();
    const fixture = await createPage(api, session);
    const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const host = fixture.nativeElement as HTMLElement;

    expect(api.adminInvitation).toHaveBeenCalledWith('invite-token');
    expect(component.state()).toBe('choose-account');
    expect(host.textContent).toContain('invited@example.test');
    expect(host.querySelector('input[type="password"]')).toBeNull();

    component.startNewAccount();
    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'DifferentPassword-1!',
    });
    component.acceptNewAccount();
    expect(component.passwordMismatch()).toBe(true);
    expect(api.acceptAdminInvitation).not.toHaveBeenCalled();

    component.passwordForm.setValue({
      password: 'NaacExample-1!',
      passwordConfirmation: 'NaacExample-1!',
    });
    component.acceptNewAccount();

    expect(api.acceptAdminInvitation).toHaveBeenCalledWith(
      'invite-token',
      { password: 'NaacExample-1!' },
    );
    expect(component.state()).toBe('success');
    expect(component.message()).toContain('Ya tienes acceso');
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({
      queryParams: { token: null },
      replaceUrl: true,
    }));
  });

  it('accepts for a matching signed-in identity without asking for or sending a password', async () => {
    const api = createApi();
    const session = createSession({ loadSession: vi.fn(() => of(invitedUser)) });
    const fixture = await createPage(api, session);
    const component = fixture.componentInstance;

    expect(component.state()).toBe('existing-account');
    expect((fixture.nativeElement as HTMLElement).querySelector('input[type="password"]')).toBeNull();
    component.acceptExistingAccount();

    expect(api.acceptAdminInvitation).toHaveBeenCalledWith(
      'invite-token',
      { password: null },
    );
    expect(component.state()).toBe('success');
  });

  it('requires an existing mismatched session to switch accounts and reopen the link', async () => {
    const session = createSession({
      loadSession: vi.fn(() => of({
        ...invitedUser,
        email: 'other@example.test',
      })),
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

  it('clears password input and instructs existing users after an unauthorized acceptance', async () => {
    const api = createApi({
      acceptAdminInvitation: vi.fn(() => throwError(() =>
        new HttpErrorResponse({ status: 403 }))),
    });
    const fixture = await createPage(api, createSession());
    const component = fixture.componentInstance;
    component.startNewAccount();
    component.passwordForm.setValue({
      password: 'AttemptedPassword1!',
      passwordConfirmation: 'AttemptedPassword1!',
    });
    component.acceptNewAccount();

    expect(component.state()).toBe('invalid');
    expect(component.passwordForm.getRawValue()).toEqual({
      password: '',
      passwordConfirmation: '',
    });
    expect(component.message()).toContain('no se cambió ninguna contraseña');
  });

  it('does not request session details for an invalid or resolved token', async () => {
    const api = createApi({
      adminInvitation: vi.fn(() => of({ ...invitation, isValid: false })),
    });
    const session = createSession();
    const fixture = await createPage(api, session);

    expect(fixture.componentInstance.state()).toBe('invalid');
    expect(session.loadSession).not.toHaveBeenCalled();
  });

  it('registers the acceptance screen as a public route', () => {
    const acceptanceRoute = routes.find((route) =>
      route.path === 'platform/accept-invitation');

    expect(acceptanceRoute).toBeDefined();
    expect(acceptanceRoute?.canActivate).toBeUndefined();
  });
});
