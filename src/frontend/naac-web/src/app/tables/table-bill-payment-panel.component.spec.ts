import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { CashApiService, CashSession } from '../cash/cash-api.service';
import {
  CounterPaymentSummary,
  Order,
  OrdersApiService,
  RecordedPayment,
} from '../orders/orders-api.service';
import {
  TableBill,
  TableBillPayment,
  TableBillPaymentSummary,
  TableSession,
  TablesApiService,
} from './tables-api.service';
import { TableBillPaymentPanelComponent } from './table-bill-payment-panel.component';

const assignedLineA = {
  tableBillLineId: 'bill-line-a',
  orderId: 'order-a',
  orderLineId: 'line-a',
  productName: 'Sopa',
  status: 'Delivered',
  quantity: 1,
  unitAmount: '10.00',
  totalAmount: '10.00',
  version: 'assignment-version-a',
};
const assignedLineB = {
  ...assignedLineA,
  tableBillLineId: 'bill-line-b',
  orderId: 'order-b',
  orderLineId: 'line-b',
  productName: 'Jugo',
  unitAmount: '20.00',
  totalAmount: '20.00',
  version: 'assignment-version-b',
};
const canceledLine = {
  ...assignedLineA,
  tableBillLineId: 'bill-line-canceled',
  orderLineId: 'line-canceled',
  productName: 'Línea cancelada',
  status: 'Cancelled',
  unitAmount: '50.00',
  totalAmount: '50.00',
};

const bill: TableBill = {
  tableBillId: 'bill-1',
  number: 1,
  status: 'Open',
  totalAmount: '30.00',
  lines: [assignedLineA, assignedLineB, canceledLine],
};
const session: TableSession = {
  tableSessionId: 'session-1',
  status: 'Active',
  version: 'session-version',
  openedAtUtc: '2026-12-27T00:00:00Z',
  orders: [],
  openBills: [bill],
};

function order(orderId: string, orderLineId: string, name: string, amount: string): Order {
  return {
    orderId,
    orderNumber: orderId === 'order-a' ? 23 : 24,
    channel: 'DineIn',
    tableSessionId: 'session-1',
    status: 'Submitted',
    paymentStatus: 'Unpaid',
    hasCustomer: false,
    currencyCode: 'COP',
    subtotalAmount: amount,
    discountAmount: '0.00',
    discountPercentage: null,
    totalAmount: amount,
    version: `version-${orderId}`,
    note: null,
    createdAtUtc: '2026-12-27T00:00:00Z',
    lines: [{
      orderLineId,
      productId: `product-${orderId}`,
      productVariantId: null,
      productName: name,
      variantName: null,
      quantity: 1,
      unitAmount: amount,
      lineTotalAmount: amount,
      discountPercentage: null,
      orderDiscountPercentage: null,
      discountAmount: '0.00',
      netUnitAmount: amount,
      netTotalAmount: amount,
      note: null,
      status: 'Delivered',
      kitchenTicketId: null,
      modifiers: [],
    }],
  };
}

const orderA = order('order-a', 'line-a', 'Sopa', '10.00');
const orderB = order('order-b', 'line-b', 'Jugo', '20.00');

function billSummary(
  amount = '30.00',
  billStatus = 'Open',
  sessionStatus = 'Active',
): TableBillPaymentSummary {
  const isZero = amount === '0' || amount === '0.00';
  return {
    tableSessionId: 'session-1',
    sessionStatus,
    tableBillId: 'bill-1',
    billNumber: 1,
    billStatus,
    amount,
    paidAmount: isZero ? '0.00' : '0.00',
    balanceAmount: amount,
    lines: [
      {
        orderId: 'order-a',
        orderNumber: 23,
        orderLineId: 'line-a',
        status: 'Delivered',
        assignedQuantity: 1,
        unitAmount: isZero ? '0.00' : '10.00',
        grossUnitAmount: '10.00',
        grossAmount: '10.00',
        discountAmount: isZero ? '10.00' : '0.00',
        discountPercentage: null,
        orderDiscountPercentage: isZero ? '100.0000' : null,
        amount: isZero ? '0.00' : '10.00',
        paidAmount: '0.00',
        balanceAmount: isZero ? '0.00' : '10.00',
      },
      {
        orderId: 'order-b',
        orderNumber: 24,
        orderLineId: 'line-b',
        status: 'Delivered',
        assignedQuantity: 1,
        unitAmount: isZero ? '0.00' : '20.00',
        grossUnitAmount: '20.00',
        grossAmount: '20.00',
        discountAmount: isZero ? '20.00' : '0.00',
        discountPercentage: null,
        orderDiscountPercentage: isZero ? '100.0000' : null,
        amount: isZero ? '0.00' : '20.00',
        paidAmount: '0.00',
        balanceAmount: isZero ? '0.00' : '20.00',
      },
    ],
    payments: [],
  };
}

