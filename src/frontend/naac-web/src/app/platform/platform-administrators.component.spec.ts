import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PlatformApiService } from './platform-api.service';
import { PlatformAdministratorsComponent } from './platform-administrators.component';

const administrator = {
  userId: 'user-1',
  email: 'admin@example.test',
  displayName: 'Platform Admin',
  status: 'Active',
  assignedAtUtc: '2026-01-01T00:00:00Z',
};

const invitation = {
  invitationId: 'invitation-1',
  email: 'invitee@example.test',
  displayName: 'Invitee',
  createdAtUtc: '2026-01-01T00:00:00Z',
  expiresAtUtc: '2026-01-03T00:00:00Z',
  acceptedAtUtc: null,
  revokedAtUtc: null,
  status: 'Pending' as const,
};

function createApi(overrides: Record<string, unknown> = {}) {
  return {
    administrators: vi.fn(() => of([administrator])),
    adminInvitations: vi.fn(() => of([invitation])),
    createAdminInvitation: vi.fn(() => of({
      invitationId: 'new-invitation',
      email: 'new@example.test',
      displayName: 'New Admin',
      createdAtUtc: '2026-01-01T00:00:00Z',
      expiresAtUtc: '2026-01-03T00:00:00Z',
      status: 'Created' as const,
      acceptanceUrl: 'http://localhost:4200/platform/accept-invitation?token=short-lived',
    })),
    revokeAdminInvitation: vi.fn(() => of(undefined)),
    revokeAdministrator: vi.fn(() => of(undefined)),
    ...overrides,
  };
}

async function createPage(api: ReturnType<typeof createApi>) {
  TestBed.configureTestingModule({
    imports: [PlatformAdministratorsComponent],
    providers: [
      provideRouter([]),
      { provide: PlatformApiService, useValue: api },
    ],
  });
  const fixture = TestBed.createComponent(PlatformAdministratorsComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

describe('PlatformAdministratorsComponent', () => {
  beforeEach(() => TestBed.resetTestingModule());
  afterEach(() => vi.restoreAllMocks());

  it('loads administrator and invitation lists without recovering prior acceptance links', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const host = fixture.nativeElement as HTMLElement;

    expect(api.administrators).toHaveBeenCalledOnce();
    expect(api.adminInvitations).toHaveBeenCalledOnce();
    expect(host.textContent).toContain('admin@example.test');
    expect(host.textContent).toContain('invitee@example.test');
    expect(host.querySelector('input[aria-label^="Enlace de aceptación"]')).toBeNull();
    expect(fixture.componentInstance.latestInvitation()).toBeNull();
  });

  it('validates input and keeps a newly returned link only in component state', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;

    component.createInvitation();
    expect(api.createAdminInvitation).not.toHaveBeenCalled();

    component.invitationForm.setValue({
      email: ' new@example.test ',
      displayName: ' New Admin ',
    });
    component.createInvitation();

    expect(api.createAdminInvitation).toHaveBeenCalledWith({
      email: 'new@example.test',
      displayName: 'New Admin',
    });
    expect(component.latestInvitation()?.acceptanceUrl).toContain('token=short-lived');

    TestBed.resetTestingModule();
    const reloaded = await createPage(createApi());
    expect(reloaded.componentInstance.latestInvitation()).toBeNull();
  });

  it('requires confirmation before revocation and presents last-administrator conflicts', async () => {
    const api = createApi({
      revokeAdministrator: vi.fn(() => throwError(() => new HttpErrorResponse({
        status: 409,
        error: { error: 'No se puede retirar la asignación del último administrador activo.' },
      }))),
    });
    const fixture = await createPage(api);

    fixture.componentInstance.requestInvitationRevocation(invitation);
    expect(fixture.componentInstance.pendingRevocation()).not.toBeNull();
    expect(api.revokeAdminInvitation).not.toHaveBeenCalled();
    fixture.componentInstance.cancelRevocation();
    expect(fixture.componentInstance.pendingRevocation()).toBeNull();

    fixture.componentInstance.requestAdministratorRevocation(administrator);
    fixture.componentInstance.confirmRevocation();

    expect(api.revokeAdministrator).toHaveBeenCalledWith(administrator.userId);
    expect(fixture.componentInstance.actionError()).toContain('último administrador activo');
  });

  it('explains that forbidden users cannot manage platform administrators', async () => {
    const api = createApi({
      administrators: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 403 }))),
    });
    const fixture = await createPage(api);

    expect(fixture.nativeElement.textContent).toContain(
      'No tienes autorización para administrar superusuarios de plataforma.',
    );
    expect(fixture.componentInstance.canAdminister()).toBe(false);
    expect(TestBed.inject(Router)).toBeTruthy();
  });
});
