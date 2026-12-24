import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { BranchEditorComponent } from './branch-editor.component';
import { ManagementPageComponent } from './management-page.component';
import { managementGuard } from './management.guard';

const auth = `${environment.apiBaseUrl}/api/auth`;
const base = `${environment.apiBaseUrl}/api/organizations/org`;
const permissions = `${auth}/organizations/org/effective-permissions`;
const organization = { organizationId: 'org', legalName: 'Negocio', commercialName: null };
const settings = {
  legalName: 'Negocio',
  commercialName: null,
  taxIdentifier: null,
  timeZoneId: 'America/Bogota',
};
const restaurant = { restaurantId: 'rest', name: 'Centro', isActive: true };
const branch = {
  branchId: 'branch',
  restaurantId: 'rest',
  restaurantName: 'Centro',
  restaurantActive: true,
  name: 'Norte',
  address: 'Calle 1',
  timeZoneId: null,
  cityId: 'city',
  cityName: 'Fonseca',
  isActive: true,
  history: [
    {
      cityName: 'Fonseca',
      validFromUtc: '2026-12-23T22:00:00Z',
      validToUtc: null,
      reason: 'Asignación inicial',
    },
  ],
};
const grant = (permissionKey: string, scopeType = 'Organization') => ({
  permissionKey,
  scopeType,
  resourceId: scopeType === 'Organization' ? 'org' : 'branch',
});

@Component({ template: '' })
class GuardTarget {}

