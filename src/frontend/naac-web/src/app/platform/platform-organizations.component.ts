import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, inject, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router } from '@angular/router';
import {
  PlatformApiService,
  PlatformOrganization,
  PlatformOrganizationPayload,
  PlatformOrganizationStatus,
  PlatformOwnerInvitation,
  PlatformOwnerInvitationCreated,
} from './platform-api.service';
import { ORGANIZATIONS_MANAGE_PERMISSION } from './platform.guard';

@Component({
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, ReactiveFormsModule],
  selector: 'app-platform-organizations',
  styleUrl: './platform-organizations.component.scss',
  templateUrl: './platform-organizations.component.html',
})
export class PlatformOrganizationsComponent implements OnInit {
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly api = inject(PlatformApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);

  readonly permissionDenied = output<void>();
  readonly organizations = signal<PlatformOrganization[]>([]);
  readonly organizationsLoading = signal(true);
  readonly organizationsError = signal<string | null>(null);
  readonly organizationActionError = signal<string | null>(null);
  readonly organizationNotice = signal<string | null>(null);
  readonly savingOrganization = signal(false);
  readonly changingStatusId = signal<string | null>(null);
  readonly showOrganizationEditor = signal(false);
  readonly editingOrganization = signal<PlatformOrganization | null>(null);

  readonly invitationOrganization = signal<PlatformOrganization | null>(null);
  readonly invitations = signal<PlatformOwnerInvitation[]>([]);
  readonly invitationsLoading = signal(false);
  readonly invitationsError = signal<string | null>(null);
  readonly invitationActionError = signal<string | null>(null);
  readonly invitationNotice = signal<string | null>(null);
  readonly savingInvitation = signal(false);
  readonly activeInvitationAction = signal<string | null>(null);
  readonly latestInvitation = signal<PlatformOwnerInvitationCreated | null>(null);
  readonly copyNotice = signal<string | null>(null);
  readonly pendingRevocation = signal<PlatformOwnerInvitation | null>(null);

