import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { catchError, map, of, switchMap, throwError } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export interface CashBranch {
  branchId: string;
  name: string;
  canOpen: boolean;
  canRecordMovement: boolean;
  canClose: boolean;
  canCloseWithDifference: boolean;
}

export interface CashRestaurant {
  restaurantId: string;
  name: string;
  branches: CashBranch[];
}

export interface CashSession {
  cashRegisterId: string;
  registerCode: string;
  registerName: string;
  cashSessionId: string;
  status: string;
  openingAmount: string;
  totalIn: string;
  totalOut: string;
  expectedAmount: string;
  version: string;
}

export interface CashSessionOpened {
  cashRegisterId: string;
  registerCode: string;
  registerName: string;
  cashSessionId: string;
  status: string;
  openingAmount: string;
  openedAtUtc: string;
  version: string;
}

export interface CashMovement {
  cashMovementId: string;
  cashSessionId: string;
  paymentId: string | null;
  direction: 'In' | 'Out';
  reasonCode: string;
  amount: string;
  reasonText: string | null;
  idempotencyKey: string;
  occurredAtUtc: string;
  actorUserId: string;
}

export interface CashSessionClosed {
  cashSessionId: string;
  cashRegisterId: string;
  status: string;
  openingAmount: string;
  totalIn: string;
  totalOut: string;
  closingExpectedAmount: string;
  countedAmount: string;
  differenceAmount: string;
  differenceReasonCode: string | null;
  differenceReasonText: string | null;
  closedAtUtc: string;
  version: string;
}

export interface CashMovementPayload {
  direction: 'In' | 'Out';
  reasonCode: string;
  amount: string;
  reasonText: string | null;
  idempotencyKey: string;
}

export interface CloseCashSessionPayload {
  countedAmount: string;
  differenceReasonCode: string | null;
  differenceReasonText: string | null;
  expectedVersion: string;
}

const MONEY_KEYS = new Set([
  'openingAmount',
  'totalIn',
  'totalOut',
  'expectedAmount',
  'amount',
  'countedAmount',
  'differenceAmount',
  'closingExpectedAmount',
]);

@Injectable({ providedIn: 'root' })
export class CashApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly root = `${environment.apiBaseUrl}/api/organizations`;

  context(organizationId: string) {
    return this.http.get<CashRestaurant[]>(`${this.root}/${organizationId}/cash/context`);
  }

  session(organizationId: string, restaurantId: string, branchId: string) {
    return this.read<CashSession>(`${this.branchRoot(organizationId, restaurantId, branchId)}/cash/session`)
      .pipe(
        catchError((error: unknown) =>
          error instanceof HttpErrorResponse && error.status === 404
            ? of(null)
            : throwError(() => error),
        ),
      );
  }

  openSession(organizationId: string, restaurantId: string, branchId: string, openingAmount: string) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}/cash/sessions/open`;
    return this.write<CashSessionOpened>(url, `{"openingAmount":${openingAmount}}`);
  }

  recordMovement(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    cashSessionId: string,
    payload: CashMovementPayload,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}`
      + `/cash/sessions/${cashSessionId}/movements`;
    const body = `{"direction":${JSON.stringify(payload.direction)},`
      + `"reasonCode":${JSON.stringify(payload.reasonCode)},`
      + `"amount":${payload.amount},`
      + `"reasonText":${JSON.stringify(payload.reasonText)},`
      + `"idempotencyKey":${JSON.stringify(payload.idempotencyKey)}}`;
    return this.write<CashMovement>(url, body);
  }

  closeSession(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    cashSessionId: string,
    payload: CloseCashSessionPayload,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}`
      + `/cash/sessions/${cashSessionId}/close`;
    const body = `{"countedAmount":${payload.countedAmount},`
      + `"differenceReasonCode":${JSON.stringify(payload.differenceReasonCode)},`
      + `"differenceReasonText":${JSON.stringify(payload.differenceReasonText)},`
      + `"expectedVersion":${JSON.stringify(payload.expectedVersion)}}`;
    return this.write<CashSessionClosed>(url, body);
  }

  private branchRoot(organizationId: string, restaurantId: string, branchId: string) {
    return `${this.root}/${organizationId}/restaurants/${restaurantId}/branches/${branchId}`;
  }

  private write<T>(url: string, body: string) {
    const options = { headers: { 'Content-Type': 'application/json' } };
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post(url, body, { ...options, responseType: 'text' })),
      map((text) => this.parseMoney<T>(text)),
    );
  }

  private read<T>(url: string) {
    return this.http.get(url, { responseType: 'text' }).pipe(
      map((text) => this.parseMoney<T>(text)),
    );
  }

  private parseMoney<T>(text: string): T {
    return JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
      if (MONEY_KEYS.has(key) && typeof value === 'number') {
        if (context?.source) return context.source;
        if (Math.abs(value) >= 2 ** 46)
          throw new Error('El navegador no admite esta precisión monetaria.');
        return value.toFixed(2);
      }
      return value;
    }) as T;
  }
}
