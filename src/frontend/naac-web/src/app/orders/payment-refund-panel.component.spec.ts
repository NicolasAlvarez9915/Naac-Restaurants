import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';
import { PaymentRefundPanelComponent } from './payment-refund-panel.component';

const branchRoot = `${environment.apiBaseUrl}/api/organizations/org`
  + '/restaurants/restaurant/branches/branch';
const paymentId = 'payment-1';
const refundContextUrl = `${branchRoot}/payments/${paymentId}/refund-context`;
const refundUrl = `${branchRoot}/payments/${paymentId}/refunds`;

function context(eligibleAmount = '5.90') {
  const [firstEligible, secondEligible, firstRefunded, secondRefunded] =
    eligibleAmount === '0.00'
      ? ['0.00', '0.00', '5.00', '3.00']
      : eligibleAmount === '2.15'
      ? ['1.65', '0.50', '3.35', '2.50']
      : eligibleAmount === '4.90'
        ? ['3.00', '1.90', '2.00', '1.10']
        : ['4.00', '1.90', '1.00', '1.10'];
  return {
    paymentId,
    method: 'Cash',
    amount: '8.00',
    refundedAmount: eligibleAmount === '0.00'
      ? '8.00'
      : eligibleAmount === '2.15'
        ? '5.85'
        : eligibleAmount === '4.90'
          ? '3.10'
          : '2.10',
    eligibleAmount,
    allocations: [
      {
        orderId: 'order-1',
        orderLineId: 'line-1',
        productNameSnapshot: 'Pizza',
        variantNameSnapshot: 'Grande',
        lineStatus: 'Cancelled',
        paidAmount: '5.00',
        refundedAmount: firstRefunded,
        eligibleAmount: firstEligible,
      },
      {
        orderId: 'order-2',
        orderLineId: 'line-2',
        productNameSnapshot: 'Sopa',
        variantNameSnapshot: null,
        lineStatus: 'Cancelled',
        paidAmount: '3.00',
        refundedAmount: secondRefunded,
        eligibleAmount: secondEligible,
      },
      {
        orderId: 'order-3',
        orderLineId: 'line-3',
        productNameSnapshot: 'Jugo',
        variantNameSnapshot: null,
        lineStatus: 'Open',
        paidAmount: '1.00',
        refundedAmount: '0.00',
        eligibleAmount: '0.00',
      },
    ],
  };
}

