import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { AuthApiService } from './auth-api.service';
import { SessionService } from './session.service';

@Component({
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, ReactiveFormsModule, RouterLink],
  selector: 'app-initial-setup-page',
  styleUrl: './initial-setup-page.component.scss',
  templateUrl: './initial-setup-page.component.html',
})
export class InitialSetupPageComponent implements OnInit {
  private readonly api = inject(AuthApiService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);

  readonly loading = signal(true);
  readonly setupRequired = signal<boolean | null>(null);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);
  readonly form = new FormGroup({
    email: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.email, Validators.maxLength(256)],
    }),
    displayName: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(120)],
    }),
    password: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.minLength(6)],
    }),
    legalName: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(200)],
    }),
    commercialName: new FormControl('', {
      nonNullable: true,
      validators: [Validators.maxLength(200)],
    }),
  });

  ngOnInit(): void {
    this.loadSetupStatus();
  }

  loadSetupStatus(preserveMessage = false): void {
    this.loading.set(true);
    if (!preserveMessage) this.errorMessage.set(null);
    this.api.initialSetupStatus().subscribe({
      next: (status) => {
        this.setupRequired.set(status.required);
        this.loading.set(false);
      },
      error: () => {
        this.setupRequired.set(null);
        this.loading.set(false);
        this.errorMessage.set('No se pudo consultar el estado de configuración inicial.');
      },
    });
  }

  submit(): void {
    if (!this.setupRequired() || this.form.invalid || this.submitting()) {
      this.form.markAllAsTouched();
      return;
    }

    const form = this.form.getRawValue();
    this.submitting.set(true);
    this.errorMessage.set(null);
    this.session.createInitialOrganization({
      email: form.email.trim(),
      displayName: form.displayName.trim(),
      password: form.password,
      legalName: form.legalName.trim(),
      commercialName: form.commercialName.trim() || null,
    }).subscribe({
      next: () => void this.router.navigateByUrl('/organizations'),
      error: (error: unknown) => {
        this.submitting.set(false);
        this.form.controls.password.setValue('');
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.errorMessage.set(
            'La instalación ya fue configurada por otra solicitud. Inicia sesión para continuar.',
          );
          this.loadSetupStatus(true);
          return;
        }
        this.errorMessage.set(this.describeError(error));
      },
    });
  }

  private describeError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      const detail = this.apiError(error);
      if (error.status === 400)
        return detail || 'Revisa los datos y la política de contraseña.';
      if (error.status === 0)
        return 'No se pudo confirmar la configuración. Vuelve a consultar su estado antes de reintentar.';
    }
    return this.apiError(error) || 'No se pudo completar la configuración inicial.';
  }

  private apiError(error: unknown): string {
    if (!(error instanceof HttpErrorResponse)) return '';
    const body = error.error;
    if (typeof body === 'object' && body !== null && 'error' in body
      && typeof body.error === 'string') return body.error;
    if (typeof body === 'string') {
      try {
        const parsed: unknown = JSON.parse(body);
        if (typeof parsed === 'object' && parsed !== null && 'error' in parsed
          && typeof parsed.error === 'string') return parsed.error;
      } catch {
        return body;
      }
    }
    return '';
  }
}
