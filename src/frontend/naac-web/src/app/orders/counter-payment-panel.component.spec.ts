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
} from './orders-api.service';
import { CounterPaymentPanelComponent } from './counter-payment-panel.component';

const lineOne = {
  orderLineId: 'line-1',
  productId: 'product-1',
  productVariantId: null,
  productName: 'Producto uno',
  variantName: null,
  quantity: 1,
  unitAmount: '100.00',
  lineTotalAmount: '100.00',
  discountPercentage: null,
  orderDiscountPercentage: null,
  discountAmount: '0.00',
  netUnitAmount: '100.00',
  netTotalAmount: '100.00',
  note: null,
  status: 'Open',
  kitchenTicketId: null,
  modifiers: [],
};
const lineTwo = {
  ...lineOne,
  orderLineId: 'line-2',
  productId: 'product-2',
  productName: 'Producto dos',
  unitAmount: '200.00',
  lineTotalAmount: '200.00',
  netUnitAmount: '200.00',
  netTotalAmount: '200.00',
};
const order: Order = {
  orderId: 'order-1',
  orderNumber: 1,
  channel: 'Counter',
  tableSessionId: null,
  status: 'Submitted',
  paymentStatus: 'Unpaid',
  hasCustomer: false,
  currencyCode: 'COP',
  subtotalAmount: '300.00',
  discountAmount: '0.00',
  discountPercentage: null,
  totalAmount: '300.00',
  version: 'order-version',
  note: null,
  createdAtUtc: '2026-12-27T00:00:00Z',
  lines: [lineOne, lineTwo],
};

function summary(balance = '300.00'): CounterPaymentSummary {
  const firstBalance = balance === '0.00' || balance === '0' ? '0.00' : '100.00';
  const secondBalance = balance === '0.00' || balance === '0' ? '0.00' : '200.00';
  return {
    orderId: 'order-1',
    channel: 'Counter',
    status: 'Submitted',
    paymentStatus: balance === '0.00' || balance === '0' ? 'Paid' : 'Unpaid',
    amount: balance,
    paidAmount: balance === '0.00' || balance === '0' ? '0.00' : '0.00',
    balanceAmount: balance,
    lines: [
      {
        orderId: 'order-1',
        orderLineId: 'line-1',
        status: 'Open',
        quantity: 1,
        assignedQuantity: 1,
        unitAmount: '100.00',
        grossUnitAmount: '100.00',
        grossAmount: '100.00',
        discountAmount: '0.00',
        discountPercentage: null,
        orderDiscountPercentage: null,
        amount: firstBalance,
        paidAmount: '0.00',
        balanceAmount: firstBalance,
      },
      {
        orderId: 'order-1',
        orderLineId: 'line-2',
        status: 'Open',
        quantity: 1,
        assignedQuantity: 1,
        unitAmount: '200.00',
        grossUnitAmount: '200.00',
        grossAmount: '200.00',
        discountAmount: '0.00',
        discountPercentage: null,
        orderDiscountPercentage: null,
        amount: secondBalance,
        paidAmount: '0.00',
        balanceAmount: secondBalance,
      },
    ],
    payments: [],
  };
}