describe('Administración de organización', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ManagementPageComponent>;
  let page: ManagementPageComponent;
  const text = () => (fixture.nativeElement as HTMLElement).textContent!;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'manage', canActivate: [managementGuard], component: GuardTarget },
          { path: 'organizations', component: GuardTarget },
        ]),
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const session = TestBed.inject(SessionService);
    session.organizations.set([organization]);
    session.selectOrganization('org');
  });

  afterEach(() => http.verify());

  function start() {
    fixture = TestBed.createComponent(ManagementPageComponent);
    page = fixture.componentInstance;
    fixture.detectChanges();
    expect(text()).toContain('Cargando datos');
  }

  function write(method: string, path: string) {
    http.expectOne(`${auth}/antiforgery`).flush({ requestToken: 'test' });
    const request = http.expectOne({ method, url: `${base}/${path}` });
    expect(request.request.withCredentials).toBe(true);
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('test');
    return request;
  }

  it.each([
    ['branches.manage', 'Branch', '/manage'],
    ['restaurants.manage', 'Branch', '/organizations'],
    ['organization.settings.manage', 'Restaurant', '/organizations'],
    ['roles.manage', 'Organization', '/organizations'],
  ])('guard checks %s at %s', async (key, scope, expected) => {
    const harness = await RouterTestingHarness.create();
    const navigation = harness.navigateByUrl('/manage');
    const session = await vi.waitFor(() => http.expectOne(`${auth}/session`));
    session.flush({ userId: 'user' });
    http.expectOne(`${auth}/organizations`).flush([organization]);
    http.expectOne(permissions).flush([grant(key, scope)]);
    await navigation;
    expect(TestBed.inject(Router).url).toBe(expected);
  });

  it('loads only allowed sections and does not grant restaurant creation to a restaurant manager', async () => {
    start();
    http.expectOne(permissions).flush([grant('restaurants.manage', 'Restaurant')]);
    http.expectOne(`${base}/restaurants`).flush([restaurant]);
    await fixture.whenStable();
    expect(text()).toContain('Centro');
    expect(text()).not.toContain('Ajustes');
    expect(text()).not.toContain('Sucursales');
    expect(text()).not.toContain('Crear restaurante');
  });

  it('saves settings without organizationId or status and refreshes the name', async () => {
    start();
    http.expectOne(permissions).flush([grant('organization.settings.manage')]);
    http.expectOne(`${base}/settings`).flush(settings);
    page.settingsForm.controls.legalName.setValue('Razón nueva');
    page.saveSettings();
    const put = write('PUT', 'settings');
    expect(put.request.body).toEqual({
      legalName: 'Razón nueva',
      commercialName: '',
      taxIdentifier: '',
      timeZoneId: 'America/Bogota',
    });
    put.flush(null);
    http.expectOne(permissions).flush([grant('organization.settings.manage')]);
    http.expectOne(`${base}/settings`).flush({ ...settings, legalName: 'Razón nueva' });
    await fixture.whenStable();
    expect(text()).toContain('Razón nueva');
    expect(text()).toContain('Ajustes guardados');
  });

  it.each([
    [400, 'Revisa los datos'],
    [401, 'Tu sesión terminó'],
    [403, 'No tienes permiso'],
    [404, 'ya no está disponible'],
    [409, 'Hay sucursales activas'],
  ])('keeps the edited name and status on HTTP %i', async (status, message) => {
    start();
    http.expectOne(permissions).flush([grant('restaurants.manage')]);
    http.expectOne(`${base}/restaurants`).flush([restaurant]);
    await fixture.whenStable();
    page.openRestaurant(restaurant);
    page.restaurantForm.setValue({ name: 'Nuevo', isActive: false });
    page.saveRestaurant();
    const put = write('PUT', 'restaurants/rest');
    expect(put.request.body).toEqual({ name: 'Nuevo', isActive: false });
    put.flush(status === 409 ? { error: message } : {}, { status, statusText: 'Error' });
    await fixture.whenStable();
    expect(text()).toContain(message);
    expect(page.restaurantForm.getRawValue()).toEqual({ name: 'Nuevo', isActive: false });
    expect(page.restaurantEditor()).not.toBeNull();
    expect(page.saving()).toBe(false);
  });

  it('creates a restaurant and reloads the visible list', async () => {
    start();
    http.expectOne(permissions).flush([grant('restaurants.manage')]);
    http.expectOne(`${base}/restaurants`).flush([]);
    await fixture.whenStable();
    expect(text()).toContain('No hay restaurantes');
    page.openRestaurant(null);
    page.restaurantForm.controls.name.setValue('Centro');
    page.saveRestaurant();
    const post = write('POST', 'restaurants');
    expect(post.request.body).toEqual({ name: 'Centro', isActive: true });
    post.flush({ restaurantId: 'rest' });
    http.expectOne(permissions).flush([grant('restaurants.manage')]);
    http.expectOne(`${base}/restaurants`).flush([restaurant]);
    await fixture.whenStable();
    expect(text()).toContain('Centro');
    expect(text()).toContain('Restaurante guardado');
  });

  async function editBranch(creating: boolean) {
    start();
    http
      .expectOne(permissions)
      .flush([grant('branches.manage', creating ? 'Restaurant' : 'Branch')]);
    http.expectOne(`${base}/branches`).flush({
      parents: creating ? [restaurant] : [],
      items: creating ? [] : [branch],
    });
    await fixture.whenStable();
    if (!creating) {
      expect(text()).not.toContain('Crear sucursal');
      expect(text()).toContain('Asignación inicial');
    }
    page.openBranch(creating ? null : branch);
    await fixture.whenStable();
    const editor: BranchEditorComponent = fixture.debugElement.query(
      By.directive(BranchEditorComponent),
    ).componentInstance;
    editor.search.setValue('Ca');
    const lookup = await vi.waitFor(() => http.expectOne(`${base}/branches/city-options?q=Ca`));
    lookup.flush([{ cityId: 'dest', label: 'Cali' }]);
    editor.form.controls.cityId.setValue('dest');
    await fixture.whenStable();
    return editor;
  }

  it('creates a branch only under the selected parent and does not send tenant or parent in body', async () => {
    const editor = await editBranch(true);
    expect(text()).not.toContain('Motivo de la mudanza');
    editor.form.patchValue({ name: 'Nueva', address: 'Calle 2', restaurantId: 'rest' });
    editor.submit();
    const post = write('POST', 'restaurants/rest/branches');
    expect(post.request.body).toEqual({
      name: 'Nueva',
      address: 'Calle 2',
      timeZoneId: '',
      cityId: 'dest',
      reason: null,
      isActive: true,
    });
    post.flush({ branchId: 'new' });
    http.expectOne(permissions).flush([grant('branches.manage')]);
    http.expectOne(`${base}/branches`).flush({ parents: [restaurant], items: [branch] });
    await fixture.whenStable();
    expect(text()).toContain('Sucursal guardada');
  });

  it('requires a move reason, keeps the parent fixed and preserves input after a conflict', async () => {
    const editor = await editBranch(false);
    expect(text()).toContain('Motivo de la mudanza');
    editor.form.controls.reason.setValue('  ');
    editor.submit();
    http.expectNone(`${auth}/antiforgery`);
    editor.form.patchValue({ reason: ' Traslado ', isActive: false });
    editor.submit();
    const put = write('PUT', 'branches/branch');
    expect(put.request.body).toEqual({
      name: 'Norte',
      address: 'Calle 1',
      timeZoneId: '',
      cityId: 'dest',
      reason: 'Traslado',
      isActive: false,
    });
    put.flush({ error: 'Revisa el historial.' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    expect(text()).toContain('Revisa el historial.');
    expect(editor.form.controls.cityId.value).toBe('dest');
    expect(editor.form.controls.reason.value).toBe(' Traslado ');
  });
});
