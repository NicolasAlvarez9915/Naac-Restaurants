import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { routes } from '../app.routes';
import { AuthApiService } from './auth-api.service';
import { SessionService } from './session.service';
import { LoginPageComponent } from './login-page.component';

describe('LoginPageComponent', () => {
  const session = { login: vi.fn() };
  const api = { initialSetupStatus: vi.fn() };

  beforeEach(() => {
    vi.resetAllMocks();
  });

  async function createPage(status = of({ required: false })) {
    api.initialSetupStatus.mockReturnValue(status);
    await TestBed.configureTestingModule({
      imports: [LoginPageComponent],
      providers: [
        provideRouter([]),
        { provide: SessionService, useValue: session },
        { provide: AuthApiService, useValue: api },
      ],
    }).compileComponents();
    const fixture = TestBed.createComponent(LoginPageComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('shows a generic authentication error for rejected credentials', async () => {
    session.login.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    const fixture = await createPage();
    const component = fixture.componentInstance;
    component.form.setValue({ email: 'user@example.test', password: 'invalid' });

    component.submit();

    expect(component.errorMessage()).toBe('Correo o contraseña inválidos.');
    expect(component.submitting()).toBe(false);
  });

  it('does not send invalid form data', async () => {
    const fixture = await createPage();
    const component = fixture.componentInstance;

    component.submit();

    expect(session.login).not.toHaveBeenCalled();
    expect(component.form.controls.email.touched).toBe(true);
  });

  it('keeps the public organization registration link', async () => {
    const fixture = await createPage();
    const link = (fixture.nativeElement as HTMLElement)
      .querySelector('a[routerLink="/organization-registration"]');

    expect(link?.textContent?.trim()).toBe('Registrar mi organización');
    expect(routes.find((route) => route.path === 'organization-registration')?.canActivate)
      .toBeUndefined();
  });

  it('shows initial setup only when the API reports it is required', async () => {
    const fixture = await createPage(of({ required: true }));

    expect(api.initialSetupStatus).toHaveBeenCalledOnce();
    expect((fixture.nativeElement as HTMLElement)
      .querySelector('a[routerLink="/initial-setup"]')?.textContent)
      .toBe('Configuración inicial');
  });

  it('keeps initial setup hidden while the API status is pending', async () => {
    const fixture = await createPage(NEVER);

    expect((fixture.nativeElement as HTMLElement)
      .querySelector('a[routerLink="/initial-setup"]')).toBeNull();
  });

  it.each([
    ['not required', of({ required: false })],
    ['query failure', throwError(() => new HttpErrorResponse({ status: 500 }))],
  ])('hides initial setup when it is %s', async (_case, status) => {
    const fixture = await createPage(status);

    expect((fixture.nativeElement as HTMLElement)
      .querySelector('a[routerLink="/initial-setup"]')).toBeNull();
  });
});
