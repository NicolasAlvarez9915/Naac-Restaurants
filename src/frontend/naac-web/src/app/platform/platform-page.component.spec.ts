import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { PlatformApiService } from './platform-api.service';
import { PlatformPageComponent } from './platform-page.component';

const city = {
  cityId: 'city-1',
  countryCode: 'CO',
  departmentName: 'Cundinamarca',
  name: 'Bogotá',
  officialCode: null,
  status: 'Active' as const,
  createdAtUtc: '2026-01-01T00:00:00Z',
  updatedAtUtc: '2026-01-01T00:00:00Z',
};

function createApi(overrides: Record<string, unknown> = {}) {
  return {
    effectivePermissions: vi.fn(() => of(['cities.manage'])),
    cities: vi.fn(() => of([])),
    organizations: vi.fn(() => of([])),
    organization: vi.fn(() => of({
      organizationId: 'organization-1',
      legalName: 'Naac Foods',
      commercialName: null,
      taxIdentifier: null,
      timeZoneId: 'America/Bogota',
      status: 'PendingSetup' as const,
      createdAtUtc: '2026-01-01T00:00:00Z',
      updatedAtUtc: '2026-01-01T00:00:00Z',
    })),
    ownerInvitations: vi.fn(() => of([])),
    administrators: vi.fn(() => of([])),
    adminInvitations: vi.fn(() => of([])),
    createCity: vi.fn(() => of(city)),
    updateCity: vi.fn(() => of(city)),
    changeCityStatus: vi.fn(() => of({ ...city, status: 'Inactive' })),
    auditEvents: vi.fn((filters: { page?: number } = {}) => of({
      page: filters.page ?? 1,
      pageSize: 25,
      totalCount: 0,
      items: [],
    })),
    ...overrides,
  };
}

