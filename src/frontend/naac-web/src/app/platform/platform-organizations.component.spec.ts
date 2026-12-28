import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PlatformApiService } from './platform-api.service';
import { PlatformOrganizationsComponent } from './platform-organizations.component';

const pendingOrganization = {
  organizationId: 'organization-1',
  legalName: 'Naac Foods',
  commercialName: null,
  timeZoneId: 'America/Bogota',
  status: 'PendingSetup' as const,
  createdAtUtc: '2026-01-01T00:00:00Z',
  updatedAtUtc: '2026-01-01T00:00:00Z',
};

const activeOrganization = {
  ...pendingOrganization,
  status: 'Active' as const,
};

const expiredInvitation = {
  invitationId: 'invitation-1',
  email: 'owner@example.test',
  displayName: 'Owner',
  createdAtUtc: '2026-01-01T00:00:00Z',
  expiresAtUtc: '2026-01-02T00:00:00Z',
  acceptedAtUtc: null,
  revokedAtUtc: null,
  status: 'Expired' as const,
};

function createApi(overrides: Record<string, unknown> = {}) {
  return {
    organizations: vi.fn(() => of([pendingOrganization])),
    organization: vi.fn(() => of({
      ...pendingOrganization,
      taxIdentifier: '900123456',
    })),
    createOrganization: vi.fn(() => of(pendingOrganization)),
    updateOrganizationSettings: vi.fn(() => of(pendingOrganization)),
    changeOrganizationStatus: vi.fn(() => of(activeOrganization)),
    ownerInvitations: vi.fn(() => of([expiredInvitation])),
    createOwnerInvitation: vi.fn(() => of({
      invitationId: 'new-invitation',
      email: 'owner@example.test',
      displayName: 'Owner',
      createdAtUtc: '2026-01-02T00:00:00Z',
      expiresAtUtc: '2026-01-04T00:00:00Z',
      status: 'Renewed' as const,
      acceptanceUrl: 'https://naac.example.test/platform/accept-organization-owner-invitation?token=short-lived',
    })),
    revokeOwnerInvitation: vi.fn(() => of(undefined)),
    ...overrides,
  };
}

