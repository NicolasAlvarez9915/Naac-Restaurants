import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService, AuthenticatedSession } from './auth-api.service';
import { OrganizationRegistrationComponent } from './organization-registration.component';
import { SessionService } from './session.service';

const registeredUser: AuthenticatedSession = {
  userId: 'owner-1',
  email: 'owner@example.test',
  displayName: 'Owner',
};

describe('OrganizationRegistrationComponent', () => {
  let api: { createOrganizationRegistration: ReturnType<typeof vi.fn> };
  let currentUser: ReturnType<typeof signal<AuthenticatedSession | null>>;
  let session: { currentUser: typeof currentUser; loadSession: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    TestBed.resetTestingModule();
    api = { createOrganizationRegistration: vi.fn() };
    currentUser = signal<AuthenticatedSession | null>(null);
    session = {
      currentUser,
      loadSession: vi.fn(() => of(currentUser())),
    };
  });

  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  async function createPage() {
    TestBed.configureTestingModule({
      imports: [OrganizationRegistrationComponent],
      providers: [
        provideRouter([{ path: 'organizations', component: OrganizationRegistrationComponent }]),
        { provide: AuthApiService, useValue: api },
        { provide: SessionService, useValue: session },
      ],
    });
    const fixture = TestBed.createComponent(OrganizationRegistrationComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  function fillAnonymousForm(component: OrganizationRegistrationComponent): void {
    component.form.setValue({
      identity: {
        email: ' owner@example.test ',
        displayName: ' Owner ',
        password: 'NaacExample-1!',
        passwordConfirmation: 'NaacExample-1!',
      },
      organization: {
        legalName: ' Owner Foods ',
        commercialName: ' ',
        taxIdentifier: ' 900500100 ',
        timeZoneId: ' America/Bogota ',
      },
    });
  }

  it('validates identity, matching passwords, and organization fields before sending', async () => {
    const fixture = await createPage();
    const component = fixture.componentInstance;

    component.submit();

    expect(api.createOrganizationRegistration).not.toHaveBeenCalled();
    expect(component.form.controls.identity.controls.email.touched).toBe(true);

    fillAnonymousForm(component);
    component.form.controls.identity.controls.passwordConfirmation.setValue('Different-1!');
    component.submit();

    expect(component.form.controls.identity.hasError('passwordMismatch')).toBe(true);
    expect(api.createOrganizationRegistration).not.toHaveBeenCalled();

    component.form.controls.identity.controls.password.setValue('weakpassword');
    component.form.controls.identity.controls.passwordConfirmation.setValue('weakpassword');
    expect(component.form.controls.identity.controls.password.invalid).toBe(true);
    component.submit();
    expect(api.createOrganizationRegistration).not.toHaveBeenCalled();
  });

  it('sends a single direct-registration payload and navigates after session confirmation', async () => {
    session.loadSession
      .mockReturnValueOnce(of(null))
      .mockReturnValueOnce(of(registeredUser));
    api.createOrganizationRegistration.mockReturnValue(of({
      organizationId: 'org-1',
      legalName: 'Owner Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    }));
    const localSet = vi.spyOn(localStorage, 'setItem');
    const localGet = vi.spyOn(localStorage, 'getItem');
    const sessionSet = vi.spyOn(sessionStorage, 'setItem');
    const sessionGet = vi.spyOn(sessionStorage, 'getItem');
    const fixture = await createPage();
    const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    fillAnonymousForm(component);

    expect(component.checkingSession()).toBe(false);
    expect(component.sessionError()).toBeNull();
    expect(component.form.controls.organization.valid).toBe(true);
    component.submit();

    expect(api.createOrganizationRegistration).toHaveBeenCalledWith({
      email: 'owner@example.test',
      displayName: 'Owner',
      password: 'NaacExample-1!',
      legalName: 'Owner Foods',
      commercialName: null,
      taxIdentifier: '900500100',
      timeZoneId: 'America/Bogota',
    });
    expect(component.form.controls.identity.controls.password.value).toBe('');
    expect(component.form.controls.identity.controls.passwordConfirmation.value).toBe('');
    expect(session.loadSession).toHaveBeenCalledTimes(2);
    expect(navigate).toHaveBeenCalledWith('/organizations');
    expect(localSet).not.toHaveBeenCalled();
    expect(localGet).not.toHaveBeenCalled();
    expect(sessionSet).not.toHaveBeenCalled();
    expect(sessionGet).not.toHaveBeenCalled();
  });

  it('uses the existing session identity and sends null identity fields', async () => {
    currentUser.set(registeredUser);
    api.createOrganizationRegistration.mockReturnValue(of({
      organizationId: 'org-2',
      legalName: 'Second Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    }));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    const host = fixture.nativeElement as HTMLElement;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    expect(host.textContent).toContain('Owner (owner@example.test)');
    expect(host.querySelector('input[type="email"]')).toBeNull();
    expect(host.querySelector('input[type="password"]')).toBeNull();

    component.form.controls.organization.setValue({
      legalName: 'Second Foods',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });
    component.submit();

    expect(api.createOrganizationRegistration).toHaveBeenCalledWith({
      email: null,
      displayName: null,
      password: null,
      legalName: 'Second Foods',
      commercialName: null,
      taxIdentifier: null,
      timeZoneId: 'America/Bogota',
    });
    expect(navigate).toHaveBeenCalledWith('/organizations');
  });

  it.each([
    [400, 'No se pudo completar el registro con esas credenciales'],
    [401, 'No se pudo completar el registro con esas credenciales'],
    [403, 'No se pudo completar el registro. Inténtalo nuevamente.'],
    [409, 'No se pudo completar el registro. Inténtalo nuevamente.'],
    [429, 'límite de solicitudes'],
  ])('shows a safe message for API status %i', async (status, message) => {
    api.createOrganizationRegistration.mockReturnValue(throwError(() =>
      new HttpErrorResponse({ status })));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    fillAnonymousForm(component);

    component.submit();

    expect(component.submitting()).toBe(false);
    expect(component.message()).toContain(message);
    expect(component.message()).not.toContain('owner@example.test');
    expect(component.message()).not.toContain('cuenta ya existe');
  });

  it('asks an authenticated user to sign in again when the session expired', async () => {
    currentUser.set(registeredUser);
    api.createOrganizationRegistration.mockReturnValue(throwError(() =>
      new HttpErrorResponse({ status: 401 })));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    component.form.controls.organization.setValue({
      legalName: 'Owner Foods',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });

    component.submit();

    expect(component.message()).toContain('Tu sesión ya no está disponible');
  });

  it('does not send a registration when session detection fails', async () => {
    session.loadSession.mockReturnValue(throwError(() =>
      new HttpErrorResponse({ status: 500 })));
    const fixture = await createPage();

    expect(fixture.componentInstance.sessionError()).toContain('No se pudo comprobar la sesión');
    expect(api.createOrganizationRegistration).not.toHaveBeenCalled();
  });

  it('does not allow a second submit while the create request is pending', async () => {
    const response = new Subject<{
      organizationId: string;
      legalName: string;
      commercialName: string | null;
      timeZoneId: string;
    }>();
    api.createOrganizationRegistration.mockReturnValue(response);
    session.loadSession
      .mockReturnValueOnce(of(null))
      .mockReturnValueOnce(of(registeredUser));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    fillAnonymousForm(component);

    component.submit();
    component.submit();

    expect(component.submitting()).toBe(true);
    expect(api.createOrganizationRegistration).toHaveBeenCalledOnce();
    response.next({
      organizationId: 'org-3',
      legalName: 'Owner Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    });
    response.complete();
  });

  it('reports a session confirmation failure only after creation succeeds', async () => {
    api.createOrganizationRegistration.mockReturnValue(of({
      organizationId: 'org-4',
      legalName: 'Owner Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    }));
    session.loadSession
      .mockReturnValueOnce(of(null))
      .mockReturnValueOnce(of(null));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    fillAnonymousForm(component);

    component.submit();

    expect(component.submitted()).toBe(true);
    expect(component.message()).toContain('La organización fue creada');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('reports a failed session request after the organization was created', async () => {
    api.createOrganizationRegistration.mockReturnValue(of({
      organizationId: 'org-5',
      legalName: 'Owner Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    }));
    session.loadSession
      .mockReturnValueOnce(of(null))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    fillAnonymousForm(component);

    component.submit();

    expect(component.submitted()).toBe(true);
    expect(component.message()).toContain('La organización fue creada');
  });
});