async function createPage(api: ReturnType<typeof createApi>) {
  TestBed.configureTestingModule({
    imports: [PlatformPageComponent],
    providers: [
      provideRouter([]),
      { provide: PlatformApiService, useValue: api },
    ],
  });
  const fixture = TestBed.createComponent(PlatformPageComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

describe('PlatformPageComponent', () => {
  beforeEach(() => TestBed.resetTestingModule());

  it('only displays the city section when the user has only cities.manage', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const host = fixture.nativeElement as HTMLElement;

    expect(host.querySelector('#cities-heading')?.textContent).toContain('Ciudades');
    expect(host.querySelector('#audit-heading')).toBeNull();
    expect(api.cities).toHaveBeenCalledOnce();
    expect(api.auditEvents).not.toHaveBeenCalled();
  });

  it('creates a city and reloads the list', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.openNewCity();
    component.cityForm.setValue({
      countryCode: 'CO',
      departmentName: 'Cundinamarca',
      name: 'Bogotá',
      officialCode: '',
    });

    component.saveCity();

    expect(api.createCity).toHaveBeenCalledWith({
      countryCode: 'CO',
      departmentName: 'Cundinamarca',
      name: 'Bogotá',
      officialCode: null,
    });
    expect(api.cities).toHaveBeenCalledTimes(2);
    expect(component.cityNotice()).toContain('creada');
    expect(component.showCityEditor()).toBe(false);
  });

  it('updates city fields without changing status and can activate or deactivate separately', async () => {
    const api = createApi({ cities: vi.fn(() => of([city])) });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.editCity(city);
    component.cityForm.patchValue({ name: 'Bogotá D.C.' });
    component.saveCity();

    expect(api.updateCity).toHaveBeenCalledWith('city-1', {
      countryCode: 'CO',
      departmentName: 'Cundinamarca',
      name: 'Bogotá D.C.',
      officialCode: null,
    });
    expect(component.cityNotice()).toContain('actualizada');

    component.toggleCityStatus(city);

    expect(api.changeCityStatus).toHaveBeenCalledWith('city-1', 'Inactive');
    expect(component.cities()[0].status).toBe('Inactive');
  });

  it('removes a city from the visible results when a status filter no longer matches', async () => {
    const api = createApi({ cities: vi.fn(() => of([city])) });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.cityFilterForm.controls.status.setValue('Active');
    component.cities.set([city]);

    component.toggleCityStatus(city);

    expect(api.changeCityStatus).toHaveBeenCalledWith('city-1', 'Inactive');
    expect(component.cities()).toEqual([]);
  });

  it('applies and clears city filters', async () => {
    const api = createApi();
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.cityFilterForm.setValue({
      countryCode: 'CO',
      status: 'Active',
      search: 'Bogotá',
    });

    component.applyCityFilters();

    expect(api.cities).toHaveBeenLastCalledWith({
      countryCode: 'CO',
      status: 'Active',
      search: 'Bogotá',
    });
    component.clearCityFilters();
    expect(api.cities).toHaveBeenLastCalledWith({
      countryCode: undefined,
      status: undefined,
      search: undefined,
    });
  });

  it('shows city conflicts without clearing the entered form values', async () => {
    const api = createApi({
      createCity: vi.fn(() => throwError(() => new HttpErrorResponse({
        status: 409,
        error: { error: 'Ya existe una ciudad con esos datos.' },
      }))),
    });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    component.openNewCity();
    component.cityForm.setValue({
      countryCode: 'CO',
      departmentName: 'Antioquia',
      name: 'Medellín',
      officialCode: '05001',
    });

    component.saveCity();

    expect(component.cityActionError()).toBe('Ya existe una ciudad con esos datos.');
    expect(component.cityForm.getRawValue()).toEqual({
      countryCode: 'CO',
      departmentName: 'Antioquia',
      name: 'Medellín',
      officialCode: '05001',
    });
  });

  it('paginates audit independently from city permission', async () => {
    const api = createApi({
      effectivePermissions: vi.fn(() => of(['platform.audit.read'])),
      auditEvents: vi.fn((filters: { page?: number } = {}) => of({
        page: filters.page ?? 1,
        pageSize: 25,
        totalCount: 30,
        items: [],
      })),
    });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;

    expect(component.canManageCities()).toBe(false);
    expect(component.canReadAudit()).toBe(true);
    expect(api.cities).not.toHaveBeenCalled();
    expect(api.auditEvents).toHaveBeenCalledWith(expect.objectContaining({ page: 1, pageSize: 25 }));
    component.nextAuditPage();

    expect(api.auditEvents).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2, pageSize: 25 }));
    expect(component.auditPage()).toBe(2);
  });

  it('allows organizations.manage by itself and keeps other sections independent', async () => {
    const api = createApi({
      effectivePermissions: vi.fn(() => of(['organizations.manage'])),
    });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    const host = fixture.nativeElement as HTMLElement;

    expect(component.canManageOrganizations()).toBe(true);
    expect(component.canManageCities()).toBe(false);
    expect(component.canReadAudit()).toBe(false);
    expect(host.querySelector('#organizations-heading')?.textContent).toContain('Organizaciones');
    expect(host.querySelector('#cities-heading')).toBeNull();
    expect(host.querySelector('#audit-heading')).toBeNull();
    expect(api.organizations).toHaveBeenCalledOnce();
    expect(api.cities).not.toHaveBeenCalled();
    expect(api.auditEvents).not.toHaveBeenCalled();
  });

  it('revokes only city access when cities returns 403', async () => {
    const api = createApi({
      effectivePermissions: vi.fn(() => of(['cities.manage', 'platform.audit.read'])),
      cities: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 403 }))),
      auditEvents: vi.fn(() => of({
        page: 1,
        pageSize: 25,
        totalCount: 0,
        items: [],
      })),
    });
    const fixture = await createPage(api);
    const component = fixture.componentInstance;
    const host = fixture.nativeElement as HTMLElement;

    expect(component.canManageCities()).toBe(false);
    expect(component.canReadAudit()).toBe(true);
    expect(host.querySelector('#cities-heading')).toBeNull();
    expect(host.querySelector('#audit-heading')).not.toBeNull();
    expect(component.sectionAccessError()).toContain('denegó el acceso');
  });
});
