import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { KitchenRoutingPageComponent } from './kitchen-routing-page.component';

const api = `${environment.apiBaseUrl}/api`;
const branchContextUrl = `${api}/organizations/org/kitchen/context`;
const branchUrl = `${api}/organizations/org/restaurants/restaurant/branches/branch/kitchen`;
const routingContextUrl = `${branchUrl}/routing-context`;
const station = {
  stationId: 'station',
  code: 'HOT',
  name: 'Caliente',
  isActive: true,
  isDefault: true,
  displayOrder: 0,
  version: 'AQIDBAUGBwg=',
};
const routingContext = {
  stations: [
    station,
    {
      stationId: 'inactive-station',
      code: 'OLD',
      name: 'Cerrada',
      isActive: false,
      isDefault: false,
      displayOrder: 1,
      version: 'CAkKCwwNDg8=',
    },
  ],
  routes: [
    {
      routeId: 'route',
      stationId: 'station',
      productId: 'product',
      categoryId: null,
      version: 'AQIDBAUGBwg=',
    },
  ],
  categories: [{ categoryId: 'category', name: 'Almuerzos', status: 'Active', displayOrder: 0 }],
  products: [{ productId: 'product', categoryId: 'category', name: 'Sopa', status: 'Inactive', displayOrder: 0 }],
};

describe('Configuración de estaciones y rutas', () => {
  let fixture: ComponentFixture<KitchenRoutingPageComponent>;
  let http: HttpTestingController;
  let host: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(SessionService).selectedOrganizationId.set('org');
    fixture = TestBed.createComponent(KitchenRoutingPageComponent);
    host = fixture.nativeElement;
  });

  afterEach(() => {
    vi.restoreAllMocks();
    http.verify();
  });

  function load() {
    fixture.detectChanges();
    http.expectOne(branchContextUrl).flush([
      {
        restaurantId: 'restaurant',
        name: 'Centro',
        isActive: true,
        branches: [{ branchId: 'branch', name: 'Norte', isActive: true }],
      },
    ]);
    http.expectOne(routingContextUrl).flush(routingContext);
    fixture.detectChanges();
  }

  function button(label: string, index = 0) {
    const matches = Array.from(host.querySelectorAll('button'))
      .filter((item) => item.textContent?.trim() === label);
    expect(matches[index], label).toBeDefined();
    return matches[index];
  }

  it('lists inactive configuration and labels routes to inactive catalog items', () => {
    load();
    expect(host.textContent).toContain('Cerrada');
    expect(host.textContent).toContain('Inactiva');
    expect(host.textContent).toContain('Producto: Sopa (inactivo)');
    expect(host.textContent).toContain('Caliente');
  });

  it('sends rowversion and keeps edits after 409 until an explicit reload is confirmed', () => {
    load();
    button('Editar').click();
    fixture.detectChanges();
    const codeInputs = host.querySelectorAll<HTMLInputElement>('input[maxlength="40"]');
    codeInputs[1].value = 'HOT-EDIT';
    codeInputs[1].dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Guardar estación').click();
    fixture.detectChanges();

    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const update = http.expectOne({ method: 'PUT', url: `${branchUrl}/stations/station` });
    expect(update.request.body).toEqual({
      code: 'HOT-EDIT',
      name: 'Caliente',
      displayOrder: 0,
      isActive: true,
      isDefault: true,
      expectedVersion: station.version,
    });
    expect(update.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    update.flush(
      { error: 'Otro cambio coincidió con el tuyo.' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(codeInputs[1].value).toBe('HOT-EDIT');
    expect(host.textContent).toContain('Otro cambio coincidió con el tuyo.');

    const confirm = vi.fn().mockReturnValue(false);
    vi.stubGlobal('confirm', confirm);
    button('Recargar versión y reemplazar el formulario').click();
    fixture.detectChanges();
    expect(confirm).toHaveBeenCalledOnce();
    http.expectNone(routingContextUrl);
    expect(codeInputs[1].value).toBe('HOT-EDIT');

    confirm.mockReturnValue(true);
    button('Recargar versión y reemplazar el formulario').click();
    fixture.detectChanges();
    const reload = http.expectOne(routingContextUrl);
    reload.flush({
      ...routingContext,
      stations: [{ ...station, code: 'HOT-CURRENT', version: 'EBESExQVFhc=' }],
    });
    fixture.detectChanges();
    expect(host.querySelectorAll<HTMLInputElement>('input[maxlength="40"]')[1].value)
      .toBe('HOT-CURRENT');
    expect(host.textContent).toContain('Se cargó la versión actual del servidor.');
  });

  it('requires confirmation before deleting a route', () => {
    load();
    const confirm = vi.fn().mockReturnValue(false);
    vi.stubGlobal('confirm', confirm);
    button('Eliminar').click();
    fixture.detectChanges();
    expect(confirm).toHaveBeenCalledOnce();
    http.expectNone(`${api}/auth/antiforgery`);

    confirm.mockReturnValue(true);
    button('Eliminar').click();
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const deletion = http.expectOne({ method: 'DELETE', url: `${branchUrl}/routes/route` });
    expect(deletion.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    deletion.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();
    http.expectOne(routingContextUrl).flush({ ...routingContext, routes: [] });
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Producto: Sopa (inactivo)');
  });
});