  readonly organizationForm = this.formBuilder.group({
    legalName: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(200)]],
    commercialName: ['', [Validators.maxLength(200)]],
    taxIdentifier: ['', [Validators.maxLength(32)]],
    timeZoneId: ['America/Bogota', [
      Validators.required,
      Validators.pattern(/\S/),
      Validators.maxLength(64),
    ]],
  });

  readonly invitationForm = this.formBuilder.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
    displayName: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(120)]],
  });

  ngOnInit(): void {
    this.loadOrganizations();
  }

  loadOrganizations(): void {
    this.organizationsLoading.set(true);
    this.organizationsError.set(null);
    this.api.organizations().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (organizations) => {
        this.organizations.set(organizations);
        this.organizationsLoading.set(false);
      },
      error: (error: unknown) => {
        this.organizationsLoading.set(false);
        this.organizationsError.set(this.readError(
          error,
          'No se pudieron cargar las organizaciones.',
        ));
      },
    });
  }

  openNewOrganization(): void {
    this.organizationActionError.set(null);
    this.organizationNotice.set(null);
    this.editingOrganization.set(null);
    this.organizationForm.reset({
      legalName: '',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });
    this.showOrganizationEditor.set(true);
  }

  editOrganization(organization: PlatformOrganization): void {
    if (organization.status === 'Closed' || this.savingOrganization()) return;
    this.organizationActionError.set(null);
    this.organizationNotice.set(null);
    this.organizationsError.set(null);
    this.api.organization(organization.organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (details) => {
          this.editingOrganization.set(details);
          this.organizationForm.reset({
            legalName: details.legalName,
            commercialName: details.commercialName ?? '',
            taxIdentifier: details.taxIdentifier ?? '',
            timeZoneId: details.timeZoneId,
          });
          this.showOrganizationEditor.set(true);
        },
        error: (error: unknown) => {
          this.organizationActionError.set(this.readError(
            error,
            'No se pudieron cargar los datos editables de la organización.',
          ));
        },
      });
  }

  cancelOrganizationEdit(): void {
    this.showOrganizationEditor.set(false);
    this.editingOrganization.set(null);
    this.organizationForm.reset({
      legalName: '',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });
  }

  saveOrganization(): void {
    if (this.organizationForm.invalid || this.savingOrganization()) {
      this.organizationForm.markAllAsTouched();
      return;
    }

    const values = this.organizationForm.getRawValue();
    const payload: PlatformOrganizationPayload = {
      legalName: values.legalName.trim(),
      commercialName: values.commercialName.trim() || null,
      taxIdentifier: values.taxIdentifier.trim() || null,
      timeZoneId: values.timeZoneId.trim(),
    };
    const existing = this.editingOrganization();
    this.savingOrganization.set(true);
    this.organizationActionError.set(null);
    this.organizationNotice.set(null);
    const request = existing
      ? this.api.updateOrganizationSettings(existing.organizationId, payload)
      : this.api.createOrganization(payload);

    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (organization) => {
        this.savingOrganization.set(false);
        this.organizationNotice.set(existing
          ? `Organización «${organization.legalName}» actualizada.`
          : `Organización «${organization.legalName}» creada como Pendiente de configuración.`);
        this.cancelOrganizationEdit();
        this.loadOrganizations();
      },
      error: (error: unknown) => {
        this.savingOrganization.set(false);
        this.organizationActionError.set(this.readError(
          error,
          'No se pudo guardar la organización.',
        ));
      },
    });
  }

  changeStatus(organization: PlatformOrganization): void {
    if (this.changingStatusId()
      || organization.status === 'PendingSetup'
      || organization.status === 'Closed') {
      return;
    }

    const status: PlatformOrganizationStatus =
      organization.status === 'Active' ? 'Suspended' : 'Active';
    this.changingStatusId.set(organization.organizationId);
    this.organizationActionError.set(null);
    this.organizationNotice.set(null);
    this.api.changeOrganizationStatus(organization.organizationId, status)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.changingStatusId.set(null);
          this.organizations.update((items) =>
            items.map((item) => item.organizationId === updated.organizationId ? updated : item),
          );
          this.organizationNotice.set(
            `Organización «${updated.legalName}» ${status === 'Active' ? 'activada' : 'suspendida'}.`,
          );
        },
        error: (error: unknown) => {
          this.changingStatusId.set(null);
          this.organizationActionError.set(this.readError(
            error,
            'No se pudo cambiar el estado de la organización.',
          ));
        },
      });
  }

  manageInvitations(organization: PlatformOrganization): void {
    if (organization.status !== 'PendingSetup') return;
    this.invitationOrganization.set(organization);
    this.invitations.set([]);
    this.invitationsError.set(null);
    this.invitationActionError.set(null);
    this.invitationNotice.set(null);
    this.latestInvitation.set(null);
    this.copyNotice.set(null);
    this.pendingRevocation.set(null);
    this.invitationForm.reset({ email: '', displayName: '' });
    this.loadInvitations(organization);
  }

  loadInvitations(organization = this.invitationOrganization()): void {
    if (!organization || organization.status !== 'PendingSetup') return;
    this.invitationsLoading.set(true);
    this.invitationsError.set(null);
    this.api.ownerInvitations(organization.organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (invitations) => {
          if (this.invitationOrganization()?.organizationId !== organization.organizationId) return;
          this.invitations.set(invitations);
          this.invitationsLoading.set(false);
        },
        error: (error: unknown) => {
          if (this.invitationOrganization()?.organizationId !== organization.organizationId) return;
          this.invitationsLoading.set(false);
          this.invitationsError.set(this.readError(
            error,
            'No se pudieron cargar las invitaciones.',
          ));
        },
      });
  }

  createInvitation(): void {
    const organization = this.invitationOrganization();
    if (!organization || this.hasPendingInvitation()
      || this.invitationForm.invalid || this.savingInvitation()) {
      this.invitationForm.markAllAsTouched();
      return;
    }

    const values = this.invitationForm.getRawValue();
    this.createOrRenewInvitation(organization, {
      email: values.email.trim(),
      displayName: values.displayName.trim(),
    });
  }

  renewInvitation(invitation: PlatformOwnerInvitation): void {
    const organization = this.invitationOrganization();
    if (!organization || invitation.status !== 'Expired' || this.savingInvitation()) return;
    this.createOrRenewInvitation(organization, {
      email: invitation.email,
      displayName: invitation.displayName,
    });
  }

  private createOrRenewInvitation(
    organization: PlatformOrganization,
    payload: { email: string; displayName: string },
  ): void {
    this.savingInvitation.set(true);
    this.latestInvitation.set(null);
    this.copyNotice.set(null);
    this.invitationActionError.set(null);
    this.invitationNotice.set(null);
    this.api.createOwnerInvitation(organization.organizationId, payload)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (invitation) => {
          this.savingInvitation.set(false);
          this.latestInvitation.set(invitation);
          this.invitationForm.reset({ email: '', displayName: '' });
          this.invitationNotice.set(
            invitation.status === 'Renewed'
              ? 'La invitación vencida se renovó. Copia el enlace; no volverá a mostrarse al recargar.'
              : 'Invitación creada. Copia el enlace; no volverá a mostrarse al recargar.',
          );
          this.loadInvitations(organization);
        },
        error: (error: unknown) => {
          this.savingInvitation.set(false);
          this.invitationActionError.set(this.readError(
            error,
            'No se pudo crear o renovar la invitación.',
          ));
        },
      });
  }

  requestRevocation(invitation: PlatformOwnerInvitation): void {
    if (invitation.status === 'Pending' && !this.activeInvitationAction()) {
      this.pendingRevocation.set(invitation);
    }
  }

  cancelRevocation(): void {
    this.pendingRevocation.set(null);
  }

  confirmRevocation(): void {
    const organization = this.invitationOrganization();
    const invitation = this.pendingRevocation();
    if (!organization || !invitation || this.activeInvitationAction()) return;
    this.pendingRevocation.set(null);
    this.activeInvitationAction.set(invitation.invitationId);
    this.invitationActionError.set(null);
    this.invitationNotice.set(null);
    this.api.revokeOwnerInvitation(organization.organizationId, invitation.invitationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.activeInvitationAction.set(null);
          if (this.latestInvitation()?.invitationId === invitation.invitationId) {
            this.latestInvitation.set(null);
            this.copyNotice.set(null);
          }
          this.invitationNotice.set('Se revocó la invitación pendiente.');
          this.loadInvitations(organization);
        },
        error: (error: unknown) => {
          this.activeInvitationAction.set(null);
          this.invitationActionError.set(this.readError(
            error,
            'No se pudo revocar la invitación.',
          ));
        },
      });
  }

  hasPendingInvitation(): boolean {
    return this.invitations().some((invitation) => invitation.status === 'Pending');
  }

  closeInvitations(): void {
    this.invitationOrganization.set(null);
    this.invitations.set([]);
    this.latestInvitation.set(null);
    this.copyNotice.set(null);
    this.pendingRevocation.set(null);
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

  statusLabel(status: PlatformOrganizationStatus): string {
    switch (status) {
      case 'PendingSetup': return 'Pendiente de configuración';
      case 'Active': return 'Activa';
      case 'Suspended': return 'Suspendida';
      case 'Closed': return 'Cerrada';
    }
  }

  private readError(error: unknown, fallback: string): string {
    if (error instanceof HttpErrorResponse && error.status === 401) {
      void this.router.navigateByUrl('/login');
      return 'Tu sesión terminó. Inicia sesión nuevamente.';
    }

    if (error instanceof HttpErrorResponse && error.status === 403) {
      this.permissionDenied.emit();
      return 'No tienes permiso para administrar organizaciones o invitaciones.';
    }

    if (error instanceof HttpErrorResponse
      && (error.status === 400 || error.status === 409)
      && typeof error.error?.error === 'string') {
      return error.error.error;
    }

    if (error instanceof HttpErrorResponse && error.status === 404) {
      return 'La organización o invitación ya no está disponible. Actualiza la lista.';
    }

    return fallback;
  }
}
