import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { InventoryPageComponent } from './inventory-page.component';
import { InventoryItemsComponent } from './inventory-items.component';
import { InventoryOperationsComponent } from './inventory-operations.component';
import { InventoryTransfersComponent } from './inventory-transfers.component';
import { RecipesComponent } from './recipes.component';
import { hasInventoryAccess } from './inventory.guard';

const api = `${environment.apiBaseUrl}/api`;
const root = `${api}/organizations/org`;
const context = `${root}/inventory/context`;
const items = `${root}/inventory/items`;
const product = `${root}/restaurants/r/inventory/products/p`;
const recipes = `${product}/recipes`;
const branchInventory = `${root}/restaurants/r/branches/branch/inventory`;
const empty = { canReadItems: false, canManageItems: false, items: [], units: [], restaurants: [] };
const g = { unitOfMeasureId: 'g', name: 'Gramo', symbol: 'g', code: 'G', dimension: 'Mass' };
const kg = { ...g, unitOfMeasureId: 'kg', code: 'KG', name: 'Kilogramo' };
const ea = { ...g, unitOfMeasureId: 'ea', code: 'EA', name: 'Unidad', dimension: 'Count' };
const flour = {
  inventoryItemId: 'i',
  name: 'Harina',
  itemKind: 'Ingredient',
  baseUnit: g,
  units: [
    { ...g, baseQuantityPerUnit: 1 },
    { ...kg, baseQuantityPerUnit: 1000 },
  ],
  canUseForDirectStock: false,
};
const bread = {
  ...flour,
  name: 'Pan',
  inventoryItemId: 'b',
  itemKind: 'FinishedGood',
  baseUnit: ea,
  units: [{ ...ea, baseQuantityPerUnit: 1 }],
  canUseForDirectStock: true,
};
const restaurant = {
  restaurantId: 'r',
  name: 'Centro',
  canManageRecipes: true,
  recipeItems: [flour, bread],
  products: [{ productId: 'p', name: 'Menú', isActive: true }],
};
const article = {
  ...flour,
  description: 'Integral',
  baseUnitOfMeasureId: 'g',
  isActive: true,
  baseUnit: { ...g, baseQuantityPerUnit: 1, isActive: true },
  units: [{ ...kg, baseQuantityPerUnit: 1000, isActive: true }],
};
const draft = {
  inventoryRecipeId: 'd',
  version: 'v1',
  versionNumber: 1,
  name: 'Masa',
  status: 'Draft',
};
const tracking = { trackingMode: 'NotTracked', directInventoryItemId: null, version: null };