const cashSession: CashSession = {
  cashRegisterId: 'register-main',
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

const payment: RecordedPayment = {
  paymentId: 'payment-1',
  method: 'Cash',
  amount: '0.30',
  externalReference: null,
  orderId: 'order-1',
  tableSessionId: null,
  tableBillId: null,
  cashSessionId: 'cash-session',
  cashMovementId: 'cash-movement',
  recordedAtUtc: '2026-12-27T00:00:00Z',
  allocations: [],
};

const grants: EffectivePermissionGrant[] = [
  'payments.record',
  'discounts.apply',
  'cash.record_movement',
].map((permissionKey) => ({
  permissionKey,
  scopeType: 'Branch',
  resourceId: 'branch',
}));

describe('CounterPaymentPanelComponent', () => {
  let fixture: ComponentFixture<CounterPaymentPanelComponent>;
  let api: {
    paymentSummary: ReturnType<typeof vi.fn>;
    detail: ReturnType<typeof vi.fn>;
    applyOrderDiscount: ReturnType<typeof vi.fn>;
    removeOrderDiscount: ReturnType<typeof vi.fn>;
    applyLineDiscount: ReturnType<typeof vi.fn>;
    removeLineDiscount: ReturnType<typeof vi.fn>;
    recordCounterPayment: ReturnType<typeof vi.fn>;
  };

  beforeEach(async () => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn(() => 'payment-key') });
    api = {
      paymentSummary: vi.fn(() => of(summary())),
      detail: vi.fn(() => of(order)),
      applyOrderDiscount: vi.fn(() => of(order)),
      removeOrderDiscount: vi.fn(() => of(order)),
      applyLineDiscount: vi.fn(() => of(order)),
      removeLineDiscount: vi.fn(() => of(order)),
      recordCounterPayment: vi.fn(() => of(payment)),
    };
    await TestBed.configureTestingModule({
      imports: [CounterPaymentPanelComponent],
      providers: [
        provideRouter([]),
        { provide: OrdersApiService, useValue: api },
        { provide: AuthApiService, useValue: { getEffectivePermissions: () => of(grants) } },
        { provide: CashApiService, useValue: { session: () => of(cashSession) } },
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(CounterPaymentPanelComponent);
    fixture.componentRef.setInput('organizationId', 'org');
    fixture.componentRef.setInput('restaurantId', 'restaurant');
    fixture.componentRef.setInput('branchId', 'branch');
    fixture.componentRef.setInput('order', order);
    fixture.componentRef.setInput('open', true);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.destroy();
    vi.unstubAllGlobals();
  });

  it('offers refund context only for Cash payments with the effective refund permission', () => {
    const component = fixture.componentInstance;
    const currentSummary = summary();
    currentSummary.payments = [
      payment,
      { ...payment, paymentId: 'card-payment', method: 'Card' },
    ];
    component.paymentSummary.set(currentSummary);
    component.permissionGrants.set([
      ...grants,
      { permissionKey: 'payments.refund_cash', scopeType: 'Branch', resourceId: 'branch' },
    ]);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('app-payment-refund-panel').length).toBe(1);
    expect(fixture.nativeElement.textContent).toContain('Los pagos Card no se reembolsan en efectivo');
  });

  it('sums exact decimal allocations and posts one Counter payment against the open MAIN session', () => {
    const component = fixture.componentInstance;
    component.setAllocation('line-1', '0.10');
    component.setAllocation('line-2', '0.20');
    fixture.detectChanges();

    expect(component.allocationTotal()).toBe('0.30');
    expect(component.canSubmitPayment()).toBe(true);
    component.submitPayment();

    const serializedBody = api.recordCounterPayment.mock.calls[0][4] as string;
    const body = JSON.parse(serializedBody);
    expect(body).toEqual({
      method: 'Cash',
      amount: 0.3,
      externalReference: null,
      idempotencyKey: 'payment-key',
      allocations: [
        { orderId: 'order-1', orderLineId: 'line-1', amount: 0.1 },
        { orderId: 'order-1', orderLineId: 'line-2', amount: 0.2 },
      ],
    });
    expect(serializedBody).toContain('"amount":0.30');
    expect(api.paymentSummary).toHaveBeenCalledTimes(2);
  });

  it('shows API balances and refreshes the summary when the panel is reopened', () => {
    expect(fixture.nativeElement.textContent).toContain('COP 100,00');
    expect(fixture.nativeElement.textContent).toContain('COP 200,00');
    expect(api.paymentSummary).toHaveBeenCalledTimes(1);

    fixture.componentRef.setInput('open', false);
    fixture.detectChanges();
    fixture.componentRef.setInput('open', true);
    fixture.detectChanges();

    expect(api.paymentSummary).toHaveBeenCalledTimes(2);
  });

  it('requires external-payment confirmation and reuses the same body after an unknown network result', () => {
    const component = fixture.componentInstance;
    component.changePaymentMethod('Card');
    component.setAllocation('line-1', '10.00');
    expect(component.canSubmitPayment()).toBe(false);
    component.externalPaymentConfirmed.set(true);
    api.recordCounterPayment
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of(payment));

    component.submitPayment();
    expect(component.paymentOutcomeUnknown()).toBe(true);
    const firstBody = api.recordCounterPayment.mock.calls[0][4];
    expect(JSON.parse(firstBody as string).method).toBe('Card');
    component.submitPayment();

    expect(api.recordCounterPayment).toHaveBeenCalledTimes(2);
    expect(api.recordCounterPayment.mock.calls[1][4]).toBe(firstBody);
    expect(component.paymentOutcomeUnknown()).toBe(false);
  });

  it('requires acceptance confirmation for BankTransfer and rejects allocations above the line balance', () => {
    const component = fixture.componentInstance;
    component.changePaymentMethod('BankTransfer');
    component.setAllocation('line-1', '100.01');
    component.externalPaymentConfirmed.set(true);
    expect(component.canSubmitPayment()).toBe(false);
    expect(component.allocationIssue()).toContain('supera el saldo');
    component.setAllocation('line-1', '10.00');
    component.externalPaymentConfirmed.set(false);
    expect(component.canSubmitPayment()).toBe(false);
    component.externalPaymentConfirmed.set(true);
    expect(component.canSubmitPayment()).toBe(true);
    component.submitPayment();

    const body = JSON.parse(api.recordCounterPayment.mock.calls[0][4] as string);
    expect(body.method).toBe('BankTransfer');
    expect(body.allocations).toEqual([
      { orderId: 'order-1', orderLineId: 'line-1', amount: 10 },
    ]);
  });

  it('applies discounts with the current order version and does not send a zero-amount payment', () => {
    const component = fixture.componentInstance;
    const discountedOrder = {
      ...order,
      discountPercentage: '100.0000',
      discountAmount: '300.00',
      totalAmount: '0.00',
      paymentStatus: 'Paid',
      lines: order.lines?.map((line) => ({
        ...line,
        orderDiscountPercentage: '100.0000',
        discountAmount: line.lineTotalAmount,
        netTotalAmount: '0.00',
      })),
    };
    api.applyOrderDiscount.mockReturnValueOnce(of(discountedOrder));
    api.detail.mockReturnValueOnce(of(discountedOrder));
    api.paymentSummary.mockReturnValueOnce(of(summary('0')));
    component.setOrderDiscount('100');

    component.applyOrderDiscount();

    expect(api.applyOrderDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-1', '100', 'order-version',
    );
    expect(component.paymentSummary()?.paymentStatus).toBe('Paid');
    expect(component.hasBalance('0.0')).toBe(false);
    expect(component.canSubmitPayment()).toBe(false);
    component.submitPayment();
    expect(api.recordCounterPayment).not.toHaveBeenCalled();
  });

  it('uses the current order version for line discounts and refreshes after a discount conflict', () => {
    const component = fixture.componentInstance;
    component.setLineDiscount('line-1', '15');
    component.applyLineDiscount(order.lines![0]);
    expect(api.applyLineDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-1', 'line-1', '15', 'order-version',
    );

    component.currentOrder.set({
      ...order,
      discountPercentage: '5',
      lines: order.lines?.map((line) => ({ ...line, discountPercentage: '15' })),
    });
    component.removeOrderDiscount();
    component.removeLineDiscount({ ...order.lines![0], discountPercentage: '15' });
    expect(api.removeOrderDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-1', 'order-version',
    );
    expect(api.removeLineDiscount).toHaveBeenCalledWith(
      'org', 'restaurant', 'branch', 'order-1', 'line-1', 'order-version',
    );

    api.applyOrderDiscount.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 409 })),
    );
    api.detail.mockReturnValueOnce(of({ ...order, version: 'refreshed-version' }));
    component.setOrderDiscount('5');
    component.applyOrderDiscount();
    expect(component.currentOrder()?.version).toBe('refreshed-version');
    expect(component.paymentError()).toContain('El pedido cambió');
  });

  it('blocks discounts after any recorded payment and refreshes balances on payment conflict', () => {
    const component = fixture.componentInstance;
    component.paymentSummary.set({
      ...summary(),
      payments: [{ ...payment, allocations: [] }],
    });
    component.setOrderDiscount('10');
    component.applyOrderDiscount();
    expect(component.discountsLocked()).toBe(true);
    expect(api.applyOrderDiscount).not.toHaveBeenCalled();

    component.paymentSummary.set(summary());
    component.setAllocation('line-1', '10.00');
    api.recordCounterPayment.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 409 })),
    );
    component.submitPayment();
    expect(api.detail).toHaveBeenCalled();
    expect(component.paymentError()).toContain('Los saldos cambiaron');
    expect(component.paymentSummary()?.balanceAmount).toBe('300.00');
  });

  it('maps a forbidden payment response to an explicit permission error', () => {
    const component = fixture.componentInstance;
    component.setAllocation('line-1', '10.00');
    api.recordCounterPayment.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 403 })),
    );

    component.submitPayment();

    expect(component.paymentOutcomeUnknown()).toBe(false);
    expect(component.paymentError()).toBe('No tienes permiso para esta operación.');
  });
});
