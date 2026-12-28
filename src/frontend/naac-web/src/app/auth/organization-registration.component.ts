import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { AuthApiService, OrganizationRegistrationPayload } from './auth-api.service';
import { SessionService } from './session.service';

function matchingPasswords(control: AbstractControl): ValidationErrors | null {
  const password = control.get('password')?.value;
  const confirmation = control.get('passwordConfirmation')?.value;
  return password === confirmation ? null : { passwordMismatch: true };
}

@Component({
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, ReactiveFormsModule, RouterLink],
  selector: 'app-organization-registration',
  styleUrl: './organization-registration.component.scss',
  templateUrl: './organization-registration.component.html',
})
export class OrganizationRegistrationComponent implements OnInit {
  private readonly api = inject(AuthApiService);
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);
  readonly session = inject(SessionService);

  readonly checkingSession = signal(true);
  readonly sessionError = signal<string | null>(null);
  readonly submitting = signal(false);
  readonly submitted = signal(false);
  readonly message = signal<string | null>(null);
  readonly form = this.formBuilder.group({
    identity: this.formBuilder.group(
      {
        email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
        displayName: ['', [
          Validators.required,
          Validators.pattern(/\S/),
          Validators.maxLength(120),
        ]],
        password: ['', [
          Validators.required,
          Validators.minLength(6),
          Validators.pattern(/(?=.*\p{Lu})/u),
          Validators.pattern(/(?=.*\p{Ll})/u),
          Validators.pattern(/(?=.*\p{Nd})/u),
          Validators.pattern(/(?=.*[^\p{L}\p{N}])/u),
        ]],
        passwordConfirmation: ['', Validators.required],
      },
      { validators: matchingPasswords },
    ),
    organization: this.formBuilder.group({
      legalName: ['', [
        Validators.required,
        Validators.pattern(/\S/),
        Validators.maxLength(200),
      ]],
      commercialName: ['', Validators.maxLength(200)],
      taxIdentifier: ['', Validators.maxLength(32)],
      timeZoneId: ['America/Bogota', [
        Validators.required,
        Validators.pattern(/\S/),
        Validators.maxLength(64),
      ]],
    }),
  });

  ngOnInit(): void {
    this.loadSession();
  }

  loadSession(): void {
    this.checkingSession.set(true);
    this.sessionError.set(null);
    this.session.loadSession().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.checkingSession.set(false),
      error: () => {
        this.checkingSession.set(false);
        this.sessionError.set('No se pudo comprobar la sesión. Inténtalo nuevamente.');
      },
    });
  }

  submit(): void {
    if (this.checkingSession() || this.sessionError() || this.submitting() || this.submitted()) return;

    const user = this.session.currentUser();
    const identity = this.form.controls.identity;
    const organization = this.form.controls.organization;
    if (!user) {
      identity.controls.email.setValue(identity.controls.email.value.trim());
      identity.controls.displayName.setValue(identity.controls.displayName.value.trim());
    }
    organization.controls.legalName.setValue(organization.controls.legalName.value.trim());
    organization.controls.commercialName.setValue(
      organization.controls.commercialName.value.trim(),
    );
    organization.controls.taxIdentifier.setValue(organization.controls.taxIdentifier.value.trim());
    organization.controls.timeZoneId.setValue(organization.controls.timeZoneId.value.trim());

    if (organization.invalid || (!user && identity.invalid)) {
      organization.markAllAsTouched();
      if (!user) identity.markAllAsTouched();
      return;
    }

    const identityValues = identity.getRawValue();
    const organizationValues = organization.getRawValue();
    const payload: OrganizationRegistrationPayload = {
      email: user ? null : identityValues.email.trim(),
      displayName: user ? null : identityValues.displayName.trim(),
      password: user ? null : identityValues.password,
      legalName: organizationValues.legalName.trim(),
      commercialName: organizationValues.commercialName.trim() || null,
      taxIdentifier: organizationValues.taxIdentifier.trim() || null,
      timeZoneId: organizationValues.timeZoneId.trim(),
    };

    this.submitting.set(true);
    this.message.set(null);
    this.api.createOrganizationRegistration(payload)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.form.controls.identity.controls.password.reset();
          this.form.controls.identity.controls.passwordConfirmation.reset();
          this.submitted.set(true);
          this.message.set('Organización creada. Confirmando tu sesión…');
          this.confirmSession();
        },
        error: (error: unknown) => {
          this.submitting.set(false);
          this.message.set(this.describeError(error, user !== null));
        },
      });
  }

  private confirmSession(): void {
    this.session.loadSession().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (user) => {
        this.submitting.set(false);
        if (!user) {
          this.message.set(
            'La organización fue creada, pero no se pudo confirmar la sesión. Inicia sesión para continuar.',
          );
          return;
        }
        void this.router.navigateByUrl('/organizations');
      },
      error: () => {
        this.submitted.set(true);
        this.submitting.set(false);
        this.message.set(
          'La organización fue creada, pero no se pudo confirmar la sesión. Inicia sesión para continuar.',
        );
      },
    });
  }

  private describeError(error: unknown, authenticated: boolean): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 401) {
        return authenticated
          ? 'Tu sesión ya no está disponible. Inicia sesión nuevamente.'
          : 'No se pudo completar el registro con esas credenciales. Revisa los datos e inténtalo nuevamente.';
      }
      if (error.status === 400) {
        return authenticated
          ? 'Revisa los datos de la organización e inténtalo nuevamente.'
          : 'No se pudo completar el registro con esas credenciales. Revisa los datos e inténtalo nuevamente.';
      }
      if (error.status === 403 || error.status === 409) {
        return 'No se pudo completar el registro. Inténtalo nuevamente.';
      }
      if (error.status === 429) {
        return 'Se alcanzó el límite de solicitudes. Espera un momento e inténtalo nuevamente.';
      }
    }
    return 'No se pudo crear la organización. Inténtalo nuevamente.';
  }
}