describe('Configuración de inventario', () => {
  let fixture: ComponentFixture<InventoryPageComponent>;
  let host: HTMLElement;
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    vi.stubGlobal(
      'confirm',
      vi.fn(() => true),
    );
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(SessionService).selectedOrganizationId.set('org');
    fixture = TestBed.createComponent(InventoryPageComponent);
    host = fixture.nativeElement;
    fixture.detectChanges();
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    http.verify();
  });
  function open(
    data: object,
    transferPage: { items: object[]; nextCursor: string | null } = {
      items: [],
      nextCursor: null,
    },
  ) {
    http.expectOne(context).flush(JSON.stringify({ ...empty, ...data }));
    fixture.detectChanges();
    const branches = (data as { branches?: ReturnType<typeof operationalBranch>[] }).branches ?? [];
    const branch = branches[0];
    if (branch && (branch.canReadInventory || branch.canRecordMovements)) {
      const url = `${api}/organizations/org/restaurants/${branch.restaurantId}/branches/${branch.branchId}/inventory/transfers?limit=50`;
      http.expectOne(url).flush(JSON.stringify(transferPage));
      fixture.detectChanges();
    }
  }
  function write(url: string, method = 'PUT') {
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test' });
    const req = http.expectOne({ url, method });
    expect(req.request.headers.get('X-XSRF-TOKEN')).toBe('test');
    expect(req.request.withCredentials).toBe(true);
    return req;
  }
  function editor(): InventoryItemsComponent {
    return fixture.debugElement.query(By.directive(InventoryItemsComponent)).componentInstance;
  }
  function operations(): InventoryOperationsComponent {
    return fixture.debugElement.query(By.directive(InventoryOperationsComponent)).componentInstance;
  }
  function transferComponent(): InventoryTransfersComponent {
    return fixture.debugElement.query(By.directive(InventoryTransfersComponent)).componentInstance;
  }
  function click(label: string) {
    const button = Array.from(host.querySelectorAll('button')).find(
      (b) => b.textContent.trim() === label,
    );
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  }
  function setupRecipes(versions: object[] = []): RecipesComponent {
    open({ restaurants: [restaurant] });
    http.expectOne(`${product}/tracking`).flush(tracking);
    http.expectOne(recipes).flush(versions);
    fixture.detectChanges();
    return fixture.debugElement.query(By.directive(RecipesComponent)).componentInstance;
  }
  it('no eleva permisos de sucursal o de artículos por restaurante', () => {
    http.expectOne(context).flush({}, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();
    expect(host.textContent).toContain('No tienes permiso');
    const grant = {
      resourceId: 'r',
      permissionKey: 'recipes.manage',
      scopeType: 'Restaurant',
    } as const;
    expect(hasInventoryAccess([grant])).toBe(true);
    expect(hasInventoryAccess([{ ...grant, scopeType: 'Branch' }])).toBe(false);
    expect(hasInventoryAccess([{ ...grant, permissionKey: 'inventory.read' }])).toBe(false);
    expect(
      hasInventoryAccess([
        { ...grant, permissionKey: 'inventory.record_movement', scopeType: 'Organization' },
      ]),
    ).toBe(true);
  });
  it('muestra artículos y conversiones sin acciones de escritura', () => {
    open({ canReadItems: true, items: [article] });
    expect(host.textContent).toContain('Harina');
    expect(host.textContent).toContain('1000 G');
    expect(host.textContent).not.toContain('Editar');
    expect(host.textContent).not.toContain('Nuevo artículo');
  });
  it('permite completar el formulario desde el DOM y muestra errores de red', async () => {
    open({ canManageItems: true, units: [g] });
    click('Nuevo artículo');
    await fixture.whenStable();
    const name = host.querySelector<HTMLInputElement>('input[name=name]')!;
    name.value = 'Harina';
    name.dispatchEvent(new Event('input'));
    const select = host.querySelector<HTMLSelectElement>('select[name=base]')!;
    select.selectedIndex = 1;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Guardar');
    const req = write(items, 'POST');
    expect(req.request.body.name).toBe('Harina');
    req.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay conexión');
    expect(name.value).toBe('Harina');
  });
  it('permite crear sin lectura y bloquea el doble envío', () => {
    open({ canManageItems: true, units: [ea] });
    expect(host.textContent).toContain('no tienes permiso de lectura');
    const c = editor();
    c.edit();
    c.name = 'Pan';
    c.kind = 'FinishedGood';
    c.unitId = 'ea';
    c.save();
    c.save();
    const req = write(items, 'POST');
    expect(req.request.body).toEqual({
      name: 'Pan',
      description: null,
      itemKind: 'FinishedGood',
      baseUnitOfMeasureId: 'ea',
    });
    req.flush({ inventoryItemId: 'b' });
    open({ canManageItems: true, units: [ea] });
    expect(host.textContent).toContain('Cambios guardados');
  });
  const inactiveBase = { ...article, baseUnit: { ...article.baseUnit, isActive: false } };
  it('conserva la base inactiva al inactivar y bloquea la reactivación con esa base', async () => {
    const data = { canManageItems: true, canReadItems: true, items: [inactiveBase], units: [] };
    open(data);
    click('Editar artículo');
    await fixture.whenStable();
    const base = host.querySelector<HTMLSelectElement>('select[name=base]')!;
    expect(base.value).toBe('g');
    expect(base.options[base.selectedIndex].textContent).toMatch(/Gramo.*Inactiva/);
    expect(host.textContent).toContain('La unidad base está inactiva');
    expect(host.querySelector<HTMLButtonElement>('button[type=submit]')!.disabled).toBe(true);
    host.querySelector<HTMLInputElement>('input[name=active]')!.click();
    fixture.detectChanges();
    click('Guardar');
    const req = write(`${items}/i`);
    expect(req.request.body).toMatchObject({ baseUnitOfMeasureId: 'g', isActive: false });
    req.flush({ inventoryItemId: 'i' });
    open({ ...data, items: [{ ...inactiveBase, isActive: false }] });
    click('Editar artículo');
    await fixture.whenStable();
    host.querySelector<HTMLInputElement>('input[name=active]')!.click();
    fixture.detectChanges();
    expect(host.textContent).toContain('La unidad base está inactiva');
    expect(host.querySelector<HTMLButtonElement>('button[type=submit]')!.disabled).toBe(true);
    editor().save();
    http.expectNone(`${api}/auth/antiforgery`);
    http.expectNone(`${items}/i`);
  });
  it('no ofrece la base inactiva del artículo editado al crear otro', async () => {
    open({ canManageItems: true, canReadItems: true, items: [inactiveBase], units: [kg] });
    click('Editar artículo');
    click('Cancelar');
    click('Nuevo artículo');
    await fixture.whenStable();
    const base = host.querySelector<HTMLSelectElement>('select[name=base]')!;
    expect(Array.from(base.options, (option) => option.value)).toEqual(['', 'kg']);
    const c = editor();
    c.name = 'Otro';
    c.unitId = 'g';
    c.save();
    http.expectNone(`${api}/auth/antiforgery`);
    c.unitId = 'kg';
    expect(c.valid()).toBe(true);
  });
  it('conserva la edición al rechazar un cambio a una base activa', () => {
    open({ canManageItems: true, canReadItems: true, items: [inactiveBase], units: [kg] });
    const c = editor();
    click('Editar artículo');
    c.name = 'Editada';
    c.unitId = 'kg';
    c.save();
    const req = write(`${items}/i`);
    expect(req.request.body.isActive).toBe(true);
    req.flush({ error: 'El artículo tiene referencias.' }, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(host.textContent).toContain('tiene referencias');
    expect(c.name).toBe('Editada');
    expect(c.unitId).toBe('kg');
  });
  it('filtra unidades por dimensión y envía factores sin redondear', () => {
    open({
      canReadItems: true,
      canManageItems: true,
      items: [{ ...article, units: [] }],
      units: [g, kg, ea],
    });
    const c = editor();
    const row = c.context().items[0];
    c.configure(row);
    expect(c.alternatives(row)).toEqual([kg]);
    c.unitId = 'kg';
    c.factor = '0,0000001';
    expect(c.valid()).toBe(false);
    c.factor = '9999999999,999999';
    c.save();
    const req = write(`${items}/i/units`, 'POST');
    expect(req.request.body).toContain('"baseQuantityPerUnit":9999999999.999999');
    req.flush({}, { status: 400, statusText: 'Invalid' });
    expect(c.factor).toBe('9999999999,999999');
  });
  it('confirma inactivación y conserva factores históricos de nueve decimales', () => {
    http.expectOne(context).flush(
      JSON.stringify({
        ...empty,
        canManageItems: true,
        canReadItems: true,
        items: [article],
        units: [g, kg],
      }).replace('"baseQuantityPerUnit":1000', '"baseQuantityPerUnit":9876543210.123456789'),
    );
    fixture.detectChanges();
    const c = editor();
    click('Editar conversión');
    c.active = false;
    vi.stubGlobal(
      'confirm',
      vi.fn(() => false),
    );
    c.save();
    http.expectNone(`${api}/auth/antiforgery`);
    vi.stubGlobal(
      'confirm',
      vi.fn(() => true),
    );
    c.save();
    const req = write(`${items}/i/units/kg`);
    expect(req.request.body).toBe('{"isActive":false,"baseQuantityPerUnit":9876543210.123456789}');
    req.flush({}, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();
    expect(host.textContent).toContain('No tienes permiso');
  });
  it('no consulta productos fuera del contexto ni con selector vacío', () => {
    open({
      restaurants: [
        { ...restaurant, canManageRecipes: false },
        { ...restaurant, restaurantId: 'empty', products: [] },
      ],
    });
    expect(host.textContent).toContain('no tiene productos');
    expect(host.querySelectorAll('option')).toHaveLength(1);
  });
  it('cancela cargas de otro restaurante y descarta selecciones al cambiar organización', () => {
    open({ restaurants: [restaurant, { ...restaurant, restaurantId: 'other', products: [] }] });
    const pending = http.expectOne(`${product}/tracking`);
    const list = http.expectOne(recipes);
    fixture.componentInstance.select(fixture.componentInstance.restaurants()[1]);
    fixture.detectChanges();
    expect(pending.cancelled && list.cancelled).toBe(true);
    TestBed.inject(SessionService).selectedOrganizationId.set('next');
    fixture.detectChanges();
    http
      .expectOne(`${api}/organizations/next/inventory/context`)
      .flush(JSON.stringify({ ...empty, canReadItems: true }));
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Centro');
    expect(host.textContent).toContain('No hay artículos');
  });
  it('usa solo recipeItems para seguimiento directo y conserva el modo en 409', () => {
    const c = setupRecipes();
    expect(host.textContent).not.toContain('Artículos y unidades');
    c.mode = 'RecipeTracked';
    expect(c.validTracking()).toBe(false);
    c.mode = 'DirectStock';
    c.directId = 'i';
    expect(c.validTracking()).toBe(false);
    c.directId = 'b';
    c.saveTracking();
    const req = write(`${product}/tracking`);
    expect(req.request.body).toEqual({
      trackingMode: 'DirectStock',
      directInventoryItemId: 'b',
      expectedVersion: null,
    });
    req.flush({ error: 'Versión anterior' }, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(c.directId).toBe('b');
    expect(host.textContent).toContain('Recargar estado');
  });
  it('guarda cantidades exactas y activa con la versión devuelta por líneas', () => {
    const c = setupRecipes();
    c.name = 'Masa';
    c.create();
    write(recipes, 'POST').flush(draft);
    c.add();
    const l = c.lines[0];
    c.choose(l, 'i');
    expect(l.unitOfMeasureId).toBe('g');
    l.unitOfMeasureId = 'kg';
    l.quantity = '0';
    expect(c.validLines()).toBe(false);
    l.quantity = '9999999999999,999999';
    c.saveLines();
    const req = write(`${recipes}/d/lines`);
    expect(req.request.body).toContain('"quantity":9999999999999.999999');
    expect(JSON.parse(req.request.body).expectedVersion).toBe('v1');
    req.flush({ ...draft, version: 'v2' });
    c.activate();
    const activate = write(`${recipes}/d/activate`, 'POST');
    expect(activate.request.body).toEqual({ expectedVersion: 'v2' });
    const active = { ...draft, status: 'Active', version: 'v3' };
    activate.flush(active);
    http
      .expectOne(`${product}/tracking`)
      .flush({ ...tracking, trackingMode: 'RecipeTracked', version: 't' });
    http.expectOne(recipes).flush([active]);
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Guardar líneas');
    expect(c.mode).toBe('RecipeTracked');
  });
  it('mantiene las líneas en conflicto hasta recarga explícita del detalle', () => {
    const c = setupRecipes([draft]);
    c.open('d');
    const line = { inventoryItemId: 'i', unitOfMeasureId: 'g', quantity: 1, displayOrder: 0 };
    http.expectOne(`${recipes}/d`).flush(JSON.stringify({ recipe: draft, lines: [line] }));
    c.lines[0].quantity = '3.5';
    c.dirty = true;
    c.saveLines();
    write(`${recipes}/d/lines`).flush(
      { error: 'Actualiza la versión' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(c.lines[0].quantity).toBe('3.5');
    expect(host.textContent).toContain('Actualiza la versión');
    c.reload();
    http.expectOne(`${product}/tracking`).flush(tracking);
    const changed = { ...draft, version: 'v2' };
    http.expectOne(recipes).flush([changed]);
    http.expectOne(`${recipes}/d`).flush(JSON.stringify({ recipe: changed, lines: [line] }));
    expect(c.selected?.version).toBe('v2');
    expect(c.lines[0].quantity).toBe('1');
  });
  const operationalBranch = (overrides: object = {}) => ({
    branchId: 'branch',
    branchName: 'Centro',
    restaurantId: 'r',
    restaurantName: 'Restaurante',
    canReadInventory: false,
    canRecordMovements: false,
    canCorrectCounts: false,
    recordableItems: [
      {
        ...flour,
        baseUnit: g,
        units: [
          { ...g, baseQuantityPerUnit: 1 },
          { ...kg, baseQuantityPerUnit: 1000 },
        ],
      },
    ],
    ...overrides,
  });
  const transferHeader = (
    status = 'Draft',
    sourceBranchId = 'branch',
    destinationBranchId = 'dest',
    version = 'AQIDBAUGBwg=',
    inventoryTransferId = 't1',
  ) => ({
    inventoryTransferId,
    sourceBranchId,
    destinationBranchId,
    status,
    reasonCode: 'RESTOCK',
    reasonText: null,
    version,
    createdAtUtc: '2026-01-01T10:00:00Z',
    createdByUserId: 'user',
    dispatchedAtUtc: status === 'Draft' ? null : '2026-01-01T11:00:00Z',
    dispatchedByUserId: status === 'Draft' ? null : 'user',
    receivedAtUtc: status === 'Received' ? '2026-01-01T12:00:00Z' : null,
    receivedByUserId: status === 'Received' ? 'user' : null,
    cancelledAtUtc: status === 'Cancelled' ? '2026-01-01T12:00:00Z' : null,
    cancelledByUserId: status === 'Cancelled' ? 'user' : null,
  });
  const transferLine = (
    inventoryTransferLineId = 'line-1',
    inventoryItemId = 'i',
    requestedBaseQuantity: string | number = '3.500001',
    dispatchedBaseQuantity: string | number | null = null,
    receivedBaseQuantity: string | number | null = null,
    discrepancyCode: string | null = null,
    discrepancyText: string | null = null,
  ) => ({
    inventoryTransferLineId,
    inventoryItemId,
    requestedBaseQuantity,
    dispatchedBaseQuantity,
    receivedBaseQuantity,
    discrepancyCode,
    discrepancyText,
  });
  const transferDetail = (transfer = transferHeader(), lines = [transferLine()]) => ({
    transfer,
    lines,
    history: [
      {
        fromStatus: null,
        toStatus: 'Draft',
        changedAtUtc: '2026-01-01T10:00:00Z',
        changedByUserId: 'user',
        reasonCode: transfer.reasonCode,
        reasonText: transfer.reasonText,
      },
    ],
  });
  const destinationBranch = (overrides: object = {}) =>
    operationalBranch({
      branchId: 'dest',
      branchName: 'Norte',
      restaurantId: 'r2',
      restaurantName: 'Restaurante Norte',
      canReadInventory: true,
      canRecordMovements: true,
      recordableItems: [
        { ...flour, baseUnit: g, units: [{ ...g, baseQuantityPerUnit: 1 }] },
        { ...bread, baseUnit: ea, units: [{ ...ea, baseQuantityPerUnit: 1 }] },
      ],
      ...overrides,
    });
  it('consulta solo balances autorizados y pagina el ledger por cursor', () => {
    open({ branches: [operationalBranch({ canReadInventory: true })] });
    const balanceUrl = `${branchInventory}/balances`;
    const balanceResponse = [
      {
        inventoryItemId: 'i',
        name: 'Harina',
        baseUnit: { unitOfMeasureId: 'g', code: 'G', name: 'Gramo', symbol: 'g' },
        onHandBaseQuantity: 123.000001,
        availableBaseQuantity: 123.000001,
      },
    ];
    http.expectOne(balanceUrl).flush(JSON.stringify(balanceResponse));
    fixture.detectChanges();
    expect(host.textContent).toContain('Físico: 123.000001 g');
    expect(host.textContent).toContain('Disponible: 123.000001 g');
    click('Ver movimientos');
    const first = http.expectOne(`${branchInventory}/items/i/movements?limit=50`);
    first.flush(
      JSON.stringify({
        items: [
          {
            inventoryMovementId: 'm1',
            branchId: 'branch',
            inventoryItemId: 'i',
            movementType: 'PurchaseReceipt',
            direction: 'Inbound',
            enteredQuantity: 2.123456,
            enteredUnitOfMeasureId: 'kg',
            baseQuantity: 2123.456,
            reasonCode: 'PURCHASE_RECEIPT',
            reasonText: null,
            inventoryTransferLineId: null,
            occurredAtUtc: '2026-01-01T10:00:00Z',
            actorUserId: 'u',
          },
        ],
        nextCursor: 'm1',
      }),
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('Recepción de compra');
    expect(host.textContent).toContain('2.123456 KG');
    expect(host.textContent).toContain('2123.456');
    click('Siguiente página');
    const next = http.expectOne(`${branchInventory}/items/i/movements?limit=50&cursor=m1`);
    next.flush(JSON.stringify({ items: [], nextCursor: null }));
    fixture.detectChanges();
    expect(operations().ledger).toHaveLength(1);
  });
  it('no consulta saldos ni lista administrativa al usuario que solo registra', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    http.expectNone(`${branchInventory}/balances`);
    http.expectNone(items);
    expect(host.textContent).toContain('Registrar movimiento manual');
    expect(host.textContent).not.toContain('Físico:');
    expect(host.textContent).not.toContain('Ver movimientos');
    expect(host.querySelector('select[name=movementItem]')).not.toBeNull();
  });
  it('valida motivos y solo ofrece corrección de conteo con su capacidad', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    const c = operations();
    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '1';
    c.chooseType('WasteSpoilage');
    expect(c.direction).toBe('Outbound');
    expect(c.typeOptions).not.toContain('CountCorrection');
    expect(c.valid()).toBe(false);
    c.reasonText = 'Producto vencido';
    expect(c.valid()).toBe(true);
    c.chooseType('Other');
    expect(c.flexibleDirection).toBe(true);
    c.direction = 'Outbound';
    c.reasonText = 'x'.repeat(501);
    expect(c.valid()).toBe(false);
    fixture.componentInstance.load(true);
    http.expectOne(context).flush(
      JSON.stringify({
        ...empty,
        branches: [operationalBranch({ canRecordMovements: true, canCorrectCounts: true })],
      }),
    );
    fixture.detectChanges();
    expect(operations().typeOptions).toContain('CountCorrection');
  });
  it('solo envía movimientos permitidos con dirección y código de motivo correspondientes', () => {
    open({
      branches: [operationalBranch({ canRecordMovements: true, canCorrectCounts: true })],
    });
    const c = operations();
    expect(c.typeOptions).toEqual([
      'InitialStock',
      'PurchaseReceipt',
      'ProductionConsumption',
      'WasteSpoilage',
      'Damage',
      'SupplierReturn',
      'Other',
      'CountCorrection',
    ]);
    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '2';
    c.chooseType('ProductionConsumption');
    expect(c.direction).toBe('Outbound');
    c.submit();
    const production = write(`${branchInventory}/movements`, 'POST');
    expect(production.request.body).toContain('"movementType":"ProductionConsumption"');
    expect(production.request.body).toContain('"direction":"Outbound"');
    expect(production.request.body).toContain('"reasonCode":"PRODUCTION_CONSUMPTION"');
    production.flush({});

    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '1';
    c.chooseType('CountCorrection');
    c.direction = 'Outbound';
    c.reasonText = 'Conteo físico';
    c.submit();
    const correction = write(`${branchInventory}/movements`, 'POST');
    expect(correction.request.body).toContain('"movementType":"CountCorrection"');
    expect(correction.request.body).toContain('"direction":"Outbound"');
    expect(correction.request.body).toContain('"reasonCode":"COUNT_CORRECTION"');
    correction.flush({});
  });
  it('envía decimal exacto y reutiliza idempotencyKey ante un resultado de red incierto', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    const c = operations();
    c.itemId = 'i';
    c.unitId = 'kg';
    c.quantity = '9999999999999,123456';
    c.chooseType('Other');
    c.direction = 'Inbound';
    c.reasonText = 'Ajuste documentado';
    c.submit();
    const first = write(`${branchInventory}/movements`, 'POST');
    const firstBody = first.request.body as string;
    expect(firstBody).toContain('"quantity":9999999999999.123456');
    const key = JSON.parse(firstBody).idempotencyKey;
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay conexión');
    c.submit();
    const retry = write(`${branchInventory}/movements`, 'POST');
    expect(retry.request.body).toBe(firstBody);
    retry.flush({});
    fixture.detectChanges();
    expect(c.quantity).toBe('');
    expect(key).toBeTruthy();
    http.expectNone(`${branchInventory}/balances`);
    http.expectNone(items);
  });
  it('genera una clave de idempotencia nueva al cambiar el payload después de un error incierto', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    const c = operations();
    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '1';
    c.chooseType('Other');
    c.reasonText = 'Ajuste';
    c.submit();
    const first = write(`${branchInventory}/movements`, 'POST');
    const firstKey = JSON.parse(first.request.body as string).idempotencyKey;
    first.error(new ProgressEvent('error'));

    c.quantity = '2';
    c.submit();
    const changed = write(`${branchInventory}/movements`, 'POST');
    const changedBody = changed.request.body as string;
    expect(JSON.parse(changedBody).idempotencyKey).not.toBe(firstKey);
    expect(changedBody).toContain('"quantity":2');
    changed.flush({});
  });
  it('bloquea el cambio de organización y conserva el movimiento mientras el POST está pendiente', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    const c = operations();
    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '3.25';
    c.chooseType('Other');
    c.reasonText = 'Ajuste de apertura';
    c.submit();
    const post = write(`${branchInventory}/movements`, 'POST');
    const body = post.request.body as string;
    expect(JSON.parse(body).idempotencyKey).toBeTruthy();
    fixture.detectChanges();

    const organizationLink = Array.from(host.querySelectorAll('a')).find((link) =>
      link.textContent?.includes('Cambiar organización'),
    )!;
    expect(fixture.componentInstance.saving()).toBe(true);
    expect(organizationLink.hasAttribute('href')).toBe(false);
    expect(organizationLink.getAttribute('aria-disabled')).toBe('true');
    expect(c.itemId).toBe('i');
    expect(c.quantity).toBe('3.25');
    c.submit();
    expect(post.cancelled).toBe(false);

    post.flush({});
    fixture.detectChanges();
    expect(fixture.componentInstance.saving()).toBeFalsy();
    expect(organizationLink.getAttribute('href')).toBe('/organizations');
    expect(organizationLink.getAttribute('aria-disabled')).not.toBe('true');
    expect(c.quantity).toBe('');
  });
  it('muestra errores 400/403/409 sin borrar el formulario ni reenviar automáticamente', () => {
    open({ branches: [operationalBranch({ canRecordMovements: true })] });
    const c = operations();
    c.itemId = 'i';
    c.unitId = 'g';
    c.quantity = '1';
    c.chooseType('Other');
    c.reasonText = 'Ajuste';
    for (const [status, message] of [
      [400, 'Solicitud inválida'],
      [403, 'Prohibido'],
      [404, 'No encontrado'],
      [409, 'Conflicto'],
    ] as const) {
      c.submit();
      const req = write(`${branchInventory}/movements`, 'POST');
      req.flush({ error: message }, { status, statusText: message });
      fixture.detectChanges();
      expect(c.quantity).toBe('1');
      expect(host.querySelector('[role=alert]')?.textContent?.trim()).toBeTruthy();
      http.expectNone(`${branchInventory}/movements`);
    }
  });
  it('lista y pagina transferencias para lectura, resuelve nombres y mantiene detalle solo lectura', () => {
    const source = operationalBranch({ canReadInventory: true, recordableItems: [] });
    const first = transferHeader();
    const second = transferHeader('InTransit', 'branch', 'dest', 'BQIDBAUGBwg=', 't2');
    open({ branches: [source, destinationBranch()] }, { items: [first], nextCursor: 'page-1' });
    http.expectOne(`${branchInventory}/balances`).flush('[]');
    click('Siguiente página');
    http
      .expectOne(`${branchInventory}/transfers?limit=50&cursor=page-1`)
      .flush(JSON.stringify({ items: [second], nextCursor: null }));
    fixture.detectChanges();
    expect(host.textContent).toContain('Borrador');
    expect(host.textContent).toContain('En tránsito');
    expect(host.textContent).toContain('Restaurante Norte · Norte');

    click('Ver detalle');
    http.expectOne(`${branchInventory}/transfers/t1`).flush(JSON.stringify(transferDetail(first)));
    fixture.detectChanges();
    expect(host.textContent).toContain('Solicitada: 3.500001');
    expect(host.textContent).toContain('i');
    expect(host.textContent).toContain('Historial');
    expect(host.textContent).not.toContain('Nueva transferencia');
    expect(host.textContent).not.toContain('Editar líneas');
    expect(host.textContent).not.toContain('Cancelar transferencia');
    expect(host.textContent).not.toContain('Despachar');
    expect(host.textContent).not.toContain('Recibir transferencia');
  });
  it('no consulta transferencias para una sucursal sin permiso de lectura ni registro', () => {
    open({ branches: [operationalBranch()] });
    http.expectNone(`${branchInventory}/transfers?limit=50`);
    expect(host.textContent).not.toContain('Transferencias entre sucursales');
  });
  it('crea borrador entre restaurantes con cantidades exactas y bloquea navegación durante el POST', () => {
    const source = operationalBranch({ canRecordMovements: true });
    open({ branches: [source, destinationBranch()] });
    const c = transferComponent();
    c.beginCreate();
    c.destinationBranchId = 'dest';
    c.reasonCode = 'OTHER';
    c.reasonText = 'Reposición inicial';
    c.draftLines = [{ inventoryItemId: 'i', quantity: '9999999999999,123456' }];
    expect(c.validCreate()).toBe(true);
    c.createTransfer();
    const post = write(`${branchInventory}/transfers`, 'POST');
    const body = post.request.body as string;
    expect(body).toContain('"destinationBranchId":"dest"');
    expect(body).toContain('"reasonCode":"OTHER"');
    expect(body).toContain('"requestedBaseQuantity":9999999999999.123456');
    expect(JSON.parse(body).reasonText).toBe('Reposición inicial');
    fixture.detectChanges();

    const organizationLink = Array.from(host.querySelectorAll('a')).find((link) =>
      link.textContent?.includes('Cambiar organización'),
    )!;
    expect(fixture.componentInstance.saving()).toBe(true);
    expect(organizationLink.hasAttribute('href')).toBe(false);
    expect(c.destinationBranchId).toBe('dest');
    expect(c.draftLines[0].quantity).toBe('9999999999999,123456');
    const branchSelect = host.querySelector<HTMLSelectElement>('select')!;
    branchSelect.selectedIndex = 1;
    fixture.componentInstance.changeBranch(branchSelect);
    expect(fixture.componentInstance.selectedBranch()?.branchId).toBe('branch');

    const created = transferHeader();
    post.flush(created);
    http
      .expectOne(`${branchInventory}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [created], nextCursor: null }));
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(JSON.stringify(transferDetail(created)));
    fixture.detectChanges();
    expect(fixture.componentInstance.saving()).toBe(false);
    expect(organizationLink.getAttribute('href')).toBe('/organizations');
    expect(c.creating).toBe(false);
    expect(c.currentTransfer?.inventoryTransferId).toBe('t1');
  });
  it('conserva edición y versión en un 409 y solo permite reintentar tras revisar el detalle actualizado', () => {
    const source = operationalBranch({ canRecordMovements: true });
    open(
      { branches: [source, destinationBranch()] },
      { items: [transferHeader()], nextCursor: null },
    );
    click('Ver detalle');
    const exactLine = transferLine('line-1', 'i', '9999999999999.123456');
    const rawDetail = JSON.stringify(transferDetail(transferHeader(), [exactLine])).replace(
      '"requestedBaseQuantity":"9999999999999.123456"',
      '"requestedBaseQuantity":9999999999999.123456',
    );
    http.expectOne(`${branchInventory}/transfers/t1`).flush(rawDetail);
    fixture.detectChanges();
    const c = transferComponent();
    expect(c.detail?.lines[0].requestedBaseQuantity).toBe('9999999999999.123456');
    c.startEditLines();
    c.draftLines[0].quantity = '9999999999999,123456';
    c.editLines();
    const stale = write(`${branchInventory}/transfers/t1/lines`, 'PUT');
    const staleBody = stale.request.body as string;
    expect(staleBody).toContain('"expectedVersion":"AQIDBAUGBwg="');
    expect(staleBody).toContain('"requestedBaseQuantity":9999999999999.123456');
    fixture.detectChanges();
    const organizationLink = Array.from(host.querySelectorAll('a')).find((link) =>
      link.textContent?.includes('Cambiar organización'),
    )!;
    expect(fixture.componentInstance.saving()).toBe(true);
    expect(organizationLink.hasAttribute('href')).toBe(false);
    const branchSelect = host.querySelector<HTMLSelectElement>('select')!;
    branchSelect.selectedIndex = 1;
    fixture.componentInstance.changeBranch(branchSelect);
    expect(fixture.componentInstance.selectedBranch()?.branchId).toBe('branch');
    stale.flush({ error: 'La versión cambió.' }, { status: 409, statusText: 'Conflict' });
    expect(fixture.componentInstance.saving()).toBe(false);

    const current = transferHeader('Draft', 'branch', 'dest', 'BQIDBAUGBwg=');
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(
        { error: 'Detalle temporalmente no disponible' },
        { status: 404, statusText: 'Not Found' },
      );
    fixture.detectChanges();
    expect(c.conflictAwaitingReview).toBe(true);
    expect(c.conflictDetailReady).toBe(false);
    expect(c.draftLines[0].quantity).toBe('9999999999999,123456');
    c.reviewConflict();
    expect(c.conflictAwaitingReview).toBe(true);
    c.editLines();
    http.expectNone(`${branchInventory}/transfers/t1/lines`);

    click('Reintentar detalle');
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(JSON.stringify(transferDetail(current, [transferLine()])));
    fixture.detectChanges();
    expect(c.conflictDetailReady).toBe(true);
    c.reviewConflict();
    c.editLines();
    const retry = write(`${branchInventory}/transfers/t1/lines`, 'PUT');
    expect(retry.request.body).toContain('"expectedVersion":"BQIDBAUGBwg="');
    retry.flush(JSON.stringify(transferHeader('Draft', 'branch', 'dest', 'CQIDBAUGBwg=')));
    http
      .expectOne(`${branchInventory}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [current], nextCursor: null }));
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(JSON.stringify(transferDetail(current, [transferLine()])));
    fixture.detectChanges();
    expect(c.editingLines).toBe(false);
  });
  it('despacha y cancela únicamente borradores enviando su expectedVersion', () => {
    const source = operationalBranch({ canRecordMovements: true });
    const draftToDispatch = transferHeader();
    const draftToCancel = transferHeader('Draft', 'branch', 'dest', 'AQIDBAUGBwg=', 't2');
    open(
      { branches: [source, destinationBranch()] },
      { items: [draftToDispatch, draftToCancel], nextCursor: null },
    );
    const c = transferComponent();
    c.openTransfer('t1');
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(JSON.stringify(transferDetail(draftToDispatch)));
    c.dispatchTransfer();
    const dispatch = write(`${branchInventory}/transfers/t1/dispatch`, 'POST');
    expect(JSON.parse(dispatch.request.body as string)).toEqual({
      expectedVersion: 'AQIDBAUGBwg=',
    });
    const inTransit = transferHeader('InTransit', 'branch', 'dest', 'BQIDBAUGBwg=');
    dispatch.flush(JSON.stringify(inTransit));
    http
      .expectOne(`${branchInventory}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [inTransit, draftToCancel], nextCursor: null }));
    http
      .expectOne(`${branchInventory}/transfers/t1`)
      .flush(JSON.stringify(transferDetail(inTransit)));
    fixture.detectChanges();
    expect(c.canEditDraft).toBe(false);

    c.openTransfer('t2');
    http
      .expectOne(`${branchInventory}/transfers/t2`)
      .flush(JSON.stringify(transferDetail(draftToCancel)));
    c.cancelTransfer();
    const cancel = write(`${branchInventory}/transfers/t2/cancel`, 'POST');
    expect(JSON.parse(cancel.request.body as string)).toEqual({
      expectedVersion: 'AQIDBAUGBwg=',
    });
    const cancelled = transferHeader('Cancelled', 'branch', 'dest', 'CQIDBAUGBwg=', 't2');
    cancel.flush(JSON.stringify(cancelled));
    http
      .expectOne(`${branchInventory}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [inTransit, cancelled], nextCursor: null }));
    http
      .expectOne(`${branchInventory}/transfers/t2`)
      .flush(JSON.stringify(transferDetail(cancelled)));
    fixture.detectChanges();
    expect(c.canEditDraft).toBe(false);
  });
  it('recibe todas las líneas una vez, acepta cero y exige código y detalle para OTHER', () => {
    const source = operationalBranch({ canRecordMovements: true });
    const destination = destinationBranch({ canReadInventory: false });
    const inTransit = transferHeader('InTransit', 'branch', 'dest', 'AQIDBAUGBwg=');
    open({ branches: [destination, source] }, { items: [inTransit], nextCursor: null });
    const url = `${root}/restaurants/r2/branches/dest/inventory`;
    const lines = [
      transferLine('line-1', 'i', '3.500001', '3.500001'),
      transferLine('line-2', 'b', '2.000002', '2.000002'),
    ];
    click('Ver detalle');
    http.expectOne(`${url}/transfers/t1`).flush(JSON.stringify(transferDetail(inTransit, lines)));
    fixture.detectChanges();
    const c = transferComponent();
    expect(c.canReceiveTransfer).toBe(true);
    c.startReceiving();
    c.receiptLines[0].receivedBaseQuantity = '0';
    c.receiptLines[0].discrepancyCode = 'SHORTAGE';
    c.receiptLines[1].receivedBaseQuantity = '2,000003';
    c.receiptLines[1].discrepancyCode = 'OTHER';
    expect(c.validReceipt()).toBe(false);
    c.receiptLines[1].discrepancyText = 'Diferencia de conteo';
    expect(c.validReceipt()).toBe(true);
    c.receiveTransfer();
    const receive = write(`${url}/transfers/t1/receive`, 'POST');
    const body = receive.request.body as string;
    expect(body).toContain('"expectedVersion":"AQIDBAUGBwg="');
    expect(body).toContain(
      '"inventoryTransferLineId":"line-1","receivedBaseQuantity":0,"discrepancyCode":"SHORTAGE"',
    );
    expect(body).toContain(
      '"inventoryTransferLineId":"line-2","receivedBaseQuantity":2.000003,"discrepancyCode":"OTHER","discrepancyText":"Diferencia de conteo"',
    );
    expect((body.match(/"inventoryTransferLineId"/g) ?? []).length).toBe(2);
    const received = transferHeader('Received', 'branch', 'dest', 'BQIDBAUGBwg=');
    receive.flush(JSON.stringify(received));
    http
      .expectOne(`${url}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [received], nextCursor: null }));
    http.expectOne(`${url}/transfers/t1`).flush(JSON.stringify(transferDetail(received, lines)));
    fixture.detectChanges();
    expect(c.canReceiveTransfer).toBe(false);
    expect(c.receiving).toBe(false);
  });
  it('conserva formulario al fallar la creación y no reintenta automáticamente', () => {
    open({
      branches: [operationalBranch({ canRecordMovements: true }), destinationBranch()],
    });
    const c = transferComponent();
    c.beginCreate();
    c.destinationBranchId = 'dest';
    c.draftLines = [{ inventoryItemId: 'i', quantity: '2.5' }];
    c.createTransfer();
    const request = write(`${branchInventory}/transfers`, 'POST');
    request.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(c.destinationBranchId).toBe('dest');
    expect(c.draftLines[0].quantity).toBe('2.5');
    expect(host.querySelector('[role=alert]')?.textContent).toContain('No hay conexión');
    http.expectNone(`${branchInventory}/transfers`);

    c.createTransfer();
    const invalid = write(`${branchInventory}/transfers`, 'POST');
    invalid.flush({ error: 'Revisa las líneas.' }, { status: 400, statusText: 'Bad Request' });
    fixture.detectChanges();
    expect(c.creating).toBe(true);
    expect(c.destinationBranchId).toBe('dest');
    expect(c.draftLines[0].quantity).toBe('2.5');
    expect(host.querySelector('[role=alert]')?.textContent?.trim()).toBeTruthy();
  });
  it('muestra errores 403 de listado y 404 de detalle sin solicitudes automáticas repetidas', () => {
    const source = operationalBranch({ canRecordMovements: true });
    http.expectOne(context).flush(JSON.stringify({ ...empty, branches: [source] }));
    fixture.detectChanges();
    const list = http.expectOne(`${branchInventory}/transfers?limit=50`);
    list.flush({ error: 'Sin permiso' }, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();
    expect(host.querySelector('[role=alert]')?.textContent?.trim()).toBeTruthy();
    http.expectNone(`${branchInventory}/transfers?limit=50`);

    transferComponent().loadTransfers();
    http
      .expectOne(`${branchInventory}/transfers?limit=50`)
      .flush(JSON.stringify({ items: [transferHeader()], nextCursor: null }));
    fixture.detectChanges();
    click('Ver detalle');
    const missing = http.expectOne(`${branchInventory}/transfers/t1`);
    missing.flush({ error: 'No encontrado' }, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(host.querySelector('[role=alert]')?.textContent?.trim()).toBeTruthy();
    http.expectNone(`${branchInventory}/transfers/t1`);
  });
});
