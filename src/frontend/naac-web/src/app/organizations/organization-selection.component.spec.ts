import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';
import { PlatformApiService } from '../platform/platform-api.service';
import { OrganizationSelectionComponent } from './organization-selection.component';

describe('OrganizationSelectionComponent', () => {
  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [{
        provide: PlatformApiService,
        useValue: { effectivePermissions: () => of([]) },
      }],
    });
  });

  it('shows platform administration with permission even when there are no organizations', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthApiService, useValue: { getOrganizations: () => of([]) } },
      ],
    });
    TestBed.overrideProvider(PlatformApiService, {
      useValue: { effectivePermissions: () => of(['cities.manage']) },
    });
    TestBed.inject(SessionService).currentUser.set({
      userId: 'platform-admin',
      email: 'platform@example.test',
      displayName: 'Platform Admin',
    });

    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();

    const host = fixture.nativeElement as HTMLElement;
    expect(host.querySelector('a[href="/platform"]')?.textContent)
      .toContain('Administración de plataforma');
    expect(host.querySelector('a[href="/organization-registration"]')).toBeNull();
    expect(host.querySelector('.organization-list')).toBeNull();
  });

  it('hides platform administration without effective platform permissions', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthApiService, useValue: { getOrganizations: () => of([]) } },
      ],
    });
    TestBed.inject(SessionService).currentUser.set({
      userId: 'platform-admin',
      email: 'platform@example.test',
      displayName: 'Platform Admin',
    });

    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/platform"]')).toBeNull();
  });

  it('offers another organization to an authenticated non-platform administrator', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthApiService, useValue: { getOrganizations: () => of([]) } },
      ],
    });
    TestBed.overrideProvider(PlatformApiService, {
      useValue: { effectivePermissions: () => of([]) },
    });
    TestBed.inject(SessionService).currentUser.set({
      userId: 'organization-owner',
      email: 'owner@example.test',
      displayName: 'Owner',
    });

    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement)
      .querySelector('a[href="/organization-registration"]')?.textContent)
      .toContain('Registrar otra organización');
  });

  it('offers role administration only for organizations the user can manage', async () => {
    const api = {
      getOrganizations: vi.fn(() =>
        of([
          { organizationId: 'org-1', legalName: 'Managed', commercialName: null },
          { organizationId: 'org-2', legalName: 'Member only', commercialName: null },
          { organizationId: 'org-3', legalName: 'Branch', commercialName: null },
        ]),
      ),
      getEffectivePermissions: vi.fn((organizationId: string) =>
        of(
          organizationId === 'org-1'
            ? [
                {
                  permissionKey: 'roles.manage',
                  scopeType: 'Organization',
                  resourceId: organizationId,
                },
              ]
            : organizationId === 'org-3'
              ? [{ permissionKey: 'branches.manage', scopeType: 'Branch', resourceId: 'branch-1' }]
              : [],
        ),
      ),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    const link = () =>
      (fixture.nativeElement as HTMLElement).querySelector('a[href="/organizations/roles"]');
    await fixture.whenStable();
    expect(link()).toBeNull();

    fixture.componentInstance.selectOrganization('org-1');
    await fixture.whenStable();
    expect(link()?.textContent).toContain('Administrar roles');

    fixture.componentInstance.selectOrganization('org-2');
    await fixture.whenStable();
    expect(link()).toBeNull();
    const management = () =>
      (fixture.nativeElement as HTMLElement).querySelector('a[href="/organizations/management"]');
    expect(management()).toBeNull();
    fixture.componentInstance.selectOrganization('org-3');
    await fixture.whenStable();
    expect(management()?.textContent).toContain('Administrar organización');
    expect(link()).toBeNull();
  });

  it('offers the KDS without requiring kitchen routing or order permissions', async () => {
    const api = {
      getOrganizations: vi.fn(() =>
        of([{ organizationId: 'org-kitchen', legalName: 'Kitchen', commercialName: null }]),
      ),
      getEffectivePermissions: vi.fn(() =>
        of([{
          permissionKey: 'kitchen.tickets.read',
          scopeType: 'Branch',
          resourceId: 'branch',
        }]),
      ),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();
    fixture.componentInstance.selectOrganization('org-kitchen');
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    expect(host.querySelector('a[href="/organizations/kitchen-board"]')?.textContent)
      .toContain('Tablero KDS');
    expect(host.querySelector('a[href="/organizations/kitchen"]')).toBeNull();
    expect(host.querySelector('a[href="/organizations/orders"]')).toBeNull();
  });

  it('offers tables only when tables.read is effective', async () => {
    const api = {
      getOrganizations: vi.fn(() =>
        of([
          { organizationId: 'org-other', legalName: 'Other', commercialName: null },
          { organizationId: 'org-tables', legalName: 'Tables', commercialName: null },
        ]),
      ),
      getEffectivePermissions: vi.fn((organizationId: string) =>
        of(
          organizationId === 'org-tables'
            ? [{ permissionKey: 'tables.read', scopeType: 'Branch', resourceId: 'branch' }]
            : [],
        ),
      ),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    expect(host.querySelector('a[href="/organizations/tables"]')).toBeNull();

    fixture.componentInstance.selectOrganization('org-tables');
    await fixture.whenStable();
    expect(host.querySelector('a[href="/organizations/tables"]')?.textContent)
      .toContain('Mesas y cuentas');
    expect(host.querySelector('a[href="/organizations/orders"]')).toBeNull();
  });

  it('offers cash when any cash permission is effective at branch scope', async () => {
    const api = {
      getOrganizations: vi.fn(() =>
        of([{ organizationId: 'org-cash', legalName: 'Cash', commercialName: null }]),
      ),
      getEffectivePermissions: vi.fn(() =>
        of([{
          permissionKey: 'cash.close_with_difference',
          scopeType: 'Branch',
          resourceId: 'branch',
        }]),
      ),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    await fixture.whenStable();
    fixture.componentInstance.selectOrganization('org-cash');
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement)
      .querySelector('a[href="/organizations/cash"]')?.textContent)
      .toContain('Caja');
  });
});
