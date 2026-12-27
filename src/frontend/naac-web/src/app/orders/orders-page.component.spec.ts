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
import { hasOrdersAccess } from './orders.guard';
import { OrdersPageComponent } from './orders-page.component';

const api = `${environment.apiBaseUrl}/api`;
const org = `${api}/organizations/org`;
const orderContext = `${org}/orders/context`;
const branchRoot = `${org}/restaurants/restaurant/branches/branch`;
const ordersUrl = `${branchRoot}/orders`;
const saleUrl = `${ordersUrl}/sale-catalog`;
const deliveryCorrectionCatalogUrl = `${ordersUrl}/delivery-correction-catalog`;
const tablesContextUrl = `${org}/tables/context`;
const tableBranchContextUrl = `${branchRoot}/tables/context`;
const secondBranchRoot = `${org}/restaurants/restaurant/branches/branch-two`;
const secondSaleUrl = `${secondBranchRoot}/orders/sale-catalog`;
const secondTablesContextUrl = `${secondBranchRoot}/tables/context`;
const tablesBranch = {
  restaurantId: 'restaurant',
  restaurantName: 'Centro',
  branchId: 'branch',
  branchName: 'Principal',
  canRead: true,
  canManage: false,
  canOpenSession: true,
  canMoveSession: false,
  canRequestBill: false,
  canSplitBill: false,
  canCloseSession: false,
  canMarkClean: false,
};
const secondOrdersBranch = {
  branchId: 'branch-two',
  name: 'Secundaria',
  canRead: false,
  canCreate: true,
  canSubmit: false,
  canMarkDelivered: false,
  canCancelUnservedLines: false,
  canCorrectDeliveryError: false,
  canReadCustomers: false,
};
const secondTablesBranch = { ...tablesBranch, branchId: 'branch-two', branchName: 'Secundaria' };
const dineInTables = {
  tables: [
    {
      diningTableId: 'table-active',
      code: 'A1',
      name: 'Terraza',
      capacity: 4,
      status: 'Occupied',
      version: 'table-version',
      activeSession: {
        tableSessionId: 'session-active',
        status: 'Active',
        version: 'session-version-active',
        openedAtUtc: '2026-12-26T12:00:00Z',
        orders: [],
        openBills: [],
      },
    },
    {
      diningTableId: 'table-bill-requested',
      code: 'A2',
      name: 'Patio',
      capacity: 2,
      status: 'Occupied',
      version: 'table-version-2',
      activeSession: {
        tableSessionId: 'session-bill-requested',
        status: 'BillRequested',
        version: 'session-version-requested',
        openedAtUtc: '2026-12-26T12:00:00Z',
        orders: [],
        openBills: [],
      },
    },
    {
      diningTableId: 'table-closed',
      code: 'A3',
      name: 'Cerrada',
      capacity: 2,
      status: 'Available',
      version: 'table-version-3',
      activeSession: {
        tableSessionId: 'session-closed',
        status: 'Closed',
        version: 'session-version-closed',
        openedAtUtc: '2026-12-26T12:00:00Z',
        orders: [],
        openBills: [],
      },
    },
  ],
};
const salePayload = {
  categories: [
    {
      categoryId: 'category',
      name: 'Almuerzos',
      description: null,
      products: [
        {
          productId: 'product',
          name: 'Sopa',
          description: null,
          baseAmount: '900.00',
          variants: [{ productVariantId: 'variant', name: 'Grande', amount: '1200.50' }],
          modifierGroups: [
            {
              modifierGroupId: 'group',
              name: 'Acompañamientos',
              description: null,
              minimumSelections: 1,
              maximumSelections: 1,
              displayOrder: 0,
              options: [
                { modifierOptionId: 'option', name: 'Pan', amount: '125.25' },
                { modifierOptionId: 'option-2', name: 'Arroz', amount: '0.00' },
              ],
            },
          ],
        },
        {
          productId: 'simple',
          name: 'Agua',
          description: null,
          baseAmount: '800.00',
          variants: [],
          modifierGroups: [],
        },
      ],
    },
  ],
};

