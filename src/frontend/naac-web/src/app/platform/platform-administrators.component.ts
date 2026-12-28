import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router } from '@angular/router';
import {
  PlatformAdminInvitation,
  PlatformAdminInvitationCreated,
  PlatformAdministrator,
  PlatformApiService,
} from './platform-api.service';

interface PendingRevocation {
  kind: 'invitation' | 'administrator';
  id: string;
  message: string;
}

@Component({
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, ReactiveFormsModule],
  selector: 'app-platform-administrators',
  styleUrl: './platform-administrators.component.scss',
  templateUrl: './platform-administrators.component.html',
})
export class PlatformAdministratorsComponent implements OnInit {
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly api = inject(PlatformApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);

  readonly administrators = signal<PlatformAdministrator[]>([]);
  readonly invitations = signal<PlatformAdminInvitation[]>([]);
  readonly accessChecked = signal(false);
  readonly canAdminister = signal(false);
  readonly administratorsLoading = signal(true);
  readonly invitationsLoading = signal(false);
  readonly savingInvitation = signal(false);
  readonly activeAction = signal<string | null>(null);
  readonly administratorsError = signal<string | null>(null);
  readonly invitationsError = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly latestInvitation = signal<PlatformAdminInvitationCreated | null>(null);
  readonly copyNotice = signal<string | null>(null);
  readonly pendingRevocation = signal<PendingRevocation | null>(null);

  readonly invitationForm = this.formBuilder.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
    displayName: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(120)]],
  });

  ngOnInit(): void {
    this.loadAdministrators();
  }

  loadAdministrators(): void {
    this.administratorsLoading.set(true);
    this.administratorsError.set(null);
    this.api.administrators().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (administrators) => {
        this.administrators.set(administrators);
        this.canAdminister.set(true);
        this.accessChecked.set(true);
        this.administratorsLoading.set(false);
        this.loadInvitations();
      },
      error: (error: unknown) => {
        this.administratorsLoading.set(false);
        this.accessChecked.set(true);
        this.administratorsError.set(this.readError(
          error,
          'No se pudieron cargar los administradores.',
        ));
      },
    });
  }

  loadInvitations(): void {
    this.invitationsLoading.set(true);
    this.invitationsError.set(null);
    this.api.adminInvitations().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (invitations) => {
        this.invitations.set(invitations);
        this.invitationsLoading.set(false);
      },
      error: (error: unknown) => {
        this.invitationsLoading.set(false);
        this.invitationsError.set(this.readError(
          error,
          'No se pudieron cargar las invitaciones.',
        ));
      },
    });
  }

  createInvitation(): void {
    this.invitationForm.controls.email.setValue(
      this.invitationForm.controls.email.value.trim(),
    );
    this.invitationForm.controls.displayName.setValue(
      this.invitationForm.controls.displayName.value.trim(),
    );
    if (this.invitationForm.invalid || this.savingInvitation()) {
      this.invitationForm.markAllAsTouched();
      return;
    }

    const values = this.invitationForm.getRawValue();
    this.savingInvitation.set(true);
    this.latestInvitation.set(null);
    this.copyNotice.set(null);
    this.actionError.set(null);
    this.notice.set(null);
    this.api.createAdminInvitation({
      email: values.email.trim(),
      displayName: values.displayName.trim(),
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (invitation) => {
        this.savingInvitation.set(false);
        this.latestInvitation.set(invitation);
        this.invitationForm.reset({ email: '', displayName: '' });
        this.notice.set(
          invitation.status === 'Renewed'
            ? 'La invitación vencida se renovó. Copia el enlace; no volverá a mostrarse al recargar.'
            : 'Invitación creada. Copia el enlace; no volverá a mostrarse al recargar.',
        );
        this.loadInvitations();
      },
      error: (error: unknown) => {
        this.savingInvitation.set(false);
        this.actionError.set(this.readError(error, 'No se pudo crear la invitación.'));
      },
    });
  }

  requestInvitationRevocation(invitation: PlatformAdminInvitation): void {
    if (invitation.status !== 'Pending' || this.activeAction()) return;
    this.pendingRevocation.set({
      kind: 'invitation',
      id: invitation.invitationId,
      message: `¿Revocar la invitación para ${invitation.email}?`,
    });
  }

  requestAdministratorRevocation(administrator: PlatformAdministrator): void {
    if (this.activeAction()) return;
    this.pendingRevocation.set({
      kind: 'administrator',
      id: administrator.userId,
      message: `¿Retirar el rol global de ${administrator.displayName} (${administrator.email})? `
        + 'No se eliminará su identidad. No se puede retirar al último administrador activo.',
    });
  }

  cancelRevocation(): void {
    this.pendingRevocation.set(null);
  }

  confirmRevocation(): void {
    const pending = this.pendingRevocation();
    if (!pending || this.activeAction()) return;
    this.pendingRevocation.set(null);
    if (pending.kind === 'invitation') {
      this.revokeInvitation(pending.id);
    } else {
      this.revokeAdministrator(pending.id);
    }
  }

  private revokeInvitation(invitationId: string): void {
    this.activeAction.set(`invitation:${invitationId}`);
    this.actionError.set(null);
    this.notice.set(null);
    this.api.revokeAdminInvitation(invitationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.activeAction.set(null);
          this.notice.set('Se revocó la invitación.');
          this.loadInvitations();
        },
        error: (error: unknown) => {
          this.activeAction.set(null);
          this.actionError.set(this.readError(error, 'No se pudo revocar la invitación.'));
        },
      });
  }

  private revokeAdministrator(userId: string): void {
    this.activeAction.set(`administrator:${userId}`);
    this.actionError.set(null);
    this.notice.set(null);
    this.api.revokeAdministrator(userId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.activeAction.set(null);
          this.notice.set('Se retiró el rol global; la identidad se conserva.');
          this.loadAdministrators();
        },
        error: (error: unknown) => {
          this.activeAction.set(null);
          this.actionError.set(this.readError(
            error,
            'No se pudo retirar el rol de administrador.',
          ));
        },
      });
  }

  async copyAcceptanceUrl(): Promise<void> {
    const url = this.latestInvitation()?.acceptanceUrl;
    if (!url) return;

    if (!navigator.clipboard?.writeText) {
      this.copyNotice.set('No se pudo copiar automáticamente. Selecciona y copia el enlace.');
      return;
    }

    try {
      await navigator.clipboard.writeText(url);
      this.copyNotice.set('Enlace copiado. Compártelo de forma segura.');
    } catch {
      this.copyNotice.set('No se pudo copiar automáticamente. Selecciona y copia el enlace.');
    }
  }

  formatDate(value: string): string {
    return new Date(value).toLocaleString();
  }

  private readError(error: unknown, fallback: string): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 401) {
        void this.router.navigateByUrl('/login');
        return 'Tu sesión terminó. Inicia sesión nuevamente.';
      }
      if (error.status === 403) {
        return 'No tienes autorización para administrar superusuarios de plataforma.';
      }
      if (error.status === 404) {
        return 'El administrador o la invitación ya no está disponible.';
      }
      const responseMessage = error.error?.error;
      if ((error.status === 400 || error.status === 409)
        && typeof responseMessage === 'string') {
        return responseMessage;
      }
    }

    return fallback;
  }
}
