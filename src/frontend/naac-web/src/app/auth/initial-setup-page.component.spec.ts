import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService } from './auth-api.service';
import { InitialSetupPageComponent } from './initial-setup-page.component';
import { SessionService } from './session.service';

describe('InitialSetupPageComponent', () => {
  let fixture: ComponentFixture<InitialSetupPageComponent>;
  let api: { initialSetupStatus: ReturnType<typeof vi.fn> };
  let session: { createInitialOrganization: ReturnType<typeof vi.fn> };

  beforeEach(async () => {
    api = { initialSetupStatus: vi.fn(() => of({ required: true })) };
    session = { createInitialOrganization: vi.fn(() => of({ organizationId: 'org-1' })) };
    await TestBed.configureTestingModule({
      imports: [InitialSetupPageComponent],
      providers: [
        provideRouter([]),
        { provide: AuthApiService, useValue: api },
        { provide: SessionService, useValue: session },
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(InitialSetupPageComponent);
    fixture.detectChanges();
  });

  it('only shows registration fields when the public status says setup is required', () => {
    expect(fixture.nativeElement.textContent).toContain('Crear cuenta y organización');
    expect(fixture.nativeElement.querySelector('input[formControlName="password"]')).not.toBeNull();

    api.initialSetupStatus.mockReturnValueOnce(of({ required: false }));
    fixture.componentInstance.loadSetupStatus();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Esta instalación ya fue configurada');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    expect(fixture.nativeElement.querySelector('input[formControlName="password"]')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Ir a iniciar sesión');
  });

  it('submits normalized owner and organization fields, then navigates after authentication', () => {
    const navigation = vi.spyOn(TestBed.inject(Router), 'navigateByUrl')
      .mockResolvedValue(true);
    fixture.componentInstance.form.setValue({
      email: 'owner@example.test',
      displayName: ' First Owner ',
      password: 'NaacTest-password1!',
      legalName: ' Initial Organization ',
      commercialName: ' Initial Group ',
    });

    fixture.componentInstance.submit();

    expect(session.createInitialOrganization).toHaveBeenCalledWith({
      email: 'owner@example.test',
      displayName: 'First Owner',
      password: 'NaacTest-password1!',
      legalName: 'Initial Organization',
      commercialName: 'Initial Group',
    });
    expect(navigation).toHaveBeenCalledWith('/organizations');
  });

  it('preserves non-secret fields and clears the password on validation failure', () => {
    session.createInitialOrganization.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({
        status: 400,
        error: { error: 'Identity rechazó los datos de la cuenta (PasswordRequiresDigit).' },
      })),
    );
    fixture.componentInstance.form.setValue({
      email: 'owner@example.test',
      displayName: 'Owner',
      password: 'NoDigitPassword!',
      legalName: 'Organization',
      commercialName: 'Brand',
    });

    fixture.componentInstance.submit();

    expect(fixture.componentInstance.form.controls.email.value).toBe('owner@example.test');
    expect(fixture.componentInstance.form.controls.displayName.value).toBe('Owner');
    expect(fixture.componentInstance.form.controls.password.value).toBe('');
    expect(fixture.componentInstance.form.controls.legalName.value).toBe('Organization');
    expect(fixture.componentInstance.form.controls.commercialName.value).toBe('Brand');
    expect(fixture.componentInstance.errorMessage()).toContain('PasswordRequiresDigit');
  });

  it('refreshes public status after a conflict and directs the owner to login', () => {
    api.initialSetupStatus.mockReturnValueOnce(of({ required: false }));
    fixture.componentInstance.form.setValue({
      email: 'owner@example.test',
      displayName: 'Owner',
      password: 'NaacTest-password1!',
      legalName: 'Organization',
      commercialName: '',
    });
    session.createInitialOrganization.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 409 })),
    );

    fixture.componentInstance.submit();
    fixture.detectChanges();

    expect(api.initialSetupStatus).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Inicia sesión para continuar');
    expect(fixture.componentInstance.form.controls.password.value).toBe('');
  });
});
