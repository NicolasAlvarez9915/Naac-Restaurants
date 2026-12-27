import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { CashApiService } from './cash-api.service';

const api = `${environment.apiBaseUrl}/api`;
const branchRoot = `${api}/organizations/org/restaurants/restaurant/branches/branch`;

describe('CashApiService', () => {
  let service: CashApiService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    service = TestBed.inject(CashApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('loads cash branch context for the selected organization', () => {
    let result: unknown;
    service.context('org').subscribe((value) => result = value);
    const request = http.expectOne(`${api}/organizations/org/cash/context`);
    expect(request.request.method).toBe('GET');
    request.flush([]);
    expect(result).toEqual([]);
  });

  it('treats a 404 session response as no open session', () => {
    let result: unknown = 'pending';
    service.session('org', 'restaurant', 'branch').subscribe((value) => result = value);
    http.expectOne(`${branchRoot}/cash/session`).flush(null, {
      status: 404,
      statusText: 'Not Found',
    });
    expect(result).toBeNull();
  });

  it('opens the selected branch register with exact decimal input', () => {
    service.openSession('org', 'restaurant', 'branch', '99999999999999999.99').subscribe();
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'open-token' });
    const request = http.expectOne(`${branchRoot}/cash/sessions/open`);
    expect(request.request.body).toBe('{"openingAmount":99999999999999999.99}');
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('open-token');
    request.flush('{}');
  });

  it('refreshes antiforgery and preserves decimal text and movement idempotency key', () => {
    const payload = {
      direction: 'Out' as const,
      reasonCode: 'OTHER',
      amount: '99999999999999999.99',
      reasonText: 'Compra menor',
      idempotencyKey: 'key-123',
    };
    let result: unknown;
    service.recordMovement('org', 'restaurant', 'branch', 'session', payload)
      .subscribe((value) => result = value);

    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const request = http.expectOne(`${branchRoot}/cash/sessions/session/movements`);
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    expect(request.request.body).toBe(
      '{"direction":"Out","reasonCode":"OTHER","amount":99999999999999999.99,'
      + '"reasonText":"Compra menor","idempotencyKey":"key-123"}',
    );
    request.flush('{"cashMovementId":"movement","amount":12.30}');
    expect(result).toMatchObject({ cashMovementId: 'movement', amount: '12.30' });
  });

  it('sends expected close version and reason fields', () => {
    service.closeSession('org', 'restaurant', 'branch', 'session', {
      countedAmount: '100.00',
      differenceReasonCode: null,
      differenceReasonText: null,
      expectedVersion: 'AAECAwQFBgc=',
    }).subscribe();

    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'close-token' });
    const request = http.expectOne(`${branchRoot}/cash/sessions/session/close`);
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('close-token');
    expect(request.request.body).toBe(
      '{"countedAmount":100.00,"differenceReasonCode":null,'
      + '"differenceReasonText":null,"expectedVersion":"AAECAwQFBgc="}',
    );
    request.flush('{}');
  });
});