function orderPaymentSummary(orderId: string, amount: string): CounterPaymentSummary {
  return {
    orderId,
    channel: 'DineIn',
    status: 'Submitted',
    paymentStatus: 'Unpaid',
    amount,
    paidAmount: '0.00',
    balanceAmount: amount,
    lines: [],
    payments: [],
  };
}

const permissions: EffectivePermissionGrant[] = [
  'tables.read',
  'payments.record',
  'discounts.apply',
  'orders.read',
  'cash.record_movement',
].map((permissionKey) => ({
  permissionKey,
  scopeType: 'Branch',
  resourceId: 'branch',
}));

const cashSession: CashSession = {
  cashRegisterId: 'cash-main',
  registerCode: 'MAIN',
  registerName: 'Caja principal',
  cashSessionId: 'cash-session',
  status: 'Open',
  openingAmount: '0.00',
  totalIn: '0.00',
  totalOut: '0.00',
  expectedAmount: '0.00',
  version: 'cash-version',
};

const receipt: TableBillPayment = {
  paymentId: 'payment-1',
  method: 'Cash',
  amount: '0.30',
  externalReference: null,
  orderId: null,
  tableSessionId: 'session-1',
  tableBillId: 'bill-1',
  cashSessionId: 'cash-session',
  cashMovementId: 'cash-movement',
  recordedAtUtc: '2026-12-27T00:00:00Z',
  allocations: [],
};
const orderPayment: RecordedPayment = {
  ...receipt,
  orderId: 'order-a',
  tableSessionId: null,
  tableBillId: null,
  allocations: [],
};

