import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { map, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export interface TablesBranch {
  restaurantId: string;
  restaurantName: string;
  branchId: string;
  branchName: string;
  canRead: boolean;
  canManage: boolean;
  canOpenSession: boolean;
  canMoveSession: boolean;
  canRequestBill: boolean;
  canSplitBill: boolean;
  canCloseSession: boolean;
  canMarkClean: boolean;
}

export interface DiningTable {
  diningTableId: string;
  code: string;
  name: string;
  capacity: number;
  status: string;
  version: string;
  activeSession: TableSession | null;
}

export interface TableSession {
  tableSessionId: string;
  status: string;
  version: string;
  openedAtUtc: string;
  orders: TableOrder[];
  openBills: TableBill[];
}

export interface TableOrder {
  orderId: string;
  orderNumber: number;
  channel: string;
  status: string;
  paymentStatus: string;
  totalAmount: string;
  createdAtUtc: string;
}

export interface TableBill {
  tableBillId: string;
  number: number;
  status: string;
  totalAmount: string;
  lines: TableBillLine[];
}

export interface TableBillLine {
  tableBillLineId: string;
  orderId: string;
  orderLineId: string;
  productName: string;
  status: string;
  quantity: number;
  unitAmount: string;
  totalAmount: string;
  version: string;
}

export interface TablesContext {
  tables: DiningTable[];
}

export interface TableBillAssignmentInput {
  orderId: string;
  orderLineId: string;
  quantity: number;
  expectedAssignmentVersion: string;
}

export interface TableBillPaymentLine {
  orderId: string;
  orderNumber: number;
  orderLineId: string;
  status: string;
  assignedQuantity: number;
  unitAmount: string;
  grossUnitAmount: string;
  grossAmount: string;
  discountAmount: string;
  discountPercentage: string | null;
  orderDiscountPercentage: string | null;
  amount: string;
  paidAmount: string;
  balanceAmount: string;
}

export interface TableBillPaymentAllocation {
  orderId: string;
  orderLineId: string;
  amount: string;
}

export interface TableBillPayment {
  paymentId: string;
  method: 'Cash' | 'Card' | 'BankTransfer';
  amount: string;
  externalReference: string | null;
  orderId: string | null;
  tableSessionId: string | null;
  tableBillId: string | null;
  cashSessionId: string | null;
  cashMovementId: string | null;
  recordedAtUtc: string;
  allocations: TableBillPaymentAllocation[];
}

export interface TableBillPaymentSummary {
  tableSessionId: string;
  sessionStatus: string;
  tableBillId: string;
  billNumber: number;
  billStatus: string;
  amount: string;
  paidAmount: string;
  balanceAmount: string;
  lines: TableBillPaymentLine[];
  payments: TableBillPayment[];
}

@Injectable({ providedIn: 'root' })
export class TablesApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly api = `${environment.apiBaseUrl}/api/organizations`;

  organizationContext(organizationId: string) {
    return this.http.get<TablesBranch[]>(
      `${this.api}/${organizationId}/tables/context`,
    );
  }

  branchContext(organizationId: string, restaurantId: string, branchId: string) {
    return this.moneyResponse<TablesContext>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/tables/context`,
    );
  }

  createTable(organizationId: string, restaurantId: string, branchId: string, body: object) {
    return this.post(`${this.branchRoot(organizationId, restaurantId, branchId)}/tables`, body);
  }

  updateTable(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    tableId: string,
    body: object,
  ) {
    return this.put(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/tables/${tableId}`,
      body,
    );
  }

  tableAction(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    tableId: string,
    action: 'out-of-service' | 'restore-service' | 'mark-clean' | 'sessions',
    body: object,
  ) {
    return this.post(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/tables/${tableId}/${action}`,
      body,
    );
  }

  sessionAction(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    sessionId: string,
    action: 'move' | 'request-bill' | 'close' | 'bills/split' | 'bills/transfer',
    body: object,
  ) {
    return this.post(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/table-sessions/${sessionId}/${action}`,
      body,
    );
  }

  tableBillPaymentSummary(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    tableSessionId: string,
    tableBillId: string,
  ) {
    return this.moneyResponse<TableBillPaymentSummary>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/tables/sessions/${tableSessionId}/bills/${tableBillId}/payment-summary`,
    );
  }

  recordTableBillPayment(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    tableSessionId: string,
    tableBillId: string,
    serializedPayload: string,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}`
      + `/tables/sessions/${tableSessionId}/bills/${tableBillId}/payments`;
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post(url, serializedPayload, {
        headers: { 'Content-Type': 'application/json' },
        responseType: 'text',
      })),
      map((text) => this.parseMoneyResponse<TableBillPayment>(text)),
    );
  }

  private branchRoot(organizationId: string, restaurantId: string, branchId: string) {
    return `${this.api}/${organizationId}/restaurants/${restaurantId}/branches/${branchId}`;
  }

  private post(url: string, body: object) {
    return this.auth.refreshAntiforgeryToken().pipe(switchMap(() => this.http.post(url, body)));
  }

  private put(url: string, body: object) {
    return this.auth.refreshAntiforgeryToken().pipe(switchMap(() => this.http.put(url, body)));
  }

  private moneyResponse<T>(url: string) {
    return this.http.get(url, { responseType: 'text' }).pipe(
      map((text) => this.parseMoneyResponse<T>(text)),
    );
  }

  private parseMoneyResponse<T>(text: string): T {
    return JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
      if (
        [
          'amount',
          'unitAmount',
          'grossUnitAmount',
          'grossAmount',
          'discountAmount',
          'discountPercentage',
          'orderDiscountPercentage',
          'paidAmount',
          'balanceAmount',
          'totalAmount',
        ].includes(key) &&
        typeof value === 'number'
      ) {
        if (context?.source) return context.source;
        if (Math.abs(value) >= 2 ** 46)
          throw new Error('El navegador no admite esta precisión monetaria.');
        return key.includes('Percentage') ? value.toFixed(4) : value.toFixed(2);
      }
      return value;
    }) as T;
  }
}
