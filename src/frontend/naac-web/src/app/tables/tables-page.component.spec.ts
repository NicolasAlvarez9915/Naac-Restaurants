import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../environments/environment';
import { SessionService } from '../auth/session.service';
import { DiningTable, TablesContext } from './tables-api.service';
import { TablesPageComponent } from './tables-page.component';

const api = `${environment.apiBaseUrl}/api`;
const orgContextUrl = `${api}/organizations/org/tables/context`;
const branchContextUrl =
  `${api}/organizations/org/restaurants/restaurant/branches/branch/tables/context`;
const branchRoot = `${api}/organizations/org/restaurants/restaurant/branches/branch`;
const secondBranchRoot =
  `${api}/organizations/org/restaurants/restaurant/branches/branch-two`;
const branch = {
  restaurantId: 'restaurant',
  restaurantName: 'Centro',
  branchId: 'branch',
  branchName: 'Norte',
  canRead: true,
  canManage: true,
  canOpenSession: true,
  canMoveSession: true,
  canRequestBill: true,
  canSplitBill: true,
  canCloseSession: true,
  canMarkClean: true,
};
const line = {
  tableBillLineId: 'bill-line',
  orderId: 'order',
  orderLineId: 'order-line',
  productName: 'Sopa',
  status: 'Delivered',
  quantity: 3,
  unitAmount: '3000.00',
  totalAmount: '9000.00',
  version: 'line-version',
};
const model: TablesContext = {
  tables: [
    {
      diningTableId: 'table-1',
      code: 'A10',
      name: 'Interior',
      capacity: 4,
      status: 'Occupied',
      version: 'table-version-1',
      activeSession: {
        tableSessionId: 'session',
        status: 'Active',
        version: 'session-version',
        openedAtUtc: '2026-01-01T10:00:00Z',
        orders: [{
          orderId: 'order',
          orderNumber: 23,
          channel: 'DineIn',
          status: 'Delivered',
          paymentStatus: 'Paid',
          totalAmount: '9000.00',
          createdAtUtc: '2026-01-01T10:00:00Z',
        }],
        openBills: [
          {
            tableBillId: 'bill-1',
            number: 1,
            status: 'Open',
            totalAmount: '9000.00',
            lines: [line],
          },
          {
            tableBillId: 'bill-2',
            number: 2,
            status: 'Open',
            totalAmount: '0.00',
            lines: [],
          },
        ],
      },
    },
    {
      diningTableId: 'table-2',
      code: 'A2',
      name: 'Terraza',
      capacity: 2,
      status: 'Available',
      version: 'table-version-2',
      activeSession: null,
    },
    {
      diningTableId: 'table-3',
      code: 'B1',
      name: 'Barra',
      capacity: 2,
      status: 'Cleaning',
      version: 'table-version-3',
      activeSession: null,
    },
    {
      diningTableId: 'table-4',
      code: 'C1',
      name: 'Reservada',
      capacity: 2,
      status: 'OutOfService',
      version: 'table-version-4',
      activeSession: null,
    },
  ],
};