describe('TableBillPaymentPanelComponent', () => {
  let fixture: ComponentFixture<TableBillPaymentPanelComponent>;
  let tablesApi: {
    tableBillPaymentSummary: ReturnType<typeof vi.fn>;
    recordTableBillPayment: ReturnType<typeof vi.fn>;
  };
  let ordersApi: {
    detail: ReturnType<typeof vi.fn>;
    paymentSummary: ReturnType<typeof vi.fn>;
    applyOrderDiscount: ReturnType<typeof vi.fn>;
    removeOrderDiscount: ReturnType<typeof vi.fn>;
    applyLineDiscount: ReturnType<typeof vi.fn>;
    removeLineDiscount: ReturnType<typeof vi.fn>;
  };
  let cashApi: { session: ReturnType<typeof vi.fn> };

  beforeEach(async () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn(() => 'payment-key') });
    tablesApi = {
      tableBillPaymentSummary: vi.fn(() => of(billSummary())),
      recordTableBillPayment: vi.fn(() => of(receipt)),
    };
    ordersApi = {
      detail: vi.fn((_org: string, _restaurant: string, _branch: string, orderId: string) =>
        of(orderId === 'order-a' ? orderA : orderB)),
      paymentSummary: vi.fn((_org: string, _restaurant: string, _branch: string, orderId: string) =>
        of(orderPaymentSummary(orderId, orderId === 'order-a' ? '10.00' : '20.00'))),
      applyOrderDiscount: vi.fn(() => of(orderA)),
      removeOrderDiscount: vi.fn(() => of(orderA)),
      applyLineDiscount: vi.fn(() => of(orderA)),
      removeLineDiscount: vi.fn(() => of(orderA)),
    };
    cashApi = { session: vi.fn(() => of(cashSession)) };
    await TestBed.configureTestingModule({
      imports: [TableBillPaymentPanelComponent],
      providers: [
        provideRouter([]),
        { provide: TablesApiService, useValue: tablesApi },
        { provide: OrdersApiService, useValue: ordersApi },
        { provide: AuthApiService, useValue: { getEffectivePermissions: () => of(permissions) } },
        { provide: CashApiService, useValue: cashApi },
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(TableBillPaymentPanelComponent);
    fixture.componentRef.setInput('organizationId', 'org');
    fixture.componentRef.setInput('restaurantId', 'restaurant');
    fixture.componentRef.setInput('branchId', 'branch');
    fixture.componentRef.setInput('session', session);
    fixture.componentRef.setInput('bill', bill);
    fixture.detectChanges();
    fixture.componentInstance.togglePanel();
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.destroy();
    vi.unstubAllGlobals();
  });

  it('offers refund context only for Cash payments with the effective refund permission', () => {
    const component = fixture.componentInstance;
    const currentSummary = billSummary();
    currentSummary.payments = [
      receipt,
      { ...receipt, paymentId: 'card-payment', method: 'Card' },
    ];
    component.paymentSummary.set(currentSummary);
    component.permissionGrants.set([
      ...permissions,
      { permissionKey: 'payments.refund_cash', scopeType: 'Branch', resourceId: 'branch' },
    ]);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('app-payment-refund-panel').length).toBe(1);
    expect(fixture.nativeElement.textContent).toContain('Los pagos Card no se reembolsan en efectivo');
  });

  it('renders only the API-assigned account lines and submits exact multi-order allocations', () => {
    const component = fixture.componentInstance;
    expect(fixture.nativeElement.textContent).toContain('Sopa');
    expect(fixture.nativeElement.textContent).toContain('Jugo');
    expect(fixture.nativeElement.textContent).not.toContain('Línea cancelada');
    expect(fixture.nativeElement.textContent).toContain('COP 30,00');

    component.setAllocation({
      ...component.paymentLines()[0],
      orderId: 'other-order',
      orderLineId: 'line-from-other-bill',
    }, '99.00');
    component.setAllocation(component.paymentLines()[0], '10.01');
    expect(component.allocationIssue()).toContain('supera el saldo');
    component.setAllocation(component.paymentLines()[0], '0.10');
    component.setAllocation(component.paymentLines()[1], '0.20');
    expect(component.allocationTotal()).toBe('0.30');
    expect(component.canSubmitPayment()).toBe(true);
    component.submitPayment();

    const body = tablesApi.recordTableBillPayment.mock.calls[0][5] as string;
    expect(body).toContain('"amount":0.30');
    expect(JSON.parse(body)).toMatchObject({
      method: 'Cash',
      amount: 0.3,
      idempotencyKey: 'payment-key',
      allocations: [
        { orderId: 'order-a', orderLineId: 'line-a', amount: 0.1 },
        { orderId: 'order-b', orderLineId: 'line-b', amount: 0.2 },
      ],
    });
    expect(tablesApi.tableBillPaymentSummary).toHaveBeenCalledTimes(2);
  });

  it('uses current order versions for DineIn discounts and blocks them after an order payment', () => {
    const component = fixture.componentInstance;
    component.setOrderDiscount('order-a', '15');
    component.applyOrderDiscount('order-a');
    expect(ordersApi.applyOrderDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-a', '15', 'version-order-a',
    );

    component.setLineDiscount('order-a', 'line-a', '5');
    component.applyLineDiscount('order-a', 'line-a');
    expect(ordersApi.applyLineDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-a', 'line-a', '5', 'version-order-a',
    );

    component.orderPaymentSummaries.update((current) => ({
      ...current,
      'order-a': {
        ...orderPaymentSummary('order-a', '10.00'),
        payments: [orderPayment],
      },
    }));
    component.applyLineDiscount('order-a', 'line-a');
    expect(component.discountsLocked('order-a')).toBe(true);
    expect(ordersApi.applyLineDiscount).toHaveBeenCalledTimes(1);
  });

  it('removes general and line discounts with the current version and refreshes after a conflict', () => {
    const component = fixture.componentInstance;
    const discountedOrder = {
      ...orderA,
      discountPercentage: '10.0000',
      lines: orderA.lines?.map((line) => ({ ...line, discountPercentage: '5.0000' })),
    };
    component.orderDetails.update((current) => ({ ...current, 'order-a': discountedOrder }));
    component.removeOrderDiscount('order-a');
    expect(ordersApi.removeOrderDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-a', 'version-order-a',
    );

    component.orderDetails.update((current) => ({ ...current, 'order-a': discountedOrder }));
    component.removeLineDiscount('order-a', 'line-a');
    expect(ordersApi.removeLineDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-a', 'line-a', 'version-order-a',
    );

    ordersApi.applyLineDiscount.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({
        status: 409,
        error: '{"error":"El pedido cambió."}',
      })),
    );
    component.setLineDiscount('order-a', 'line-a', '7');
    component.applyLineDiscount('order-a', 'line-a');
    expect(component.paymentError()).toContain('El pedido cambió');
    expect(component.orderFor('order-a')?.version).toBe('version-order-a');
  });

  it('blocks Cash without an open MAIN session and requires confirmation for BankTransfer', () => {
    const component = fixture.componentInstance;
    cashApi.session.mockReturnValue(of(null));
    component.changePaymentMethod('Cash');
    component.setAllocation(component.paymentLines()[0], '5.00');
    expect(component.cashCheckState()).toBe('closed');
    expect(component.canSubmitPayment()).toBe(false);
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment).not.toHaveBeenCalled();

    component.changePaymentMethod('BankTransfer');
    component.externalPaymentConfirmed.set(false);
    expect(component.canSubmitPayment()).toBe(false);
    component.externalPaymentConfirmed.set(true);
    expect(component.canSubmitPayment()).toBe(true);
    component.submitPayment();
    expect(JSON.parse(
      tablesApi.recordTableBillPayment.mock.calls[0][5] as string,
    ).method).toBe('BankTransfer');
  });

  it('sends one complete payment when every account-line balance is assigned', () => {
    const component = fixture.componentInstance;
    component.setAllocation(component.paymentLines()[0], '10.00');
    component.setAllocation(component.paymentLines()[1], '20.00');
    expect(component.allocationTotal()).toBe('30.00');
    component.submitPayment();
    const requestBody = tablesApi.recordTableBillPayment.mock.calls[0][5] as string;
    expect(requestBody).toContain('"amount":30.00');
    expect(JSON.parse(requestBody).allocations).toHaveLength(2);
  });

  it('preserves the same Card payload after an unknown result and refreshes on conflict', () => {
    const component = fixture.componentInstance;
    component.changePaymentMethod('Card');
    component.setAllocation(component.paymentLines()[0], '10.00');
    expect(component.canSubmitPayment()).toBe(false);
    component.externalPaymentConfirmed.set(true);
    tablesApi.recordTableBillPayment
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of(receipt));
    component.submitPayment();
    const firstBody = tablesApi.recordTableBillPayment.mock.calls[0][5];
    expect(component.paymentOutcomeUnknown()).toBe(true);
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment.mock.calls[1][5]).toBe(firstBody);
    expect(JSON.parse(firstBody as string).method).toBe('Card');

    component.setAllocation(component.paymentLines()[0], '5.00');
    tablesApi.recordTableBillPayment.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({
        status: 409,
        error: '{"error":"La cuenta cambió."}',
      })),
    );
    component.submitPayment();
    expect(component.paymentSummary()?.balanceAmount).toBe('30.00');
    expect(component.allocations()).toEqual({});
    expect(component.paymentError()).toContain('La cuenta o sus saldos cambiaron');
  });

  it('does not post zero or closed-account payments and explains forbidden writes', () => {
    const component = fixture.componentInstance;
    component.paymentSummary.set(billSummary('0.00'));
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment).not.toHaveBeenCalled();

    component.paymentSummary.set(billSummary('30.00', 'Closed'));
    component.setAllocation(component.paymentLines()[0], '1.00');
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment).not.toHaveBeenCalled();

    component.paymentSummary.set(billSummary('30.00', 'Open', 'Closed'));
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment).not.toHaveBeenCalled();

    component.paymentSummary.set(billSummary());
    component.setAllocation(component.paymentLines()[0], '1.00');
    tablesApi.recordTableBillPayment.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 403 })),
    );
    component.submitPayment();
    expect(component.paymentError()).toBe('No tienes permiso para esta operación.');
    expect(component.paymentNotice()).toBe('');
  });

  it('refreshes DineIn bill totals after a 100-percent order discount without posting zero payment', () => {
    const component = fixture.componentInstance;
    const zeroSummary = billSummary('0');
    const updatedOrderA = {
      ...orderA,
      discountPercentage: '100.0000',
      discountAmount: '10.00',
      totalAmount: '0.00',
      paymentStatus: 'Paid',
    };
    ordersApi.applyOrderDiscount.mockReturnValueOnce(of(updatedOrderA));
    ordersApi.detail.mockReturnValueOnce(of(updatedOrderA));
    tablesApi.tableBillPaymentSummary.mockReturnValueOnce(of(zeroSummary));
    component.setOrderDiscount('order-a', '100');
    component.applyOrderDiscount('order-a');

    expect(component.paymentSummary()?.balanceAmount).toBe('0');
    expect(component.hasBalance('0')).toBe(false);
    expect(component.canSubmitPayment()).toBe(false);
    component.submitPayment();
    expect(tablesApi.recordTableBillPayment).not.toHaveBeenCalled();
  });
});
