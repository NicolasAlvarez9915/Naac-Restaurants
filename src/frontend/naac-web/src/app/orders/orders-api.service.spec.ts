import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';
import { OrdersApiService } from './orders-api.service';

const branchRoot = `${environment.apiBaseUrl}/api/organizations/org`
  + '/restaurants/restaurant/branches/branch';

describe('OrdersApiService Counter payments', () => {
  let api: OrdersApiService;
  let http: HttpTestingController;
  let refreshAntiforgeryToken: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    refreshAntiforgeryToken = vi.fn(() => of(undefined));
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthApiService, useValue: { refreshAntiforgeryToken } },
      ],
    });
    api = TestBed.inject(OrdersApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('loads the payment summary as exact decimal strings from the Counter endpoint', () => {
    let response: unknown;
    api.paymentSummary('org', 'restaurant', 'branch', 'order-1').subscribe((value) => {
      response = value;
    });

    const request = http.expectOne(`${branchRoot}/orders/order-1/payment-summary`);
    expect(request.request.method).toBe('GET');
    request.flush('{"orderId":"order-1","amount":12.30,"balanceAmount":2.10}');
    expect(response).toEqual({
      orderId: 'order-1',
      amount: '12.30',
      balanceAmount: '2.10',
    });
  });

  it('loads refund context exactly and posts the strict refund payload with antiforgery', () => {
    let context: unknown;
    api.paymentRefundContext('org', 'restaurant', 'branch', 'payment-1').subscribe((value) => {
      context = value;
    });
    const contextRequest = http.expectOne(
      `${branchRoot}/payments/payment-1/refund-context`,
    );
    expect(contextRequest.request.method).toBe('GET');
    contextRequest.flush(
      '{"paymentId":"payment-1","method":"Cash","amount":7.10,'
      + '"refundedAmount":1.20,"eligibleAmount":5.90,"allocations":['
      + '{"orderId":"order-1","orderLineId":"line-1","paidAmount":7.10,'
      + '"refundedAmount":1.20,"eligibleAmount":5.90}]}',
    );
    expect(context).toEqual({
      paymentId: 'payment-1',
      method: 'Cash',
      amount: '7.10',
      refundedAmount: '1.20',
      eligibleAmount: '5.90',
      allocations: [{
        orderId: 'order-1',
        orderLineId: 'line-1',
        paidAmount: '7.10',
        refundedAmount: '1.20',
        eligibleAmount: '5.90',
      }],
    });

    const payload = '{"reasonCode":"OTHER","reasonText":"Ajuste solicitado",'
      + '"idempotencyKey":"key-1","allocations":['
      + '{"orderId":"order-1","orderLineId":"line-1","amount":5.90}]}';
    api.recordPaymentRefund(
      'org', 'restaurant', 'branch', 'payment-1', payload,
    ).subscribe();
    const refundRequest = http.expectOne({
      method: 'POST',
      url: `${branchRoot}/payments/payment-1/refunds`,
    });
    expect(refundRequest.request.body).toBe(payload);
    expect(refundRequest.request.headers.get('Content-Type')).toBe('application/json');
    refundRequest.flush('{"paymentRefundId":"refund-1","amount":5.90}');
    expect(refreshAntiforgeryToken).toHaveBeenCalledTimes(1);
  });

  it('sends discount and payment writes to their existing routes with antiforgery refresh', () => {
    const requests = [
      {
        send: () => api.applyOrderDiscount(
          'org', 'restaurant', 'branch', 'order-1', '12.5', 'version-1',
        ).subscribe(),
        url: `${branchRoot}/orders/order-1/discount`,
        method: 'PUT',
        body: '{"percentage":12.5,"expectedVersion":"version-1"}',
      },
      {
        send: () => api.removeOrderDiscount(
          'org', 'restaurant', 'branch', 'order-1', 'version-2',
        ).subscribe(),
        url: `${branchRoot}/orders/order-1/discount`,
        method: 'DELETE',
        body: '{"expectedVersion":"version-2"}',
      },
      {
        send: () => api.applyLineDiscount(
          'org', 'restaurant', 'branch', 'order-1', 'line-1', '100', 'version-3',
        ).subscribe(),
        url: `${branchRoot}/orders/order-1/lines/line-1/discount`,
        method: 'PUT',
        body: '{"percentage":100,"expectedOrderVersion":"version-3"}',
      },
      {
        send: () => api.removeLineDiscount(
          'org', 'restaurant', 'branch', 'order-1', 'line-1', 'version-4',
        ).subscribe(),
        url: `${branchRoot}/orders/order-1/lines/line-1/discount`,
        method: 'DELETE',
        body: '{"expectedOrderVersion":"version-4"}',
      },
      {
        send: () => api.recordCounterPayment(
          'org',
          'restaurant',
          'branch',
          'order-1',
          '{"method":"Card","amount":1.20,"externalReference":null,'
            + '"idempotencyKey":"key","allocations":[]}',
        ).subscribe(),
        url: `${branchRoot}/orders/order-1/payments`,
        method: 'POST',
        body: '{"method":"Card","amount":1.20,"externalReference":null,'
          + '"idempotencyKey":"key","allocations":[]}',
      },
    ];

    for (const item of requests) {
      item.send();
      const request = http.expectOne(item.url);
      expect(request.request.method).toBe(item.method);
      expect(request.request.body).toBe(item.body);
      expect(request.request.headers.get('Content-Type')).toBe('application/json');
      request.flush('{}');
    }

    expect(refreshAntiforgeryToken).toHaveBeenCalledTimes(5);
  });
});