describe('TablesPageComponent', () => {
  let fixture: ComponentFixture<TablesPageComponent>;
  let http: HttpTestingController;
  let host: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(SessionService).selectedOrganizationId.set('org');
    fixture = TestBed.createComponent(TablesPageComponent);
    host = fixture.nativeElement;
  });

  afterEach(() => http.verify());

  function load(branchContext = model) {
    fixture.detectChanges();
    http.expectOne(orgContextUrl).flush([branch]);
    http.expectOne(branchContextUrl).flush(JSON.stringify(branchContext));
    fixture.detectChanges();
  }

  function currentTable(id: string): DiningTable {
    const table = fixture.componentInstance.tables().find((item) => item.diningTableId === id);
    expect(table).toBeDefined();
    return table!;
  }

  function authorizeWrite() {
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
  }

  function finishWrite(url: string, expectedBody: object) {
    authorizeWrite();
    const request = http.expectOne({ method: 'POST', url });
    expect(request.request.body).toEqual(expectedBody);
    request.flush({});
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));
    fixture.detectChanges();
  }

  it('loads authorized branch context, renders summaries, and sorts tables by code', () => {
    load();
    expect(host.querySelector('h1')?.textContent).toContain('Mesas y cuentas');
    expect(host.textContent).toContain('Pedido 23');
    expect(host.textContent).toContain('Cuenta 1');
    expect(host.textContent).toContain('Sopa');
    const labels = Array.from(host.querySelectorAll('.table-heading .eyebrow'))
      .map((item) => item.textContent?.trim());
    expect(labels).toEqual(['Mesa A2', 'Mesa A10', 'Mesa B1', 'Mesa C1']);
  });

  it('switches branch context and handles empty and retryable discovery results', () => {
    fixture.detectChanges();
    const secondBranch = { ...branch, branchId: 'branch-two', branchName: 'Sur' };
    http.expectOne(orgContextUrl).flush([branch, secondBranch]);
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));
    fixture.detectChanges();
    fixture.componentInstance.selectBranch('branch-two');
    http.expectOne(`${secondBranchRoot}/tables/context`).flush(JSON.stringify({ tables: [] }));
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay mesas configuradas');

    fixture.componentInstance.loadOrganizationContext();
    http.expectOne(orgContextUrl).flush([]);
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay sucursales disponibles');

    fixture.componentInstance.loadOrganizationContext();
    http.expectOne(orgContextUrl).flush(
      { error: 'Temporal' },
      { status: 500, statusText: 'Server Error' },
    );
    fixture.detectChanges();
    expect(host.querySelector('[role="alert"]')?.textContent)
      .toContain('Temporal');
    const retry = Array.from(host.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Reintentar');
    retry?.click();
    http.expectOne(orgContextUrl).flush([branch]);
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));
    fixture.detectChanges();
    expect(host.querySelector('[role="alert"]')).toBeNull();
    expect(host.textContent).toContain('Mesa A10');
  });

  it('ignores a late branch response after the user selects another branch', () => {
    fixture.detectChanges();
    const secondBranch = { ...branch, branchId: 'branch-two', branchName: 'Sur' };
    http.expectOne(orgContextUrl).flush([branch, secondBranch]);

    const firstBranchRequest = http.expectOne(branchContextUrl);
    fixture.componentInstance.selectBranch('branch-two');
    const secondBranchRequest = http.expectOne(`${secondBranchRoot}/tables/context`);
    secondBranchRequest.flush(JSON.stringify({
      tables: [{
        diningTableId: 'table-sur',
        code: 'S1',
        name: 'Sucursal Sur',
        capacity: 2,
        status: 'Available',
        version: 'sur-version',
        activeSession: null,
      }],
    }));
    firstBranchRequest.flush(JSON.stringify(model));
    fixture.detectChanges();

    expect(fixture.componentInstance.selectedBranchId()).toBe('branch-two');
    expect(fixture.componentInstance.tables().map((table) => table.code)).toEqual(['S1']);
    expect(host.textContent).toContain('Sucursal Sur');
    expect(host.textContent).not.toContain('Interior');
  });

  it('sends current rowversions for table and session lifecycle actions', () => {
    load();
    const component = fixture.componentInstance;

    component.openTableEditor();
    component.tableCode = 'NEW';
    component.tableName = 'Nueva';
    component.tableCapacity = 3;
    component.saveTable();
    authorizeWrite();
    const create = http.expectOne({ method: 'POST', url: `${branchRoot}/tables` });
    expect(create.request.body).toEqual({ code: 'NEW', name: 'Nueva', capacity: 3 });
    create.flush({});
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));

    component.openTableEditor(currentTable('table-1'));
    component.tableName = 'Interior editada';
    component.saveTable();
    authorizeWrite();
    const update = http.expectOne({
      method: 'PUT',
      url: `${branchRoot}/tables/table-1`,
    });
    expect(update.request.body).toEqual({
      code: 'A10',
      name: 'Interior editada',
      capacity: 4,
      expectedVersion: 'table-version-1',
    });
    update.flush({});
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));

    component.changeAvailability(currentTable('table-2'), 'out-of-service');
    finishWrite(`${branchRoot}/tables/table-2/out-of-service`, {
      expectedVersion: 'table-version-2',
    });
    component.changeAvailability(currentTable('table-4'), 'restore-service');
    finishWrite(`${branchRoot}/tables/table-4/restore-service`, {
      expectedVersion: 'table-version-4',
    });

    component.openSession(currentTable('table-2'));
    finishWrite(`${branchRoot}/tables/table-2/sessions`, { expectedVersion: 'table-version-2' });

    const source = currentTable('table-1');
    const session = source.activeSession!;
    component.beginMove(session);
    component.moveSession(source, session);
    finishWrite(`${branchRoot}/table-sessions/session/move`, {
      destinationDiningTableId: 'table-2',
      expectedSessionVersion: 'session-version',
      expectedSourceTableVersion: 'table-version-1',
      expectedDestinationTableVersion: 'table-version-2',
    });

    component.requestBill(session);
    finishWrite(`${branchRoot}/table-sessions/session/request-bill`, {
      expectedSessionVersion: 'session-version',
    });
    component.closeSession(session);
    finishWrite(`${branchRoot}/table-sessions/session/close`, {
      expectedSessionVersion: 'session-version',
    });
    component.markClean(currentTable('table-3'));
    finishWrite(`${branchRoot}/tables/table-3/mark-clean`, {
      expectedVersion: 'table-version-3',
    });
  });

  it('sends current assignment versions for split and transfer without computing totals', () => {
    load();
    const component = fixture.componentInstance;
    const session = currentTable('table-1').activeSession!;
    const bill = session.openBills[0];
    const lineRequest = [{
      orderId: 'order',
      orderLineId: 'order-line',
      quantity: 1,
      expectedAssignmentVersion: 'line-version',
    }];

    component.beginBillAction('split', bill);
    component.saveBillAction(session, bill);
    authorizeWrite();
    const split = http.expectOne({
      method: 'POST',
      url: `${branchRoot}/table-sessions/session/bills/split`,
    });
    expect(split.request.body).toEqual({ sourceTableBillId: 'bill-1', lines: lineRequest });
    split.flush({ bills: [] });
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));

    component.beginBillAction('transfer', bill);
    component.saveBillAction(session, bill);
    authorizeWrite();
    const transfer = http.expectOne({
      method: 'POST',
      url: `${branchRoot}/table-sessions/session/bills/transfer`,
    });
    expect(transfer.request.body).toEqual({
      sourceTableBillId: 'bill-1',
      destinationTableBillId: 'bill-2',
      lines: lineRequest,
    });
    transfer.flush({ bills: [] });
    http.expectOne(branchContextUrl).flush(JSON.stringify(model));
    fixture.detectChanges();
  });

  it('hides unavailable actions and reloads after conflicts without repeating the mutation', () => {
    const noCapabilities = {
      ...branch,
      canManage: false,
      canOpenSession: false,
      canMoveSession: false,
      canRequestBill: false,
      canSplitBill: false,
      canCloseSession: false,
      canMarkClean: false,
    };
    load(model);
    fixture.componentInstance.branches.set([noCapabilities]);
    fixture.detectChanges();
    const buttons = Array.from(host.querySelectorAll('button'))
      .map((button) => button.textContent?.trim())
      .join(' ');
    expect(buttons).not.toContain('Crear mesa');
    expect(buttons).not.toContain('Abrir sesión');
    expect(buttons).not.toContain('Trasladar sesión');
    expect(buttons).not.toContain('Solicitar cierre');
    expect(buttons).not.toContain('Dividir líneas');
    expect(buttons).not.toContain('Trasladar líneas a otra cuenta');

    fixture.componentInstance.branches.set([branch]);
    fixture.componentInstance.openSession(currentTable('table-2'));
    authorizeWrite();
    http.expectOne({
      method: 'POST',
      url: `${branchRoot}/tables/table-2/sessions`,
    }).flush(
      { error: 'La mesa cambió. Actualiza y vuelve a intentarlo.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(fixture.componentInstance.notice()).toContain('Los datos cambiaron; actualizando');
    const refresh = http.expectOne(branchContextUrl);
    refresh.flush(JSON.stringify(model));
    fixture.detectChanges();
    http.expectNone(`${api}/auth/antiforgery`);
    expect(fixture.componentInstance.notice()).toContain('Los datos cambiaron; actualizando');
  });

  it('preserves exact decimal tokens from JSON responses', () => {
    fixture.detectChanges();
    http.expectOne(orgContextUrl).flush([branch]);
    http.expectOne(branchContextUrl).flush(
      '{"tables":[{"diningTableId":"money-table","code":"M1","name":"Money",' +
        '"capacity":2,"status":"Occupied","version":"table-version",' +
        '"activeSession":{"tableSessionId":"money-session","status":"Active",' +
        '"version":"session-version","openedAtUtc":"2026-01-01T10:00:00Z",' +
        '"orders":[{"orderId":"money-order","orderNumber":1,"channel":"DineIn",' +
        '"status":"Delivered","paymentStatus":"Paid","totalAmount":9007199254740993,' +
        '"createdAtUtc":"2026-01-01T10:00:00Z"}],"openBills":[]}}]}',
    );
    fixture.detectChanges();
    expect(fixture.componentInstance.context()?.tables[0].activeSession?.orders[0].totalAmount)
      .toBe('9007199254740993');
  });

  it('shows API authorization messages for denied mutations', () => {
    load();
    fixture.componentInstance.openSession(currentTable('table-2'));
    authorizeWrite();
    http.expectOne({
      method: 'POST',
      url: `${branchRoot}/tables/table-2/sessions`,
    }).flush(
      { error: 'No tienes permiso para abrir sesiones.' },
      { status: 403, statusText: 'Forbidden' },
    );
    fixture.detectChanges();
    expect(host.querySelector('[role="alert"]')?.textContent)
      .toContain('No tienes permiso para abrir sesiones.');
  });

  it('opens the payment panel for its selected bill, refreshes on reopen, and updates the account total', () => {
    load();
    const summaryUrl =
      `${branchRoot}/tables/sessions/session/bills/bill-1/payment-summary`;
    const grantsUrl = `${api}/auth/organizations/org/effective-permissions`;
    const summary = {
      tableSessionId: 'session',
      sessionStatus: 'Active',
      tableBillId: 'bill-1',
      billNumber: 1,
      billStatus: 'Open',
      amount: '8800.00',
      paidAmount: '1000.00',
      balanceAmount: '7800.00',
      lines: [{
        orderId: 'order',
        orderNumber: 23,
        orderLineId: 'order-line',
        status: 'Delivered',
        assignedQuantity: 3,
        unitAmount: '2933.33',
        grossUnitAmount: '3000.00',
        grossAmount: '9000.00',
        discountAmount: '200.00',
        discountPercentage: null,
        orderDiscountPercentage: '2.2222',
        amount: '8800.00',
        paidAmount: '1000.00',
        balanceAmount: '7800.00',
      }],
      payments: [],
    };
    const toggle = () => Array.from(host.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Pagos y descuentos',
    );
    toggle()!.click();
    const firstSummaryRequest = http.expectOne(summaryUrl);
    const permissionsRequest = http.expectOne(grantsUrl);
    firstSummaryRequest.flush(JSON.stringify(summary));
    permissionsRequest.flush([{
      permissionKey: 'tables.read',
      scopeType: 'Branch',
      resourceId: 'branch',
    }]);
    fixture.detectChanges();

    expect(host.textContent).toContain('COP 7.800,00');
    expect(fixture.componentInstance.context()?.tables[0].activeSession?.openBills[0].totalAmount)
      .toBe('8800.00');
    expect(http.match(summaryUrl)).toHaveLength(0);

    Array.from(host.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Ocultar pagos y descuentos',
    )!.click();
    fixture.detectChanges();
    toggle()!.click();
    const refreshedSummaryRequest = http.expectOne(summaryUrl);
    expect(http.match(grantsUrl)).toHaveLength(0);
    refreshedSummaryRequest.flush(JSON.stringify(summary));
    fixture.detectChanges();
  });

  it('prevents changing session context while a bill payment has an unknown outcome', () => {
    load();
    fixture.componentInstance.onTableBillPaymentPendingChange({
      tableBillId: 'bill-1',
      pending: true,
    });

    fixture.componentInstance.selectBranch('branch');
    fixture.componentInstance.loadBranchContext();
    fixture.componentInstance.closeSession(currentTable('table-1').activeSession!);

    expect(fixture.componentInstance.hasPendingTablePayment()).toBe(true);
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');
    expect(fixture.componentInstance.notice()).toContain('Resuelve el cobro pendiente');
    http.expectNone(branchContextUrl);
    http.expectNone({
      method: 'POST',
      url: `${branchRoot}/table-sessions/session/close`,
    });
  });
});