describe('PaymentRefundPanelComponent', () => {
  let fixture: ComponentFixture<PaymentRefundPanelComponent>;
  let http: HttpTestingController;
  let host: HTMLElement;

  beforeEach(() => {
    vi.stubGlobal('crypto', { randomUUID: vi.fn(() => 'refund-idempotency-key') });
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [PaymentRefundPanelComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: AuthApiService,
          useValue: { refreshAntiforgeryToken: () => of(undefined) },
        },
      ],
    });
    fixture = TestBed.createComponent(PaymentRefundPanelComponent);
    fixture.componentRef.setInput('organizationId', 'org');
    fixture.componentRef.setInput('restaurantId', 'restaurant');
    fixture.componentRef.setInput('branchId', 'branch');
    fixture.componentRef.setInput('paymentId', paymentId);
    fixture.componentRef.setInput('canRefund', true);
    fixture.detectChanges();
    host = fixture.nativeElement as HTMLElement;
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.restoreAllMocks();
  });

  function click(label: string): void {
    const button = Array.from(host.querySelectorAll('button'))
      .find((item) => item.textContent?.trim() === label)!;
    button.click();
    fixture.detectChanges();
  }

  function loadContext(): void {
    click('Consultar elegibilidad de reembolso');
    http.expectOne(refundContextUrl).flush(context());
    fixture.detectChanges();
  }

  function setAmount(index: number, value: string): void {
    const inputs = host.querySelectorAll('input');
    const input = inputs[index] as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('limits allocations to context balances, builds the exact payload and refreshes after refund', () => {
    loadContext();
    expect(host.textContent).toContain('Pizza');
    expect(host.textContent).toContain('Grande');
    expect(host.textContent).toContain('Jugo');

    setAmount(0, '4.01');
    expect(host.textContent).toContain('supera el saldo reembolsable');
    expect(
      Array.from(host.querySelectorAll('button'))
        .find((item) =>
          item.textContent?.includes('Confirmar reembolso en efectivo'),
        )?.disabled,
    ).toBe(true);

    setAmount(0, '0');
    expect(host.textContent).toContain('mayor que cero');
    setAmount(0, '2.35');
    setAmount(1, '1.40');

    const reason = host.querySelector('select') as HTMLSelectElement;
    reason.value = 'OTHER';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(host.textContent).toContain('Describe el motivo');

    const detail = host.querySelector('textarea') as HTMLTextAreaElement;
    detail.value = 'Ajuste autorizado';
    detail.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    click('Confirmar reembolso en efectivo');

    const request = http.expectOne({ method: 'POST', url: refundUrl });
    const payload = JSON.parse(request.request.body as string) as {
      reasonCode: string;
      reasonText: string;
      idempotencyKey: string;
      allocations: Array<{ orderId: string; orderLineId: string; amount: number }>;
      amount?: number;
    };
    expect(Object.keys(payload).sort()).toEqual([
      'allocations',
      'idempotencyKey',
      'reasonCode',
      'reasonText',
    ]);
    expect(payload.reasonCode).toBe('OTHER');
    expect(payload.reasonText).toBe('Ajuste autorizado');
    expect(payload.idempotencyKey).toBe('refund-idempotency-key');
    expect(payload.allocations).toEqual([
      { orderId: 'order-1', orderLineId: 'line-1', amount: 2.35 },
      { orderId: 'order-2', orderLineId: 'line-2', amount: 1.4 },
    ]);
    request.flush({
      paymentRefundId: 'refund-1',
      paymentId,
      cashSessionId: 'cash-session',
      amount: 3.75,
      reasonCode: 'OTHER',
      reasonText: 'Ajuste autorizado',
      refundedAtUtc: '2027-01-01T00:00:00Z',
      cashMovementId: 'cash-movement',
      allocations: payload.allocations,
    });
    http.expectOne(refundContextUrl).flush(context('2.15'));
    fixture.detectChanges();
    expect(host.textContent).toContain('Reembolso confirmado');
    expect(host.textContent).toContain('cash-movement');
    expect(fixture.componentInstance.refundContext()?.eligibleAmount).toBe('2.15');
  });

  it('retries an unknown result with the identical payload and idempotency key', () => {
    loadContext();
    setAmount(0, '1.00');
    const reason = host.querySelector('select') as HTMLSelectElement;
    reason.value = 'CUSTOMER_REQUEST';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar reembolso en efectivo');
    const first = http.expectOne({ method: 'POST', url: refundUrl });
    const originalBody = first.request.body;
    first.error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('resultado aún es desconocido');

    click('Reintentar el mismo reembolso');
    const retry = http.expectOne({ method: 'POST', url: refundUrl });
    expect(retry.request.body).toBe(originalBody);
    retry.flush({
      paymentRefundId: 'refund-2',
      paymentId,
      cashSessionId: 'cash-session',
      amount: 1,
      reasonCode: 'CUSTOMER_REQUEST',
      reasonText: null,
      refundedAtUtc: '2027-01-01T00:00:00Z',
      cashMovementId: 'cash-movement-2',
      allocations: [],
    });
    http.expectOne(refundContextUrl).flush(context('4.90'));
    fixture.detectChanges();
  });

  it('does not re-send a conflict and refreshes the eligible context for review', () => {
    loadContext();
    setAmount(0, '1.00');
    const reason = host.querySelector('select') as HTMLSelectElement;
    reason.value = 'CUSTOMER_REQUEST';
    reason.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    click('Confirmar reembolso en efectivo');
    http.expectOne({ method: 'POST', url: refundUrl }).flush(
      { error: 'No hay una sesión MAIN abierta.' },
      { status: 409, statusText: 'Conflict' },
    );
    http.expectOne(refundContextUrl).flush(context());
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay una sesión MAIN abierta.');
    expect(host.textContent).toContain('revisa los saldos');
    http.expectNone({ method: 'POST', url: refundUrl });
  });

  it('explains when a Cash payment has no eligible amount and exposes no refund form', () => {
    click('Consultar elegibilidad de reembolso');
    http.expectOne(refundContextUrl).flush(context('0.00'));
    fixture.detectChanges();

    expect(host.textContent).toContain('No hay saldo elegible');
    expect(host.textContent).toContain('Open');
    expect(host.querySelectorAll('input').length).toBe(0);
    expect(host.textContent).not.toContain('Confirmar reembolso en efectivo');
  });
});
