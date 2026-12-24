import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionService } from './session.service';
import { LoginPageComponent } from './login-page.component';

describe('LoginPageComponent', () => {
  const session = { login: vi.fn() };
  let component: LoginPageComponent;

  beforeEach(async () => {
    vi.resetAllMocks();
    await TestBed.configureTestingModule({
      imports: [LoginPageComponent],
      providers: [
        provideRouter([]),
        { provide: SessionService, useValue: session },
      ],
    }).compileComponents();
    const fixture = TestBed.createComponent(LoginPageComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('shows a generic authentication error for rejected credentials', () => {
    session.login.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    component.form.setValue({ email: 'user@example.test', password: 'invalid' });

    component.submit();

    expect(component.errorMessage()).toBe('Correo o contraseña inválidos.');
    expect(component.submitting()).toBe(false);
  });

  it('does not send invalid form data', () => {
    component.submit();

    expect(session.login).not.toHaveBeenCalled();
    expect(component.form.controls.email.touched).toBe(true);
  });
});