async function createPage(api: ReturnType<typeof createApi>) {
  TestBed.configureTestingModule({
    imports: [PlatformOrganizationsComponent],
    providers: [
      provideRouter([]),
      { provide: PlatformApiService, useValue: api },
    ],
  });
  const fixture = TestBed.createComponent(PlatformOrganizationsComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

describe('PlatformOrganizationsComponent', () => {
  beforeEach(() => TestBed.resetTestingModule());
  afterEach(() => vi.restoreAllMocks());

  it('lists organizations and does not offer activation for PendingSetup or Closed', async () => {
    const closed = { ...pendingOrganization, organizationId: 'closed-1', status: 'Closed' as const };
    const api = createApi({ organizations: vi.fn(() => of([pendingOrganization, closed])) });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    const host = fixture.nativeElement as HTMLElement;

    expect(api.organizations).toHaveBeenCalledOnce();
    expect(host.textContent).toContain('Pendiente de configuración');
    expect(host.textContent).toContain('Cerrada');
    expect(host.textContent).not.toContain('Activar');
    component.changeStatus(pendingOrganization);
    expect(api.changeOrganizationStatus).not.toHaveBeenCalled();
  });

  it('creates a PendingSetup organization and loads full details before editing', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;

    component.openNewOrganization();
    component.organizationForm.setValue({
      legalName: ' Naac Foods S.A.S. ',
      commercialName: ' Naac ',
      taxIdentifier: ' 900123456 ',
      timeZoneId: ' America/Bogota ',
    });
    component.saveOrganization();

    expect(api.createOrganization).toHaveBeenCalledWith({
      legalName: 'Naac Foods S.A.S.',
      commercialName: 'Naac',
      taxIdentifier: '900123456',
      timeZoneId: 'America/Bogota',
    });
    expect(component.organizationNotice()).toContain('Pendiente de configuración');

    component.editOrganization(pendingOrganization);
    expect(api.organization).toHaveBeenCalledWith('organization-1');
    expect(component.organizationForm.getRawValue()).toEqual({
      legalName: 'Naac Foods',
      commercialName: '',
      taxIdentifier: '900123456',
      timeZoneId: 'America/Bogota',
    });
    component.organizationForm.patchValue({ commercialName: 'Naac Restaurants' });
    component.saveOrganization();
    expect(api.updateOrganizationSettings).toHaveBeenCalledWith('organization-1', {
      legalName: 'Naac Foods',
      commercialName: 'Naac Restaurants',
      taxIdentifier: '900123456',
      timeZoneId: 'America/Bogota',
    });
  });

  it('suspends active organizations and reactivates suspended ones without a Closed action', async () => {
    const suspended = { ...pendingOrganization, status: 'Suspended' as const };
    const api = createApi({
      organizations: vi.fn(() => of([activeOrganization, suspended])),
      changeOrganizationStatus: vi.fn((id: string, status: string) => of({
        ...pendingOrganization,
        organizationId: id,
        status: status as 'Active' | 'Suspended',
      })),
    });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;

    component.changeStatus(activeOrganization);
    expect(api.changeOrganizationStatus).toHaveBeenLastCalledWith('organization-1', 'Suspended');
    component.changeStatus(suspended);
    expect(api.changeOrganizationStatus).toHaveBeenLastCalledWith('organization-1', 'Active');
    component.changeStatus({ ...pendingOrganization, status: 'Closed' });
    expect(api.changeOrganizationStatus).toHaveBeenCalledTimes(2);
  });

  it('creates, copies, and renews invitation links only in current component memory', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.manageInvitations(pendingOrganization);
    expect(api.ownerInvitations).toHaveBeenCalledWith('organization-1');

    component.invitationForm.setValue({
      email: 'owner@example.test',
      displayName: 'Owner',
    });
    component.createInvitation();
    expect(api.createOwnerInvitation).toHaveBeenCalledWith('organization-1', {
      email: 'owner@example.test',
      displayName: 'Owner',
    });
    expect(component.latestInvitation()?.acceptanceUrl).toContain('token=short-lived');
    expect(component.invitationNotice()).toContain('renovó');

    const previousClipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });
    await component.copyAcceptanceUrl();
    expect(writeText).toHaveBeenCalledWith(component.latestInvitation()?.acceptanceUrl);
    expect(component.copyNotice()).toContain('Enlace copiado');
    if (previousClipboard) {
      Object.defineProperty(navigator, 'clipboard', previousClipboard);
    } else {
      Reflect.deleteProperty(navigator, 'clipboard');
    }

    component.renewInvitation(expiredInvitation);
    expect(api.createOwnerInvitation).toHaveBeenLastCalledWith('organization-1', {
      email: 'owner@example.test',
      displayName: 'Owner',
    });
    component.closeInvitations();
    expect(component.latestInvitation()).toBeNull();
  });

  it('requires confirmation before revoking a pending invitation', async () => {
    const pending = { ...expiredInvitation, status: 'Pending' as const };
    const api = createApi({ ownerInvitations: vi.fn(() => of([pending])) });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.manageInvitations(pendingOrganization);

    component.requestRevocation(pending);
    expect(component.pendingRevocation()).toEqual(pending);
    expect(api.revokeOwnerInvitation).not.toHaveBeenCalled();
    component.confirmRevocation();
    expect(api.revokeOwnerInvitation).toHaveBeenCalledWith('organization-1', 'invitation-1');
    expect(component.invitationNotice()).toContain('revocó');
  });

  it('surfaces 401, 403, and 409 organization errors explicitly', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    const permissionDenied = vi.fn();
    component.permissionDenied.subscribe(permissionDenied);

    api.organizations.mockImplementation(() => throwError(() =>
      new HttpErrorResponse({ status: 403 })));
    component.loadOrganizations();
    expect(component.organizationsError()).toContain('No tienes permiso');
    expect(permissionDenied).toHaveBeenCalledOnce();

    api.createOrganization.mockImplementation(() => throwError(() => new HttpErrorResponse({
      status: 409,
      error: { error: 'La organización cambió durante la operación.' },
    })));
    component.openNewOrganization();
    component.organizationForm.setValue({
      legalName: 'Naac Foods',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });
    component.saveOrganization();
    expect(component.organizationActionError()).toBe('La organización cambió durante la operación.');

    api.organizations.mockImplementation(() => throwError(() =>
      new HttpErrorResponse({ status: 401 })));
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    component.loadOrganizations();
    expect(navigate).toHaveBeenCalledWith('/login');
    expect(component.organizationsError()).toContain('Tu sesión terminó');
  });
});
