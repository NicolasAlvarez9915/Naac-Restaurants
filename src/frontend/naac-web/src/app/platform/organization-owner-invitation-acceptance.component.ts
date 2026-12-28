import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { SessionService } from '../auth/session.service';
import { PlatformApiService, PlatformOwnerInvitationDetails } from './platform-api.service';

type AcceptanceState =
  | 'loading'
  | 'checking-session'
  | 'choose-account'
  | 'new-account'
  | 'existing-account'
  | 'session-mismatch'
  | 'invalid'
  | 'error'
  | 'success';

function matchingPasswords(control: AbstractControl): ValidationErrors | null {
  const password = control.get('password')?.value;
  const confirmation = control.get('passwordConfirmation')?.value;
  return password === confirmation ? null : { passwordMismatch: true };
}

@Component({
  imports: [
    MatButtonModule,
    MatFormFieldModule,
    MatInputModule,
    ReactiveFormsModule,
    RouterLink,
  ],
  selector: 'app-organization-owner-invitation-acceptance',
  styleUrl: './organization-owner-invitation-acceptance.component.scss',
  templateUrl: './organization-owner-invitation-acceptance.component.html',
})
export class OrganizationOwnerInvitationAcceptanceComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(PlatformApiService);
  private readonly session = inject(SessionService);
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly destroyRef = inject(DestroyRef);
  private invitationToken: string | null = null;

  readonly state = signal<AcceptanceState>('loading');
  readonly invitation = signal<PlatformOwnerInvitationDetails | null>(null);
  readonly message = signal<string | null>(null);
  readonly accepting = signal(false);
  readonly accountMustSignIn = signal(false);
  readonly passwordMismatch = computed(() =>
    this.passwordForm.hasError('passwordMismatch')
      && this.passwordForm.controls.passwordConfirmation.touched,
  );
  readonly passwordForm = this.formBuilder.group(
    {
      password: ['', [Validators.required]],
      passwordConfirmation: ['', [Validators.required]],
    },
    { validators: matchingPasswords },
  );

  ngOnInit(): void {
    const token = this.route.snapshot.queryParamMap.get('token');
    if (!token) {
      this.state.set('invalid');
      return;
    }

    this.invitationToken = token;
    this.loadInvitation(token);
  }

  startNewAccount(): void {
    this.message.set(null);
    this.state.set('new-account');
  }

  acceptNewAccount(): void {
    if (this.passwordForm.invalid || this.accepting()) {
      this.passwordForm.markAllAsTouched();
      return;
    }

    this.accept({ password: this.passwordForm.controls.password.value });
  }

  acceptExistingAccount(): void {
    if (this.accepting()) return;
    this.accept({ password: null });
  }

  logoutAndContinue(): void {
    if (this.accepting()) return;
    this.message.set(null);
    this.session.logout().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.state.set('choose-account'),
      error: () => this.message.set('No se pudo cerrar la sesión. Inténtalo nuevamente.'),
    });
  }

  private loadInvitation(token: string): void {
    this.api.ownerInvitation(token).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (invitation) => {
        this.invitation.set(invitation);
        if (!invitation.isValid) {
          this.state.set('invalid');
          return;
        }

        this.checkCurrentSession(invitation);
      },
      error: (error: unknown) => {
        this.state.set(error instanceof HttpErrorResponse && error.status === 404
          ? 'invalid'
          : 'error');
        this.message.set(error instanceof HttpErrorResponse && error.status === 404
          ? 'El enlace no existe o ya no está disponible.'
          : 'No se pudo validar la invitación. Inténtalo nuevamente.');
      },
    });
  }

  private checkCurrentSession(invitation: PlatformOwnerInvitationDetails): void {
    this.state.set('checking-session');
    this.session.loadSession().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (user) => {
        if (!user) {
          this.state.set('choose-account');
          return;
        }

        this.state.set(this.normalizeEmail(user.email) === this.normalizeEmail(invitation.email)
          ? 'existing-account'
          : 'session-mismatch');
      },
      error: () => {
        this.state.set('error');
        this.message.set('No se pudo comprobar la sesión actual. Inténtalo nuevamente.');
      },
    });
  }

  private accept(payload: { password: string | null }): void {
    const token = this.invitationToken;
    if (!token || this.accepting()) return;

    this.accepting.set(true);
    this.message.set(null);
    this.api.acceptOwnerInvitation(token, payload)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.confirmAuthenticatedSession(),
        error: (error: unknown) => {
          this.accepting.set(false);
          if (error instanceof HttpErrorResponse && error.status === 401) {
            this.passwordForm.reset();
            this.accountMustSignIn.set(true);
            this.state.set('choose-account');
            this.message.set(
              'No se pudo autenticar la solicitud. Inicia sesión con el correo invitado y vuelve a abrir el enlace.',
            );
            return;
          }
          if (error instanceof HttpErrorResponse && error.status === 403) {
            this.passwordForm.reset();
            if (this.state() === 'new-account') {
              this.accountMustSignIn.set(true);
              this.state.set('choose-account');
              this.message.set(
                'Ya existe una cuenta con ese correo. Inicia sesión con la cuenta invitada y vuelve a abrir el enlace.',
              );
            } else {
              this.state.set('session-mismatch');
              this.message.set(
                'Esta invitación requiere una sesión con el correo invitado. '
                + 'Inicia sesión con esa cuenta y vuelve a abrir el enlace; no se cambió ninguna contraseña.',
              );
            }
            return;
          }
          if (error instanceof HttpErrorResponse && error.status === 404) {
            this.state.set('invalid');
            this.message.set('El enlace no existe o ya no está disponible.');
            return;
          }
          if (error instanceof HttpErrorResponse && error.status === 409) {
            this.state.set('invalid');
            this.message.set(
              'La invitación ya se utilizó o dejó de estar disponible. Solicita una invitación nueva.',
            );
            return;
          }
          if (error instanceof HttpErrorResponse && error.status === 400) {
            this.message.set(
              'La contraseña no cumple los requisitos de la cuenta. Revísala e inténtalo nuevamente.',
            );
            return;
          }
          this.message.set('No se pudo aceptar la invitación. Inténtalo nuevamente.');
        },
      });
  }

  private confirmAuthenticatedSession(): void {
    this.session.loadSession().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (user) => {
        const invitedEmail = this.invitation()?.email;
        if (!user || !invitedEmail
          || this.normalizeEmail(user.email) !== this.normalizeEmail(invitedEmail)) {
          this.accepting.set(false);
          this.state.set('error');
          this.message.set(
            'La invitación se procesó, pero no se pudo confirmar la sesión. Inicia sesión con el correo invitado.',
          );
          return;
        }

        this.accepting.set(false);
        this.state.set('success');
        void this.router.navigateByUrl('/organizations', { replaceUrl: true });
      },
      error: () => {
        this.accepting.set(false);
        this.state.set('error');
        this.message.set(
          'La invitación se procesó, pero no se pudo confirmar la sesión. Inicia sesión con el correo invitado.',
        );
      },
    });
  }

  private normalizeEmail(email: string): string {
    return email.trim().toUpperCase();
  }
}
