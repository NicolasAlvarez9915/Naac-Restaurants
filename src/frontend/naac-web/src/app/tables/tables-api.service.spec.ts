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
import { TablesApiService } from './tables-api.service';

const branchRoot = `${environment.apiBaseUrl}/api/organizations/org`
  + '/restaurants/restaurant/branches/branch';
const sessionId = 'table-session';
const billId = 'table-bill';

describe('TablesApiService DineIn payments', () => {
  let api: TablesApiService;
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
    api = TestBed.inject(TablesApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('loads exact account balances from the session-and-bill summary route', () => {
    let response: unknown;
    api.tableBillPaymentSummary('org', 'restaurant', 'branch', sessionId, billId)
      .subscribe((value) => { response = value; });

    const request = http.expectOne(
      `${branchRoot}/tables/sessions/${sessionId}/bills/${billId}/payment-summary`,
    );
    expect(request.request.method).toBe('GET');
    request.flush('{"tableSessionId":"table-session","tableBillId":"table-bill",'
      + '"amount":30.30,"paidAmount":10.10,"balanceAmount":20.20,'
      + '"lines":[{"orderId":"order-a","orderNumber":7,"orderLineId":"line-a",'
      + '"grossAmount":11.10,"discountAmount":1.00,"amount":10.10,'
      + '"paidAmount":0,"balanceAmount":10.10}]}');

    expect(response).toEqual({
      tableSessionId: sessionId,
      tableBillId: billId,
      amount: '30.30',
      paidAmount: '10.10',
      balanceAmount: '20.20',
      lines: [{
        orderId: 'order-a',
        orderNumber: 7,
        orderLineId: 'line-a',
        grossAmount: '11.10',
        discountAmount: '1.00',
        amount: '10.10',
        paidAmount: '0',
        balanceAmount: '10.10',
      }],
    });
  });

  it('refreshes antiforgery and preserves the exact decimal payment body on the bill route', () => {
    const body = '{"method":"Card","amount":0.30,"externalReference":"ref-1",'
      + '"idempotencyKey":"stable-key","allocations":['
      + '{"orderId":"order-a","orderLineId":"line-a","amount":0.10},'
      + '{"orderId":"order-b","orderLineId":"line-b","amount":0.20}]}';
    let response: unknown;
    api.recordTableBillPayment(
      'org', 'restaurant', 'branch', sessionId, billId, body,
    ).subscribe((value) => { response = value; });

    const request = http.expectOne(
      `${branchRoot}/tables/sessions/${sessionId}/bills/${billId}/payments`,
    );
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Content-Type')).toBe('application/json');
    expect(request.request.body).toBe(body);
    request.flush('{"paymentId":"payment","method":"Card","amount":0.30,'
      + '"externalReference":"ref-1","allocations":[]}');

    expect(refreshAntiforgeryToken).toHaveBeenCalledOnce();
    expect(response).toEqual({
      paymentId: 'payment',
      method: 'Card',
      amount: '0.30',
      externalReference: 'ref-1',
      allocations: [],
    });
  });
});
