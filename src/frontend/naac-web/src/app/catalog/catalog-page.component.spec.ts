import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { CatalogPageComponent } from './catalog-page.component';
import { DefinitionsComponent } from './definitions.component';
import { PricesComponent } from './prices.component';
import { hasCatalogAccess } from './catalog.guard';

const api = `${environment.apiBaseUrl}/api`;
const org = `${api}/organizations/org`;
const context = `${org}/catalog/context`;
const restaurant = `${org}/restaurants/r`;
const admin = `${restaurant}/catalog`;
const sale = `${restaurant}/branches/b/catalog`;
const product = `${sale}/products/p`;
const item = {
  name: 'Combo',
  productId: 'p',
  categoryId: 'c',
  categoryName: 'Menú',
  isActive: true,
  displayOrder: 0,
};
const category = {
  categoryId: 'c',
  name: 'Menú',
  description: null,
  isActive: true,
  displayOrder: 0,
};
const branch = {
  branchId: 'b',
  name: 'Centro',
  canRead: false,
  canManagePrices: false,
  canManageAvailability: false,
};
const parent = { restaurantId: 'r', name: 'Marca', canManageProducts: false, branches: [branch] };

describe('Catálogo', () => {
  let fixture: ComponentFixture<CatalogPageComponent>;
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
    fixture = TestBed.createComponent(CatalogPageComponent);
    host = fixture.nativeElement;
    fixture.detectChanges();
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    http.verify();
  });

  function open(permission: keyof typeof branch | 'canManageProducts') {
    http
      .expectOne(context)
      .flush([
        permission === 'canManageProducts'
          ? { ...parent, canManageProducts: true, branches: [] }
          : { ...parent, branches: [{ ...branch, [permission]: true }] },
      ]);
    fixture.detectChanges();
  }
  function write(url: string, method = 'PUT') {
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test' });
    const req = http.expectOne({ url, method });
    expect(req.request.withCredentials).toBe(true);
    expect(req.request.headers.get('X-XSRF-TOKEN')).toBe('test');
    return req;
  }
  function click(label: string) {
    const button = Array.from(host.querySelectorAll('button')).find(
      (b) => b.textContent.trim() === label,
    );
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  }
  function definitions() {
    http.expectOne(`${admin}/categories`).flush([category]);
    http.expectOne(`${admin}/products`).flush([item]);
    http.expectOne(`${admin}/modifier-groups`).flush([]);
    fixture.detectChanges();
    return fixture.debugElement
      .query(By.directive(DefinitionsComponent))
      .injector.get(DefinitionsComponent);
  }
  function prices() {
    open('canManagePrices');
    http
      .expectOne(`${sale}/price-products`)
      .flush([{ ...item, isEnabled: false, availabilityStatus: 'Available' }]);
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Disponibilidad');
    const panel = fixture.debugElement
      .query(By.directive(PricesComponent))
      .injector.get(PricesComponent);
    panel.choose('p');
    return panel;
  }
  function history(id?: string) {
    http.expectOne(`${product}/prices`).flush(
      JSON.stringify({
        variants: [{ name: 'Grande', productVariantId: 'v', isActive: false }],
        history: id
          ? [
              {
                priceId: id,
                amount: 45.5,
                productVariantId: null,
                validFromUtc: '2026-01-01T00:00:00Z',
                validToUtc: null,
              },
            ]
          : [],
      }),
    );
    http.expectOne(`${product}/option-prices`).flush(
      JSON.stringify({
        options: [
          {
            name: 'Pan',
            modifierGroupId: 'g',
            modifierOptionId: 'o',
            groupName: 'Extras',
            isActive: true,
            groupActive: true,
          },
        ],
        history: [],
      }),
    );
    fixture.detectChanges();
  }

  it('oculta la navegación sin permisos de catálogo aplicables', () => {
    http.expectOne(context).flush({}, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();
    expect(host.textContent).toContain('No tienes permiso');
    expect(host.querySelector('select')).toBeNull();
    const grant = {
      permissionKey: 'catalog.products.manage',
      scopeType: 'Branch' as const,
      resourceId: 'b',
    };
    expect(hasCatalogAccess([grant])).toBe(false);
    expect(hasCatalogAccess([{ ...grant, permissionKey: 'catalog.prices.manage' }])).toBe(true);
  });

  it('muestra solo la venta retornada y descarta el contexto al cambiar de organización', () => {
    open('canRead');
    http
      .expectOne(sale)
      .flush(
        '{"categories":[{"categoryId":"c","name":"Menú","products":[{"productId":"p","name":"Combo","baseAmount":99999999999999999.99,"variants":[],"modifierGroups":[]}]}]}',
      );
    fixture.detectChanges();
    expect(host.textContent).toContain('COP 99.999.999.999.999.999,99');
    expect(host.textContent).not.toContain('Precios');
    TestBed.inject(SessionService).selectedOrganizationId.set('other');
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Combo');
    http
      .expectOne(`${api}/organizations/other/catalog/context`)
      .flush({}, { status: 404, statusText: 'Not found' });
    fixture.detectChanges();
    expect(host.textContent).toContain('ya no está disponible');
  });

  it('crea un producto sin componentes y edita una categoría con DTO estricto', () => {
    open('canManageProducts');
    const panel = definitions();
    click('Productos');
    click('Crear producto');
    const draft = panel.editor()!;
    draft.name = ' Combo ';
    draft.categoryId = 'c';
    panel.save(draft);
    const req = write(`${admin}/products`, 'POST');
    expect(req.request.body).toEqual({
      name: 'Combo',
      categoryId: 'c',
      description: null,
      isActive: true,
      displayOrder: 0,
    });
    req.flush({ productId: 'p' });
    definitions();
    click('Categorías');
    click('Editar');
    panel.editor()!.name = 'Almuerzo';
    panel.save(panel.editor()!);
    const edit = write(`${admin}/categories/c`);
    expect(edit.request.body).toEqual({
      name: 'Almuerzo',
      description: null,
      displayOrder: 0,
      isActive: true,
    });
    edit.flush({ error: 'Revisa el nombre' }, { status: 400, statusText: 'Bad request' });
    fixture.detectChanges();
    expect(host.textContent).toContain('Revisa el nombre');
    expect(panel.editor()?.name).toBe('Almuerzo');
  });

  it('cambia de sucursal sin reutilizar capacidades ni respuestas pendientes', () => {
    http.expectOne(context).flush([
      {
        ...parent,
        branches: [
          { ...branch, canManagePrices: true },
          { ...branch, branchId: 'south', name: 'Sur', canRead: true },
        ],
      },
    ]);
    fixture.detectChanges();
    const pending = http.expectOne(`${sale}/price-products`);
    const selector = host.querySelectorAll('select')[1];
    selector.selectedIndex = 1;
    selector.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(pending.cancelled).toBe(true);
    http.expectOne(`${restaurant}/branches/south/catalog`).flush('{"categories":[]}');
    fixture.detectChanges();
    expect(host.textContent).toContain('Solo consulta');
    expect(host.textContent).not.toContain('Precios');
  });

  it('aplica filtros de categoría y estado al listado de productos', async () => {
    open('canManageProducts');
    definitions();
    click('Productos');
    await fixture.whenStable();
    const filters = host.querySelectorAll('app-definitions select');
    for (const [i, query] of ['categoryId=c', 'categoryId=c&isActive=false'].entries()) {
      const filter = filters[i] as HTMLSelectElement;
      filter.selectedIndex = i + 1;
      filter.dispatchEvent(new Event('change'));
      http.expectOne(`${admin}/categories`).flush([category]);
      http.expectOne(`${admin}/products?${query}`).flush([]);
      http.expectOne(`${admin}/modifier-groups`).flush([]);
      fixture.detectChanges();
    }
    expect(host.textContent).toContain('Sin productos para estos filtros');
  });

  it('edita la asociación producto-grupo sin enviar los IDs dentro del cuerpo', () => {
    open('canManageProducts');
    const panel = definitions();
    click('Productos');
    click('Variantes y grupos');
    http.expectOne(`${admin}/products/p/variants`).flush([]);
    http
      .expectOne(`${admin}/products/p/modifier-groups`)
      .flush([
        {
          productId: 'p',
          modifierGroupId: 'g',
          minimumSelections: 0,
          maximumSelections: 1,
          displayOrder: 3,
        },
      ]);
    fixture.detectChanges();
    click('Editar regla');
    const rule = panel.rule()!;
    rule.minimumSelections = 2;
    panel.saveRule(rule);
    expect(panel.request.error()).toContain('mínimo');
    rule.maximumSelections = 3;
    panel.saveRule(rule);
    const req = write(`${admin}/products/p/modifier-groups/g`);
    expect(req.request.body).toEqual({
      minimumSelections: 2,
      maximumSelections: 3,
      displayOrder: 3,
    });
    req.flush(
      { error: 'No hay suficientes opciones activas.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(panel.rule()?.minimumSelections).toBe(2);
  });

  it('conserva la activación de variante ante precios faltantes', () => {
    vi.stubGlobal('confirm', () => true);
    open('canManageProducts');
    const panel = definitions();
    click('Productos');
    click('Variantes y grupos');
    http
      .expectOne(`${admin}/products/p/variants`)
      .flush([{ name: 'Grande', productVariantId: 'v', isActive: false, displayOrder: 1 }]);
    http.expectOne(`${admin}/products/p/modifier-groups`).flush([]);
    fixture.detectChanges();
    click('Editar');
    panel.editor()!.isActive = true;
    panel.save(panel.editor()!);
    write(`${admin}/products/p/variants/v`).flush({}, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(host.textContent).toContain('Prepara precios');
    expect(panel.editor()?.isActive).toBe(true);
  });

  it('solo configura con disponibilidad y explica una publicación incompleta', () => {
    vi.stubGlobal('confirm', vi.fn().mockReturnValueOnce(false).mockReturnValue(true));
    open('canManageAvailability');
    const flush = (branchProductId: string | null) => {
      http.expectOne(`${sale}/products`).flush([
        {
          ...item,
          branchProductId,
          categoryActive: true,
          isEnabled: false,
          availabilityStatus: 'Available',
        },
      ]);
      fixture.detectChanges();
    };
    flush(null);
    click('Configurar sin publicar');
    http.expectNone(`${api}/auth/antiforgery`);
    click('Configurar sin publicar');
    const create = write(product, 'POST');
    expect(create.request.body).toEqual({});
    create.flush({});
    flush('bp');
    click('Publicar');
    const req = write(product);
    expect(req.request.body).toEqual({ isEnabled: true, availabilityStatus: 'Available' });
    req.flush({}, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(host.textContent).toContain('opciones activas');
    expect(host.textContent).toContain('Sin publicar');
  });

  it('envía cero como primer precio y evita el doble envío', () => {
    const panel = prices();
    history();
    panel.amount = '0';
    panel.save();
    panel.save();
    const req = write(`${product}/prices/base`);
    expect(JSON.parse(req.request.body)).toEqual({ amount: 0, expectedPriceId: null });
    req.flush({});
    history('first');
    expect(host.textContent).toContain('COP 45,50');
  });

  it('un 409 conserva la entrada y exige recargar la versión antes de reintentar', async () => {
    prices();
    history('old');
    await fixture.whenStable();
    const field = host.querySelector<HTMLInputElement>('input[name=amount]')!;
    field.value = '99999999999999999,99';
    field.dispatchEvent(new Event('input'));
    click('Guardar precio');
    const req = write(`${product}/prices/base`);
    expect(req.request.body).toContain('"amount":99999999999999999.99');
    expect(JSON.parse(req.request.body).expectedPriceId).toBe('old');
    req.flush({}, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(host.textContent).toContain('Recarga el precio');
    click('Recargar precio vigente');
    history('new');
    expect(field.value).toBe('99999999999999999,99');
    click('Guardar precio');
    const retry = write(`${product}/prices/base`);
    expect(JSON.parse(retry.request.body).expectedPriceId).toBe('new');
    retry.flush({});
    history('saved');
  });

  it.each(['prices/variants/v', 'modifier-groups/g/options/o/price'])(
    'permite preparar %s y conserva datos ante fallo de red',
    (path) => {
      const panel = prices();
      history();
      panel.selectTarget(path);
      panel.amount = '0.001';
      panel.save();
      expect(panel.request.error()).toContain('dos decimales');
      panel.amount = '10,50';
      panel.save();
      const req = write(`${product}/${path}`);
      expect(JSON.parse(req.request.body)).toEqual({ amount: 10.5, expectedPriceId: null });
      req.error(new ProgressEvent('error'));
      expect(panel.request.error()).toContain('conexión');
      expect(panel.amount).toBe('10,50');
    },
  );
});