describe('Pedidos de mostrador', () => {
  let fixture: ComponentFixture<OrdersPageComponent>;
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
    fixture = TestBed.createComponent(OrdersPageComponent);
    host = fixture.nativeElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    http.verify();
  });

  function open(
    canRead: boolean,
    canCreate: boolean,
    canReadCustomers = false,
    canSubmit = false,
    canMarkDelivered = false,
    canCancelUnservedLines = false,
    canCorrectDeliveryError = false,
    additionalBranches: Record<string, unknown>[] = [],
  ) {
    http.expectOne(orderContext).flush([
      {
        restaurantId: 'restaurant',
        name: 'Centro',
        branches: [
          {
            branchId: 'branch',
            name: 'Principal',
            canRead,
            canCreate,
            canSubmit,
            canMarkDelivered,
            canCancelUnservedLines,
            canCorrectDeliveryError,
            canReadCustomers,
          },
          ...additionalBranches,
        ],
      },
    ]);
    if (canCreate) http.expectOne(saleUrl).flush(JSON.stringify(salePayload));
    if (canCorrectDeliveryError)
      http.expectOne(deliveryCorrectionCatalogUrl).flush(JSON.stringify(salePayload));
    if (canRead) {
      const request = http.expectOne(`${ordersUrl}?limit=50`);
      request.flush('{"items":[],"nextCursor":null}');
    }
    fixture.detectChanges();
  }

  function chooseProduct(name = 'Sopa') {
    const select = host.querySelector<HTMLSelectElement>('#order-product')!;
    select.value = name === 'Sopa' ? 'product' : 'simple';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  function chooseChannel(channel: 'Counter' | 'DineIn') {
    const select = host.querySelector<HTMLSelectElement>('#order-channel')!;
    select.value = channel;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  function chooseTableSession(tableSessionId: string) {
    const select = host.querySelector<HTMLSelectElement>('#table-session')!;
    select.value = tableSessionId;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedTableSessionId()).toBe(tableSessionId);
    expect(fixture.componentInstance.selectedTableSession()).toBeDefined();
  }

  function loadDineInContext(
    context: unknown = dineInTables,
    branches: unknown[] = [tablesBranch],
    branchContextUrlToLoad = tableBranchContextUrl,
  ) {
    http.expectOne(tablesContextUrl).flush(branches);
    http.expectOne(branchContextUrlToLoad).flush(JSON.stringify(context));
    fixture.detectChanges();
  }

  function click(label: string) {
    const button = Array.from(host.querySelectorAll('button')).find(
      (item) => item.textContent?.trim() === label,
    );
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  }

  function createRequest() {
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const request = http.expectOne({ url: ordersUrl, method: 'POST' });
    expect(request.request.withCredentials).toBe(true);
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    return request;
  }

  function orderResponse(
    totalAmount = '1451.00',
    lineStatus = 'Open',
    kitchenTicketId: string | null = null,
    orderStatus = 'Open',
    paymentStatus = 'Unpaid',
    deliveryCorrections: unknown[] = [],
    channel: 'Counter' | 'DineIn' = 'Counter',
    tableSessionId: string | null = null,
  ) {
    return JSON.stringify({
      orderId: 'order',
      orderNumber: 12,
      channel,
      tableSessionId,
      status: orderStatus,
      paymentStatus,
      hasCustomer: false,
      currencyCode: 'COP',
      subtotalAmount: totalAmount,
      totalAmount,
      note: null,
      createdAtUtc: '2026-12-25T18:00:00Z',
      lines: [
        {
          orderLineId: 'line',
          productId: 'product',
          productVariantId: 'variant',
          productName: 'Sopa',
          variantName: 'Grande',
          quantity: 1,
          unitAmount: '1325.75',
          lineTotalAmount: totalAmount,
          note: null,
          status: lineStatus,
          kitchenTicketId,
          deliveryCorrections,
          modifiers: [
            {
              modifierGroupId: 'group',
              modifierOptionId: 'option',
              groupName: 'Acompañamientos',
              optionName: 'Pan',
              unitAmount: '125.25',
            },
          ],
        },
      ],
    });
  }

  function dineInOrderResponse(tableSessionId: string) {
    const response = JSON.parse(orderResponse());
    response.channel = 'DineIn';
    response.tableSessionId = tableSessionId;
    return JSON.stringify(response);
  }

  it('habilita solo lectura o solo creación y el selector de permisos cubre ambos casos', () => {
    open(false, true);
    expect(host.textContent).toContain('Nuevo pedido · Counter');
    expect(fixture.componentInstance.orderChannel()).toBe('Counter');
    http.expectNone(tablesContextUrl);
    expect(host.textContent).not.toContain('Buscar cliente registrado');
    expect(host.textContent).not.toContain('Pedidos recientes');
    expect(hasOrdersAccess([
      { permissionKey: 'orders.create', scopeType: 'Branch', resourceId: 'branch' },
    ])).toBe(true);
    expect(hasOrdersAccess([
      { permissionKey: 'orders.read', scopeType: 'Restaurant', resourceId: 'restaurant' },
    ])).toBe(true);
    expect(hasOrdersAccess([
      { permissionKey: 'catalog.read', scopeType: 'Branch', resourceId: 'branch' },
    ])).toBe(false);
  });

  it('busca clientes con permiso, propaga la selección y cambia la clave al pasar a invitado', () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn()
      .mockReturnValueOnce('draft-one')
      .mockReturnValueOnce('key-guest')
      .mockReturnValueOnce('key-customer')
      .mockReturnValueOnce('key-cleared') });
    open(false, true, true);
    chooseProduct('Agua');
    click('Agregar línea');

    click('Crear pedido');
    const guest = createRequest();
    expect(guest.request.body.customerId).toBeNull();
    expect(guest.request.body.idempotencyKey).toBe('key-guest');
    guest.error(new ProgressEvent('error'));
    fixture.detectChanges();

    const searchInput = host.querySelector<HTMLInputElement>('input[maxlength="80"]')!;
    searchInput.value = 'R';
    searchInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click('Buscar cliente');
    expect(host.textContent).toContain('entre 2 y 80 caracteres');
    http.expectNone(`${ordersUrl}/customers?q=R`);

    searchInput.value = 'Ma';
    searchInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click('Buscar cliente');
    http.expectOne(`${ordersUrl}/customers?q=Ma`).flush([
      { customerId: 'customer', displayName: 'María López' },
    ]);
    fixture.detectChanges();
    expect(host.textContent).toContain('María López');
    expect(host.textContent).not.toContain('private@example.test');
    click('María López');
    expect(host.textContent).toContain('Cliente seleccionado: María López');

    click('Crear pedido');
    const selected = createRequest();
    expect(selected.request.body.customerId).toBe('customer');
    expect(selected.request.body.idempotencyKey).toBe('key-customer');
    selected.error(new ProgressEvent('error'));
    fixture.detectChanges();

    click('Quitar cliente y continuar como invitado');
    click('Crear pedido');
    const cleared = createRequest();
    expect(cleared.request.body.customerId).toBeNull();
    expect(cleared.request.body.idempotencyKey).toBe('key-cleared');
    cleared.flush(orderResponse());
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Cliente seleccionado:');
    expect(host.textContent).toContain('Pedido #12 creado.');
    http.expectNone(`${ordersUrl}?limit=50`);
  });

  it('oculta el selector de clientes cuando la sucursal no tiene customers.read', () => {
    open(false, true, false);
    expect(host.textContent).not.toContain('Buscar cliente registrado');
    expect(host.querySelector('input[maxlength="80"]')).toBeNull();
  });

  it('requiere variante y mínimo de modificadores, luego envía solo el DTO permitido', () => {
    open(false, true);
    chooseProduct();
    click('Agregar línea');
    expect(host.textContent).toContain('Selecciona una variante');

    const variant = host.querySelector<HTMLSelectElement>('#order-variant')!;
    variant.value = 'variant';
    variant.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Agregar línea');
    expect(host.textContent).toContain('requiere de 1 a 1 opciones');

    const checkbox = host.querySelector<HTMLInputElement>('input[type=checkbox]')!;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    const secondCheckbox = host.querySelectorAll<HTMLInputElement>('input[type=checkbox]')[1];
    secondCheckbox.checked = true;
    secondCheckbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Agregar línea');
    expect(host.textContent).toContain('requiere de 1 a 1 opciones');
    secondCheckbox.checked = false;
    secondCheckbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Agregar línea');
    expect(host.textContent).toContain('Sopa');
    click('Crear pedido');

    const request = createRequest();
    expect(Object.keys(request.request.body).sort()).toEqual([
      'channel',
      'customerId',
      'idempotencyKey',
      'lines',
      'note',
    ]);
    expect(request.request.body).toEqual({
      channel: 'Counter',
      customerId: null,
      note: null,
      idempotencyKey: expect.any(String),
      lines: [
        {
          productId: 'product',
          productVariantId: 'variant',
          quantity: 1,
          note: null,
          modifierOptionIds: ['option'],
        },
      ],
    });
    expect(JSON.stringify(request.request.body)).not.toContain('amount');
    request.flush(orderResponse('9007199254740991.23'));
    fixture.detectChanges();
    expect(host.textContent).toContain('COP 9.007.199.254.740.991,23');
    expect(host.textContent).toContain('Pedido #12 creado.');
    http.expectNone(`${ordersUrl}?limit=50`);
  });

  it('conserva clave/payload en reintento de red y la regenera al modificar el borrador', () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn()
      .mockReturnValueOnce('draft-one')
      .mockReturnValueOnce('key-one')
      .mockReturnValueOnce('draft-two')
      .mockReturnValueOnce('key-two') });
    open(false, true);
    chooseProduct('Agua');
    click('Agregar línea');
    click('Crear pedido');
    const first = createRequest();
    const firstPayload = first.request.body;
    expect(firstPayload.idempotencyKey).toBe('key-one');
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('Reintenta sin modificar');

    click('Crear pedido');
    const retry = createRequest();
    expect(retry.request.body).toEqual(firstPayload);
    retry.flush(orderResponse());
    fixture.detectChanges();
    http.expectNone(`${ordersUrl}?limit=50`);

    chooseProduct('Agua');
    click('Agregar línea');
    click('Crear pedido');
    const changed = createRequest();
    expect(changed.request.body.idempotencyKey).toBe('key-two');
    changed.flush(orderResponse());
  });

  it('al elegir DineIn muestra solo sesiones Active o BillRequested y requiere selección', () => {
    open(false, true);
    chooseChannel('DineIn');
    loadDineInContext();
    expect(fixture.componentInstance.canReadTables()).toBe(true);
    expect(fixture.componentInstance.tableSessionOptions()).toHaveLength(2);

    expect(host.textContent).toContain('A1 · Terraza · Active');
    expect(host.textContent).toContain('A2 · Patio · BillRequested');
    expect(host.textContent).not.toContain('A3 · Cerrada');
    expect(host.textContent).toContain('Selecciona una sesión activa antes de crear');

    chooseProduct('Agua');
    click('Agregar línea');
    fixture.componentInstance.sendOrder();
    fixture.detectChanges();
    expect(host.textContent).toContain('Selecciona una sesión activa');
    http.expectNone(`${api}/auth/antiforgery`);
  });

  it('explica sucursal sin tables.read o sin sesiones y permite volver a Counter', () => {
    open(false, true);
    chooseChannel('DineIn');
    http.expectOne(tablesContextUrl).flush([]);
    fixture.detectChanges();
    expect(host.textContent).toContain('no tiene permiso de lectura de mesas');
    expect(host.querySelector('a[href="/organizations/tables"]')).not.toBeNull();
    http.expectNone(tableBranchContextUrl);

    chooseChannel('Counter');
    expect(host.textContent).toContain('Nuevo pedido · Counter');
    chooseChannel('DineIn');
    loadDineInContext({ tables: [] });
    expect(host.textContent).toContain('No hay sesiones abiertas en esta sucursal');
    expect(host.querySelector('a[href="/organizations/tables"]')).not.toBeNull();
  });

  it('crea DineIn como invitado con payload exacto, refresca mesas y no envía a cocina', () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn()
      .mockReturnValueOnce('draft-dine-in')
      .mockReturnValueOnce('dine-in-key') });
    open(false, true);
    chooseChannel('DineIn');
    loadDineInContext();
    chooseProduct('Agua');
    click('Agregar línea');
    chooseTableSession('session-bill-requested');
    expect(fixture.componentInstance.canCreate()).toBe(true);
    expect(fixture.componentInstance.draftLines()).toHaveLength(1);
    expect(fixture.componentInstance.loadingTablesContext()).toBe(false);
    expect(
      Array.from(host.querySelectorAll<HTMLButtonElement>('button'))
        .find((button) => button.textContent?.trim() === 'Crear pedido')?.disabled,
    ).toBe(false);
    click('Crear pedido');

    const request = createRequest();
    expect(request.request.body).toEqual({
      channel: 'DineIn',
      tableSessionId: 'session-bill-requested',
      customerId: null,
      note: null,
      lines: [{
        productId: 'simple',
        productVariantId: null,
        quantity: 1,
        note: null,
        modifierOptionIds: [],
      }],
      idempotencyKey: 'dine-in-key',
    });
    request.flush(dineInOrderResponse('session-bill-requested'));
    http.expectOne(tablesContextUrl).flush([tablesBranch]);
    http.expectOne(tableBranchContextUrl).flush(JSON.stringify(dineInTables));
    fixture.detectChanges();

    expect(host.textContent).toContain('Pedido #12 creado para la sesión session-bill-requested');
    expect(host.textContent).toContain('Canal: DineIn');
    expect(host.textContent).toContain('Sesión de mesa: session-bill-requested');
    http.expectNone(`${ordersUrl}/order/submit`);
    http.expectNone(`${ordersUrl}?limit=50`);
  });

  it('crea DineIn con cliente y recarga pedidos y contexto de mesa tras el éxito', () => {
    open(true, true, true);
    chooseChannel('DineIn');
    loadDineInContext();
    chooseProduct('Agua');
    click('Agregar línea');
    fixture.componentInstance.chooseCustomer({
      customerId: 'customer',
      displayName: 'Cliente',
    });
    chooseTableSession('session-active');
    click('Crear pedido');

    const request = createRequest();
    expect(request.request.body.channel).toBe('DineIn');
    expect(request.request.body.tableSessionId).toBe('session-active');
    expect(request.request.body.customerId).toBe('customer');
    request.flush(dineInOrderResponse('session-active'));
    http.expectOne(`${ordersUrl}?limit=50`).flush('{"items":[],"nextCursor":null}');
    http.expectOne(tablesContextUrl).flush([tablesBranch]);
    http.expectOne(tableBranchContextUrl).flush(JSON.stringify(dineInTables));
    fixture.detectChanges();
    http.expectNone(`${ordersUrl}/order/submit`);
  });

  it.each([
    {
      status: 400,
      expected: 'La sesión seleccionada no admite el pedido.',
    },
    {
      status: 403,
      expected: 'No tienes permiso para esta operación en esta sucursal.',
    },
  ])('mantiene el borrador y presenta errores DineIn HTTP $status', ({ status, expected }) => {
    open(false, true);
    chooseChannel('DineIn');
    loadDineInContext();
    chooseProduct('Agua');
    click('Agregar línea');
    chooseTableSession('session-active');
    click('Crear pedido');

    createRequest().flush(
      { error: 'La sesión seleccionada no admite el pedido.' },
      { status, statusText: status === 403 ? 'Forbidden' : 'Bad request' },
    );
    fixture.detectChanges();
    expect(host.querySelector('[role="alert"]')?.textContent).toContain(expected);
    expect(fixture.componentInstance.draftLines()).toHaveLength(1);
    expect(fixture.componentInstance.selectedTableSessionId()).toBe('session-active');
    http.expectNone(tablesContextUrl);
  });

  it.each([
    {
      status: 404,
      expected: 'La sesión seleccionada ya no está disponible.',
    },
    {
      status: 409,
      expected: 'La sesión cambió o dejó de estar activa.',
    },
  ])('recarga sesiones ante DineIn HTTP $status sin repetir la creación', ({ status, expected }) => {
    open(false, true);
    chooseChannel('DineIn');
    loadDineInContext();
    chooseProduct('Agua');
    click('Agregar línea');
    chooseTableSession('session-active');
    click('Crear pedido');

    createRequest().flush(
      { error: 'La sesión dejó de estar disponible.' },
      { status, statusText: status === 409 ? 'Conflict' : 'Not Found' },
    );
    fixture.detectChanges();
    expect(host.querySelector('[role="alert"]')?.textContent).toContain(expected);
    expect(fixture.componentInstance.selectedTableSessionId()).toBe('');
    expect(fixture.componentInstance.draftLines()).toHaveLength(1);
    http.expectNone({ url: ordersUrl, method: 'POST' });
    http.expectOne(tablesContextUrl).flush([tablesBranch]);
    http.expectOne(tableBranchContextUrl).flush(JSON.stringify({ tables: [] }));
    fixture.detectChanges();
    expect(fixture.componentInstance.tableSessionOptions()).toHaveLength(0);
    http.expectNone(`${api}/auth/antiforgery`);
  });

  it('invalida la idempotencia al cambiar canal o sesión y conserva la clave en reintento de red', () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn()
      .mockReturnValueOnce('draft-invalidation')
      .mockReturnValueOnce('counter-key')
      .mockReturnValueOnce('dine-in-key-one')
      .mockReturnValueOnce('dine-in-key-two') });
    open(false, true);
    chooseProduct('Agua');
    click('Agregar línea');
    click('Crear pedido');
    const counter = createRequest();
    expect(counter.request.body.channel).toBe('Counter');
    expect(counter.request.body.idempotencyKey).toBe('counter-key');
    counter.error(new ProgressEvent('error'));

    chooseChannel('DineIn');
    loadDineInContext();
    chooseTableSession('session-active');
    click('Crear pedido');
    const first = createRequest();
    expect(first.request.body.idempotencyKey).toBe('dine-in-key-one');
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('Borrador (1 líneas)');
    expect(fixture.componentInstance.creating()).toBe(false);
    expect(fixture.componentInstance.canCreate()).toBe(true);
    expect(fixture.componentInstance.draftLines()).toHaveLength(1);
    expect(host.querySelector('#order-product')).not.toBeNull();
    expect(Array.from(host.querySelectorAll('button'))
      .map((button) => button.textContent?.trim()).join('|')).toContain('Crear pedido');
    click('Crear pedido');
    const retry = createRequest();
    expect(retry.request.body).toEqual(first.request.body);
    retry.error(new ProgressEvent('error'));
    fixture.detectChanges();

    chooseTableSession('session-bill-requested');
    click('Crear pedido');
    const changedSession = createRequest();
    expect(changedSession.request.body.tableSessionId).toBe('session-bill-requested');
    expect(changedSession.request.body.idempotencyKey).toBe('dine-in-key-two');
    changedSession.flush(
      { error: 'Solicitud rechazada.' },
      { status: 400, statusText: 'Bad request' },
    );
    expect(host.textContent).toContain('Borrador (1 líneas)');
  });

  it('descarta el contexto de sesión obsoleto tras cambiar de sucursal', () => {
    open(false, true, false, false, false, false, false, [secondOrdersBranch]);
    chooseChannel('DineIn');
    http.expectOne(tablesContextUrl).flush([tablesBranch, secondTablesBranch]);
    const staleBranchRequest = http.expectOne(tableBranchContextUrl);

    fixture.componentInstance.selectBranch('restaurant', 'branch-two');
    staleBranchRequest.flush(JSON.stringify({
      tables: [{
        diningTableId: 'old-table',
        code: 'OLD',
        name: 'Antigua',
        status: 'Occupied',
        activeSession: {
          tableSessionId: 'stale-session',
          status: 'Active',
        },
      }],
    }));
    http.expectOne(secondSaleUrl).flush(JSON.stringify(salePayload));
    http.expectOne(tablesContextUrl).flush([tablesBranch, secondTablesBranch]);
    http.expectOne(secondTablesContextUrl).flush(JSON.stringify({
      tables: [{
        diningTableId: 'new-table',
        code: 'B2',
        name: 'Secundaria',
        status: 'Occupied',
        activeSession: {
          tableSessionId: 'second-session',
          status: 'Active',
          version: 'version',
          openedAtUtc: '2026-12-26T12:00:00Z',
          orders: [],
          openBills: [],
        },
      }],
    }));
    fixture.detectChanges();

    expect(fixture.componentInstance.tableSessionOptions().map((session) =>
      session.tableSessionId)).toEqual(['second-session']);
    expect(host.textContent).not.toContain('Antigua');
    expect(host.textContent).toContain('B2 · Secundaria · Active');
  });

  it('lista y carga detalle con permiso de lectura y expone 403/409/400', () => {
    open(true, false);
    expect(host.textContent).not.toContain('Nuevo pedido invitado');
    const list = host.querySelector('section[aria-labelledby="orders-heading"]')!;
    expect(list.textContent).toContain('Pedidos recientes');

    fixture.componentInstance.loadOrders(true);
    const retryList = http.expectOne(`${ordersUrl}?limit=50`);
    retryList.flush(
      { error: 'Sin permiso.' },
      { status: 403, statusText: 'Forbidden' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('No tienes permiso para esta operación');

    const refresh = Array.from(host.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Actualizar',
    );
    refresh!.click();
    fixture.detectChanges();
    http.expectOne(`${ordersUrl}?limit=50`).flush({
      items: [
        {
          orderId: 'order',
          orderNumber: 12,
          channel: 'Counter',
          status: 'Open',
          paymentStatus: 'Unpaid',
          hasCustomer: false,
          currencyCode: 'COP',
          subtotalAmount: '1451.00',
          totalAmount: '1451.00',
          note: null,
          createdAtUtc: '2026-12-25T18:00:00Z',
        },
      ],
      nextCursor: 'cursor',
    });
    fixture.detectChanges();
    click('Ver detalle');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse());
    fixture.detectChanges();
    expect(host.textContent).toContain('Acompañamientos: Pan');
    expect(host.textContent).toContain('COP 1.451,00');

    click('Cargar más');
    http.expectOne(`${ordersUrl}?limit=50&cursor=cursor`).flush(
      { error: 'Clave en conflicto.' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('Clave en conflicto.');
  });

  it('delivers a Ready line with antiforgery and adopts Fulfilled only from refreshed API data', () => {
    open(true, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', 'ticket', 'Submitted',
    ));
    fixture.detectChanges();
    expect(host.textContent).toContain('Marcar entregada');

    click('Marcar entregada');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const delivery = http.expectOne({
      method: 'POST',
      url: `${branchRoot}/kitchen/orders/order/tickets/ticket/lines/line/deliver`,
    });
    expect(delivery.request.body).toBeNull();
    expect(delivery.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    delivery.flush(null);

    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Submitted');
    expect(fixture.componentInstance.selectedOrder()?.lines?.[0].status).toBe('Delivered');
    http.expectOne(`${ordersUrl}?limit=50`).flush({
      items: [{
        orderId: 'order',
        orderNumber: 12,
        channel: 'Counter',
        status: 'Fulfilled',
        paymentStatus: 'Unpaid',
        hasCustomer: false,
        currencyCode: 'COP',
        subtotalAmount: '1451.00',
        totalAmount: '1451.00',
        note: null,
        createdAtUtc: '2026-12-25T18:00:00Z',
      }],
      nextCursor: null,
    });
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Delivered', 'ticket', 'Fulfilled',
    ));
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Fulfilled');
    expect(host.textContent).toContain('Pedido #12 · Fulfilled');
    expect(host.textContent).not.toContain('Marcar entregada');
  });

  it('hides delivery without the branch permission', () => {
    open(true, false);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', 'ticket', 'Submitted',
    ));
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Marcar entregada');
  });

  it('cancels with antiforgery and displays only API-confirmed statuses', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', 'ticket', 'Submitted', 'PartiallyPaid',
    ));
    fixture.detectChanges();
    expect(host.textContent).toContain('Cancelar línea');
    click('Cancelar línea');
    const dialog = host.querySelector<HTMLDialogElement>('dialog')!;
    expect(dialog.open).toBe(true);
    expect(host.textContent).toContain('registrará como merma');
    expect(host.textContent).toContain('Cancelar no devuelve ni modifica pagos');

    const reason = host.querySelector<HTMLSelectElement>('#cancellation-reason')!;
    reason.value = 'OTHER';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar cancelación');
    expect(host.textContent).toContain('Describe el motivo');
    http.expectNone(`${api}/auth/antiforgery`);

    const reasonText = host.querySelector<HTMLTextAreaElement>('#cancellation-reason-text')!;
    reasonText.value = 'Duplicado por error del mostrador';
    reasonText.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click('Confirmar cancelación');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const cancellation = http.expectOne({
      method: 'POST',
      url: `${ordersUrl}/order/lines/line/cancel`,
    });
    expect(cancellation.request.body).toEqual({
      reasonCode: 'OTHER',
      reasonText: 'Duplicado por error del mostrador',
    });
    expect(cancellation.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    cancellation.flush({
      orderId: 'order',
      orderStatus: 'Cancelled',
      orderLineId: 'line',
      lineStatus: 'Cancelled',
      movementIds: ['movement'],
    });
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Submitted');
    expect(fixture.componentInstance.selectedOrder()?.lines?.[0].status).toBe('Ready');
    expect(host.textContent).toContain('línea Cancelled · pedido Cancelled');

    http.expectOne(`${ordersUrl}?limit=50`).flush(JSON.stringify({
      items: [{
        orderId: 'order',
        orderNumber: 12,
        channel: 'Counter',
        status: 'Cancelled',
        paymentStatus: 'Unpaid',
        hasCustomer: false,
        currencyCode: 'COP',
        subtotalAmount: '1451.00',
        totalAmount: '1451.00',
        note: null,
        createdAtUtc: '2026-12-25T18:00:00Z',
      }],
      nextCursor: null,
    }));
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Cancelled', 'ticket', 'Cancelled',
    ));
    http.expectOne(`${ordersUrl}/order/payment-summary`).flush({
      orderId: 'order',
      channel: 'Counter',
      status: 'Cancelled',
      paymentStatus: 'Unpaid',
      amount: '0.00',
      paidAmount: '0.00',
      balanceAmount: '0.00',
      lines: [],
      payments: [],
    });
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Cancelled');
    expect(fixture.componentInstance.selectedOrder()?.lines?.[0].status).toBe('Cancelled');
    expect(host.textContent).not.toContain('Cancelar línea');
    expect(fixture.componentInstance.cancellationPaymentSummary()?.orderId).toBe('order');
    http.expectNone(`${branchRoot}/payments/payment/refunds`);
  });

  it('shows the additional permission error when the API rejects a paid non-cash line', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', null, 'Submitted', 'PartiallyPaid',
    ));
    fixture.detectChanges();
    expect(host.textContent).toContain('orders.correct_paid_non_cash');
    click('Cancelar línea');
    const reason = host.querySelector<HTMLSelectElement>('#cancellation-reason')!;
    reason.value = 'CUSTOMER_REQUEST';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar cancelación');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    http.expectOne({ method: 'POST', url: `${ordersUrl}/order/lines/line/cancel` })
      .flush(null, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();
    expect(host.textContent).toContain('orders.correct_paid_non_cash');
    expect(host.textContent).toContain('no se registró un reembolso');
    expect(host.textContent).not.toContain('Estado confirmado por la API');
    http.expectNone(`${branchRoot}/payments/payment/refunds`);
  });

  it('does not offer cancellation for delivered lines or terminal orders', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Delivered', null, 'Submitted', 'PartiallyPaid',
    ));
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Cancelar línea');
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', null, 'Fulfilled', 'PartiallyPaid',
    ));
    fixture.detectChanges();
    expect(host.textContent).not.toContain('Cancelar línea');
  });

  it('refreshes the DineIn order summary and the affected account after cancellation', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00',
      'Ready',
      null,
      'Submitted',
      'PartiallyPaid',
      [],
      'DineIn',
      'session-active',
    ));
    fixture.detectChanges();
    expect(host.textContent).toContain('Cancelar línea');
    click('Cancelar línea');
    const reason = host.querySelector<HTMLSelectElement>('#cancellation-reason')!;
    reason.value = 'CUSTOMER_REQUEST';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar cancelación');

    http.expectOne(tableBranchContextUrl).flush({
      tables: [{
        diningTableId: 'table-active',
        code: 'A1',
        name: 'Terraza',
        capacity: 4,
        status: 'Occupied',
        version: 'table-version',
        activeSession: {
          tableSessionId: 'session-active',
          status: 'Active',
          version: 'session-version',
          openedAtUtc: '2026-12-26T12:00:00Z',
          orders: [],
          openBills: [{
            tableBillId: 'bill-1',
            number: 1,
            status: 'Open',
            totalAmount: '1451.00',
            lines: [{
              tableBillLineId: 'bill-line-1',
              orderId: 'order',
              orderLineId: 'line',
              productName: 'Sopa',
              status: 'Ready',
              quantity: 1,
              unitAmount: '1451.00',
              totalAmount: '1451.00',
              version: 'assignment-version',
            }],
          }],
        },
      }],
    });
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    http.expectOne({ method: 'POST', url: `${ordersUrl}/order/lines/line/cancel` }).flush({
      orderId: 'order',
      orderStatus: 'Submitted',
      orderLineId: 'line',
      lineStatus: 'Cancelled',
      movementIds: [],
    });
    fixture.detectChanges();

    http.expectOne(`${ordersUrl}?limit=50`).flush('{"items":[],"nextCursor":null}');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '0.00',
      'Cancelled',
      null,
      'Cancelled',
      'PartiallyPaid',
      [],
      'DineIn',
      'session-active',
    ));
    http.expectOne(`${ordersUrl}/order/payment-summary`).flush({
      orderId: 'order',
      channel: 'DineIn',
      status: 'Cancelled',
      paymentStatus: 'PartiallyPaid',
      amount: '0.00',
      paidAmount: '0.00',
      balanceAmount: '0.00',
      lines: [],
      payments: [],
    });
    http.expectOne(tableBranchContextUrl).flush({ tables: [] });
    http.expectOne(
      `${branchRoot}/tables/sessions/session-active/bills/bill-1/payment-summary`,
    ).flush({
      tableSessionId: 'session-active',
      sessionStatus: 'Active',
      tableBillId: 'bill-1',
      billNumber: 1,
      billStatus: 'Open',
      amount: '0.00',
      paidAmount: '5.00',
      balanceAmount: '0.00',
      lines: [],
      payments: [],
    });
    fixture.detectChanges();

    expect(fixture.componentInstance.cancellationPaymentSummary()?.orderId).toBe('order');
    expect(fixture.componentInstance.cancellationBillSummaries()[0].tableBillId).toBe('bill-1');
    expect(host.textContent).toContain('Cuenta DineIn #1 actualizada');
    http.expectNone(`${branchRoot}/payments/payment/refunds`);
  });

  it('closes the cancellation dialog without sending a request', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse());
    fixture.detectChanges();
    click('Cancelar línea');
    click('Volver');
    expect(host.querySelector<HTMLDialogElement>('dialog')?.open).toBe(false);
    http.expectNone(`${api}/auth/antiforgery`);
  });

  it('offers a same-branch refresh after cancellation conflict without retrying', () => {
    open(true, false, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse());
    fixture.detectChanges();
    click('Cancelar línea');
    const reason = host.querySelector<HTMLSelectElement>('#cancellation-reason')!;
    reason.value = 'CUSTOMER_REQUEST';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar cancelación');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    http.expectOne({ method: 'POST', url: `${ordersUrl}/order/lines/line/cancel` })
      .flush({ error: 'La línea ya fue entregada.' }, { status: 409, statusText: 'Conflict' });
    fixture.detectChanges();
    expect(host.querySelector<HTMLDialogElement>('dialog')?.open).toBe(false);
    expect(host.textContent).toContain('La línea ya fue entregada.');
    expect(host.textContent).toContain('Actualizar pedido');
    http.expectNone({ method: 'POST', url: `${ordersUrl}/order/lines/line/cancel` });

    click('Actualizar pedido');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Delivered', 'ticket', 'Fulfilled',
    ));
    http.expectOne(`${ordersUrl}?limit=50`).flush('{"items":[],"nextCursor":null}');
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Fulfilled');
  });

  it('refreshes the same order and branch after a delivery conflict', () => {
    open(true, false, false, false, true);
    fixture.componentInstance.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', 'ticket', 'Submitted',
    ));
    fixture.detectChanges();
    click('Marcar entregada');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    http.expectOne({ method: 'POST' }).flush(
      { error: 'La línea ya fue actualizada.' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('La línea ya fue actualizada.');
    expect(host.textContent).toContain('Actualizar pedido');

    click('Actualizar pedido');
    http.expectOne(`${ordersUrl}/order`).flush(orderResponse(
      '1451.00', 'Ready', 'ticket', 'Submitted',
    ));
    http.expectOne(`${ordersUrl}?limit=50`).flush({ items: [], nextCursor: null });
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Submitted');
    expect(host.textContent).toContain('Marcar entregada');
  });

  it('envía un pedido con clave estable y muestra tickets, sin presentarlo como cobro', () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('submit-key') });
    open(false, true, false, true);
    chooseProduct('Agua');
    click('Agregar línea');
    click('Crear pedido');
    createRequest().flush(orderResponse());
    fixture.detectChanges();

    click('Enviar a cocina');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const submission = http.expectOne({
      method: 'POST',
      url: `${ordersUrl}/order/submit`,
    });
    expect(submission.request.body).toEqual({ idempotencyKey: 'submit-key' });
    expect(submission.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    submission.flush({
      kitchenRoundId: 'round',
      orderId: 'order',
      roundNumber: 1,
      sentAtUtc: '2026-12-25T18:05:00Z',
      tickets: [{
        kitchenTicketId: 'ticket',
        kitchenStationId: 'station',
        stationCode: 'HOT',
        stationName: 'Caliente',
        lines: [{
          orderLineId: 'line',
          productName: 'Sopa',
          variantName: 'Grande',
          quantity: 1,
        }],
      }, {
        kitchenTicketId: 'ticket-2',
        kitchenStationId: 'station-2',
        stationCode: 'COLD',
        stationName: 'Fria',
        lines: [{
          orderLineId: 'line-2',
          productName: 'Agua',
          variantName: null,
          quantity: 2,
        }],
      }],
    });
    fixture.detectChanges();
    expect(host.textContent).toContain('Ronda 1 enviada');
    expect(host.textContent).toContain('Caliente - HOT');
    expect(host.textContent).toContain('Fria - COLD');
    expect(host.textContent).toContain('El pedido sigue pendiente de pago.');
    expect(fixture.componentInstance.selectedOrder()?.status).toBe('Submitted');
    expect(fixture.componentInstance.selectedOrder()?.lines?.[0].status).toBe('Queued');
  });

  it('reutiliza la misma clave si se pierde la respuesta del envío', () => {
    const randomUUID = vi.fn()
      .mockReturnValueOnce('draft-id')
      .mockReturnValueOnce('order-idempotency-key')
      .mockReturnValueOnce('stable-submit-key');
    vi.stubGlobal('crypto', { randomUUID });
    open(false, true, false, true);
    chooseProduct('Agua');
    click('Agregar línea');
    click('Crear pedido');
    createRequest().flush(orderResponse());
    fixture.detectChanges();

    click('Enviar a cocina');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const first = http.expectOne({ method: 'POST', url: `${ordersUrl}/order/submit` });
    expect(first.request.body).toEqual({ idempotencyKey: 'stable-submit-key' });
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('Reintenta sin modificar el pedido.');

    click('Enviar a cocina');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const retry = http.expectOne({ method: 'POST', url: `${ordersUrl}/order/submit` });
    expect(retry.request.body).toEqual(first.request.body);
    expect(randomUUID).toHaveBeenCalledTimes(3);
    retry.flush({
      kitchenRoundId: 'round', orderId: 'order', roundNumber: 1,
      sentAtUtc: '2026-12-25T18:05:00Z', tickets: [],
    });
    fixture.detectChanges();
    expect(host.textContent).toContain('Pedido enviado a cocina en la ronda 1.');
  });

  it('permite editar y quitar líneas del borrador antes de crear', () => {
    open(false, true);
    chooseProduct('Agua');
    click('Agregar línea');
    const firstLine = fixture.componentInstance.draftLines()[0];
    expect(firstLine).toBeDefined();
    fixture.componentInstance.editLine(firstLine);
    fixture.detectChanges();
    expect(fixture.componentInstance.editingDraftId()).toBeTruthy();
    const quantity = host.querySelector<HTMLInputElement>('form input[type=number]')!;
    quantity.value = '3';
    quantity.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(fixture.componentInstance.editingDraftId()).toBeTruthy();
    click('Actualizar línea');

    chooseProduct('Agua');
    const note = host.querySelector<HTMLInputElement>('form input[maxlength="500"]')!;
    note.value = 'sin hielo';
    note.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click('Agregar línea');
    expect(host.textContent).toContain('Borrador (2 líneas)');
    const removeButtons = Array.from(host.querySelectorAll<HTMLButtonElement>('article button')).filter(
      (button) => button.textContent?.trim() === 'Quitar',
    );
    expect(removeButtons).toHaveLength(2);
    removeButtons[1].click();
    fixture.detectChanges();
    expect(host.textContent).toContain('Borrador (1 líneas)');

    click('Crear pedido');
    const request = createRequest();
    expect(request.request.body.lines).toEqual([
      {
        productId: 'simple',
        productVariantId: null,
        quantity: 3,
        note: null,
        modifierOptionIds: [],
      },
    ]);
    request.flush(orderResponse());
  });

  it('presenta claramente errores 400, 409 y 401 al crear', () => {
    open(false, true);
    chooseProduct('Agua');
    click('Agregar línea');

    click('Crear pedido');
    let request = createRequest();
    request.flush(
      '{"error":"La cantidad debe estar entre 1 y 999."}',
      { status: 400, statusText: 'Bad request' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('La cantidad debe estar entre 1 y 999.');

    fixture.componentInstance.orderNote.set('cambio de contenido');
    fixture.componentInstance.invalidateAttempt();
    click('Crear pedido');
    request = createRequest();
    request.flush(
      '{"error":"La clave de idempotencia está en conflicto."}',
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('La clave de idempotencia está en conflicto.');

    fixture.componentInstance.orderNote.set('otro contenido');
    fixture.componentInstance.invalidateAttempt();
    click('Crear pedido');
    request = createRequest();
    request.flush(
      '{"error":"Unauthorized"}',
      { status: 401, statusText: 'Unauthorized' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('Tu sesión terminó. Inicia sesión nuevamente.');
  });

  it('carga catálogo de corrección solo con su permiso, sin exigir creación ni lectura', () => {
    open(false, false, false, false, false, false, true);

    expect(fixture.componentInstance.deliveryCorrectionProducts()).toHaveLength(2);
    expect(host.textContent).toContain('Puedes corregir entregas equivocadas.');
    expect(host.textContent).not.toContain('Nuevo pedido · Counter');
    expect(host.textContent).not.toContain('Pedidos recientes');
  });

  it('ofrece corregir solo una entrega elegible y permite corregir una reposición entregada', () => {
    open(true, false, false, false, false, false, true);
    const component = fixture.componentInstance;
    const order = JSON.parse(orderResponse('1451.00', 'Delivered', null, 'Submitted'));
    const original = order.lines[0];
    expect(component.canCorrectDelivery(order, original)).toBe(true);

    expect(component.canCorrectDelivery(
      { ...order, status: 'Open' },
      original,
    )).toBe(false);
    expect(component.canCorrectDelivery(
      order,
      { ...original, status: 'Ready' },
    )).toBe(false);
    expect(component.canCorrectDelivery(order, {
      ...original,
      deliveryCorrections: [{
        correctionId: 'correction',
        originalOrderLineId: original.orderLineId,
        replacementOrderLineId: 'replacement',
        actualDeliveredProductId: 'simple',
        actualDeliveredProductVariantId: null,
        actualDeliveredProductName: 'Agua',
        actualDeliveredVariantName: null,
        reasonCode: 'RESTAURANT_DELIVERY_ERROR',
        reasonText: null,
      }],
    })).toBe(false);

    const deliveredReplacement = {
      ...original,
      orderLineId: 'replacement',
      deliveryCorrections: [{
        correctionId: 'correction',
        originalOrderLineId: original.orderLineId,
        replacementOrderLineId: 'replacement',
        actualDeliveredProductId: 'simple',
        actualDeliveredProductVariantId: null,
        actualDeliveredProductName: 'Agua',
        actualDeliveredVariantName: null,
        reasonCode: 'RESTAURANT_DELIVERY_ERROR',
        reasonText: null,
      }],
    };
    expect(component.canCorrectDelivery(order, deliveredReplacement)).toBe(true);
  });

  it('valida modificadores obligatorios y cancelar el diálogo no envía la corrección', () => {
    open(true, false, false, false, false, false, true);
    const component = fixture.componentInstance;
    component.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(
      orderResponse('1451.00', 'Delivered', null, 'Submitted'),
    );
    fixture.detectChanges();

    click('Corregir entrega equivocada');
    const order = component.selectedOrder()!;
    component.changeActualDeliveredProduct('simple');
    component.changeReplacementProduct('product');
    component.replacementProductVariantId.set('variant');
    component.invalidateDeliveryCorrectionAttempt();
    component.correctSelectedDelivery(order);
    fixture.detectChanges();
    expect(component.deliveryCorrectionDialogError()).toContain('Acompañamientos');

    click('Volver');
    expect(component.deliveryCorrectionDialogLine()).toBeNull();
    http.expectNone({
      method: 'POST',
      url: `${ordersUrl}/order/lines/line/delivery-corrections`,
    });
    http.expectNone(`${api}/auth/antiforgery`);
  });

  it('envía una reposición antiforgery con idempotencia, refresca la orden y conserva el pago', () => {
    const randomUUID = vi.fn()
      .mockReturnValueOnce('correction-key')
      .mockReturnValueOnce('unexpected-new-key');
    vi.stubGlobal('crypto', { randomUUID });
    open(true, false, false, true, false, false, true);
    const component = fixture.componentInstance;
    component.selectOrder('order');
    http.expectOne(`${ordersUrl}/order`).flush(
      orderResponse('1451.00', 'Delivered', null, 'Submitted', 'Paid'),
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('Corregir entrega equivocada');

    const order = component.selectedOrder()!;
    const line = order.lines![0];
    component.deliveryCorrectionDialogLine.set(line);
    component.changeActualDeliveredProduct('simple');
    component.changeReplacementProduct('product');
    component.replacementProductVariantId.set('variant');
    component.toggleReplacementOption('option', true);
    component.replacementNote.set('  sin hielo  ');
    component.invalidateDeliveryCorrectionAttempt();
    component.deliveryCorrectionReasonText.set('  recibió otro producto  ');
    component.invalidateDeliveryCorrectionAttempt();
    fixture.detectChanges();

    component.correctSelectedDelivery(order);
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const correctionUrl = `${ordersUrl}/order/lines/line/delivery-corrections`;
    const firstCorrection = http.expectOne({ method: 'POST', url: correctionUrl });
    expect(firstCorrection.request.withCredentials).toBe(true);
    expect(firstCorrection.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    expect(firstCorrection.request.body).toEqual({
      actualDeliveredProductId: 'simple',
      actualDeliveredProductVariantId: null,
      replacementProductId: 'product',
      replacementProductVariantId: 'variant',
      replacementModifierOptionIds: ['option'],
      replacementNote: 'sin hielo',
      reasonText: 'recibió otro producto',
      idempotencyKey: 'correction-key',
    });
    expect(firstCorrection.request.body).not.toHaveProperty('quantity');
    expect(firstCorrection.request.body).not.toHaveProperty('price');

    firstCorrection.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(component.orderRefreshAvailable()).toBe(true);
    component.refreshSelectedOrder();
    http.expectOne(`${ordersUrl}/order`).flush(
      orderResponse('1451.00', 'Delivered', null, 'Submitted', 'Paid'),
    );
    http.expectOne(`${ordersUrl}?limit=50`).flush('{"items":[],"nextCursor":null}');
    fixture.detectChanges();

    component.correctSelectedDelivery(component.selectedOrder()!);
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const correction = http.expectOne({ method: 'POST', url: correctionUrl });
    expect(correction.request.body).toEqual(firstCorrection.request.body);
    expect(randomUUID).toHaveBeenCalledTimes(1);

    correction.flush(JSON.stringify({
      correctionId: 'correction',
      orderId: 'order',
      originalOrderLineId: 'line',
      replacementOrderLineId: 'replacement-line',
      actualDeliveredProductId: 'simple',
      actualDeliveredProductVariantId: null,
      quantity: 1,
      reasonCode: 'RESTAURANT_DELIVERY_ERROR',
      reasonText: 'recibió otro producto',
      orderStatus: 'Submitted',
      replacementLineStatus: 'Open',
      paymentStatus: 'Paid',
      subtotalAmount: '1451.00',
      totalAmount: '1451.00',
      inventoryMovementIds: ['movement'],
    }));

    const correctionLink = {
      correctionId: 'correction',
      originalOrderLineId: 'line',
      replacementOrderLineId: 'replacement-line',
      actualDeliveredProductId: 'simple',
      actualDeliveredProductVariantId: null,
      actualDeliveredProductName: 'Agua',
      actualDeliveredVariantName: null,
      reasonCode: 'RESTAURANT_DELIVERY_ERROR',
      reasonText: 'recibió otro producto',
    };
    const refreshedOrder = JSON.parse(
      orderResponse('1451.00', 'Delivered', null, 'Submitted', 'Paid', [correctionLink]),
    );
    refreshedOrder.lines.push({
      ...refreshedOrder.lines[0],
      orderLineId: 'replacement-line',
      productId: 'simple',
      productVariantId: null,
      productName: 'Agua',
      variantName: null,
      unitAmount: '0.00',
      lineTotalAmount: '0.00',
      status: 'Open',
      kitchenTicketId: null,
      modifiers: [],
      deliveryCorrections: [],
    });
    http.expectOne(`${ordersUrl}?limit=50`).flush('{"items":[],"nextCursor":null}');
    http.expectOne(`${ordersUrl}/order`).flush(JSON.stringify(refreshedOrder));
    fixture.detectChanges();

    expect(host.textContent).toContain('Reposición sin cargo');
    expect(host.textContent).toContain('recibió Agua');
    expect(host.textContent).toContain('reposición Open, pedido Submitted');
    expect(host.textContent).toContain('pago Paid');
    expect(host.textContent).toContain('Enviar a cocina');
    http.expectNone({ method: 'POST', url: `${ordersUrl}/order/submit` });
  });
});
