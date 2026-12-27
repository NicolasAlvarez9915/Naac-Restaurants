import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { map, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';
import { Sale } from '../catalog/catalog-api.service';

export interface OrdersBranch {
  branchId: string;
  name: string;
  canRead: boolean;
  canCreate: boolean;
  canSubmit: boolean;
  canCancelUnservedLines: boolean;
  canCorrectDeliveryError: boolean;
  canMarkDelivered: boolean;
  canReadCustomers: boolean;
}

export interface OrdersRestaurant {
  restaurantId: string;
  name: string;
  branches: OrdersBranch[];
}

export interface CreateOrderLine {
  productId: string;
  productVariantId: string | null;
  quantity: number;
  note: string | null;
  modifierOptionIds: string[];
}

interface CreateOrderBasePayload {
  customerId: string | null;
  note: string | null;
  idempotencyKey: string;
  lines: CreateOrderLine[];
}

export type CreateOrderPayload =
  | (CreateOrderBasePayload & {
      channel: 'Counter';
    })
  | (CreateOrderBasePayload & {
      channel: 'DineIn';
      tableSessionId: string;
    });

export interface OrderCustomer {
  customerId: string;
  displayName: string;
}

export interface OrderModifier {
  modifierGroupId: string;
  modifierOptionId: string;
  groupName: string;
  optionName: string;
  unitAmount: string;
}

export interface DeliveryCorrectionLink {
  correctionId: string;
  originalOrderLineId: string;
  replacementOrderLineId: string;
  actualDeliveredProductId: string;
  actualDeliveredProductVariantId: string | null;
  actualDeliveredProductName: string;
  actualDeliveredVariantName: string | null;
  reasonCode: string;
  reasonText: string | null;
}

export interface OrderLine {
  orderLineId: string;
  productId: string;
  productVariantId: string | null;
  productName: string;
  variantName: string | null;
  quantity: number;
  unitAmount: string;
  lineTotalAmount: string;
  discountPercentage: string | null;
  orderDiscountPercentage: string | null;
  discountAmount: string;
  netUnitAmount: string;
  netTotalAmount: string;
  note: string | null;
  status: string;
  kitchenTicketId: string | null;
  modifiers: OrderModifier[];
  deliveryCorrections?: DeliveryCorrectionLink[];
}

export interface Order {
  orderId: string;
  orderNumber: number;
  channel: string;
  tableSessionId: string | null;
  status: string;
  paymentStatus: string;
  customerId?: string;
  hasCustomer: boolean;
  currencyCode: string;
  subtotalAmount: string;
  discountAmount: string;
  discountPercentage: string | null;
  totalAmount: string;
  version: string;
  note: string | null;
  createdAtUtc: string;
  lines?: OrderLine[] | null;
}

export interface OrderPage {
  items: Order[];
  nextCursor: string | null;
}

export interface CounterPaymentLine {
  orderId: string;
  orderLineId: string;
  status: string;
  quantity: number;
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

export interface PaymentAllocation {
  orderId: string;
  orderLineId: string;
  amount: string;
}

export interface RecordedPayment {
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
  allocations: PaymentAllocation[];
}

export interface PaymentRefundContextAllocation {
  orderId: string;
  orderLineId: string;
  productNameSnapshot: string;
  variantNameSnapshot: string | null;
  lineStatus: string;
  paidAmount: string;
  refundedAmount: string;
  eligibleAmount: string;
}

export interface PaymentRefundContext {
  paymentId: string;
  method: 'Cash' | 'Card' | 'BankTransfer';
  amount: string;
  refundedAmount: string;
  eligibleAmount: string;
  allocations: PaymentRefundContextAllocation[];
}

export interface PaymentRefundAllocation {
  orderId: string;
  orderLineId: string;
  amount: string;
}

export interface PaymentRefundResponse {
  paymentRefundId: string;
  paymentId: string;
  cashSessionId: string;
  amount: string;
  reasonCode: string;
  reasonText: string | null;
  refundedAtUtc: string;
  cashMovementId: string;
  allocations: PaymentRefundAllocation[];
}

export interface CounterPaymentSummary {
  orderId: string;
  channel: string;
  status: string;
  paymentStatus: string;
  amount: string;
  paidAmount: string;
  balanceAmount: string;
  lines: CounterPaymentLine[];
  payments: RecordedPayment[];
}

export interface SubmittedKitchenRound {
  kitchenRoundId: string;
  orderId: string;
  roundNumber: number;
  sentAtUtc: string;
  tickets: SubmittedKitchenTicket[];
}

export interface SubmittedKitchenTicket {
  kitchenTicketId: string;
  kitchenStationId: string;
  stationCode: string;
  stationName: string;
  lines: SubmittedKitchenTicketLine[];
}

export interface SubmittedKitchenTicketLine {
  orderLineId: string;
  productName: string;
  variantName: string | null;
  quantity: number;
}

export interface CancelOrderLineResponse {
  orderId: string;
  orderStatus: string;
  orderLineId: string;
  lineStatus: string;
  movementIds: string[];
}

export interface DeliveryCorrectionPayload {
  actualDeliveredProductId: string;
  actualDeliveredProductVariantId: string | null;
  replacementProductId: string;
  replacementProductVariantId: string | null;
  replacementModifierOptionIds: string[];
  replacementNote: string | null;
  reasonText: string | null;
  idempotencyKey: string;
}

export interface DeliveryCorrectionResponse {
  correctionId: string;
  orderId: string;
  originalOrderLineId: string;
  replacementOrderLineId: string;
  actualDeliveredProductId: string;
  actualDeliveredProductVariantId: string | null;
  quantity: number;
  reasonCode: string;
  reasonText: string | null;
  orderStatus: string;
  replacementLineStatus: string;
  paymentStatus: string;
  subtotalAmount: string;
  totalAmount: string;
  inventoryMovementIds: string[];
}

@Injectable({ providedIn: 'root' })
export class OrdersApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly base = `${environment.apiBaseUrl}/api/organizations`;

  context(organizationId: string) {
    return this.http.get<OrdersRestaurant[]>(
      `${this.base}/${organizationId}/orders/context`,
    );
  }

  branchRoot(organizationId: string, restaurantId: string, branchId: string) {
    return `${this.base}/${organizationId}/restaurants/${restaurantId}/branches/${branchId}`;
  }

  sale(organizationId: string, restaurantId: string, branchId: string) {
    return this.moneyResponse<Sale>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/sale-catalog`,
    );
  }

  deliveryCorrectionCatalog(organizationId: string, restaurantId: string, branchId: string) {
    return this.moneyResponse<Sale>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + '/orders/delivery-correction-catalog',
    );
  }

  customers(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    query: string,
  ) {
    const params = new HttpParams().set('q', query);
    return this.http.get<OrderCustomer[]>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/customers`,
      { params },
    );
  }

  list(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    cursor?: string | null,
  ) {
    let params = new HttpParams().set('limit', '50');
    if (cursor) params = params.set('cursor', cursor);
    return this.moneyResponse<OrderPage>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders`,
      params,
    );
  }

  detail(organizationId: string, restaurantId: string, branchId: string, orderId: string) {
    return this.moneyResponse<Order>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/${orderId}`,
    );
  }

  paymentSummary(organizationId: string, restaurantId: string, branchId: string, orderId: string) {
    return this.moneyResponse<CounterPaymentSummary>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/orders/${orderId}/payment-summary`,
    );
  }

  paymentRefundContext(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    paymentId: string,
  ) {
    return this.moneyResponse<PaymentRefundContext>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/payments/${paymentId}/refund-context`,
    );
  }

  recordPaymentRefund(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    paymentId: string,
    serializedPayload: string,
  ) {
    return this.writeJson<PaymentRefundResponse>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/payments/${paymentId}/refunds`,
      'POST',
      serializedPayload,
    );
  }

  applyOrderDiscount(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    percentage: string,
    expectedVersion: string,
  ) {
    const body = `{"percentage":${percentage},"expectedVersion":${JSON.stringify(expectedVersion)}}`;
    return this.writeJson<Order>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/${orderId}/discount`,
      'PUT',
      body,
    );
  }

  removeOrderDiscount(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    expectedVersion: string,
  ) {
    const body = `{"expectedVersion":${JSON.stringify(expectedVersion)}}`;
    return this.writeJson<Order>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/${orderId}/discount`,
      'DELETE',
      body,
    );
  }

  applyLineDiscount(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    orderLineId: string,
    percentage: string,
    expectedOrderVersion: string,
  ) {
    const body = `{"percentage":${percentage},`
      + `"expectedOrderVersion":${JSON.stringify(expectedOrderVersion)}}`;
    return this.writeJson<Order>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/orders/${orderId}/lines/${orderLineId}/discount`,
      'PUT',
      body,
    );
  }

  removeLineDiscount(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    orderLineId: string,
    expectedOrderVersion: string,
  ) {
    const body = `{"expectedOrderVersion":${JSON.stringify(expectedOrderVersion)}}`;
    return this.writeJson<Order>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/orders/${orderId}/lines/${orderLineId}/discount`,
      'DELETE',
      body,
    );
  }

  recordCounterPayment(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    serializedPayload: string,
  ) {
    return this.writeJson<RecordedPayment>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}`
        + `/orders/${orderId}/payments`,
      'POST',
      serializedPayload,
    );
  }

  create(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    payload: CreateOrderPayload,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}/orders`;
    return this.auth
      .refreshAntiforgeryToken()
      .pipe(switchMap(() => this.moneyResponse<Order>(url, undefined, payload)));
  }

  submitToKitchen(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    idempotencyKey: string,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/${orderId}/submit`;
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post<SubmittedKitchenRound>(url, { idempotencyKey })),
    );
  }

  deliverLine(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    ticketId: string,
    orderLineId: string,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}/kitchen`
      + `/orders/${orderId}/tickets/${ticketId}/lines/${orderLineId}/deliver`;
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post<void>(url, null)),
    );
  }

  cancelUnservedLine(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    orderLineId: string,
    reasonCode: string,
    reasonText: string | null,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}`
      + `/orders/${orderId}/lines/${orderLineId}/cancel`;
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post<CancelOrderLineResponse>(
        url, { reasonCode, reasonText },
      )),
    );
  }

  correctDelivery(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    orderLineId: string,
    payload: DeliveryCorrectionPayload,
  ) {
    const url = `${this.branchRoot(organizationId, restaurantId, branchId)}`
      + `/orders/${orderId}/lines/${orderLineId}/delivery-corrections`;
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => this.moneyResponse<DeliveryCorrectionResponse>(url, undefined, payload)),
    );
  }

  private moneyResponse<T>(
    url: string,
    params?: HttpParams,
    body?: unknown,
  ) {
    const request = body === undefined
      ? this.http.get(url, { params, responseType: 'text' })
      : this.http.post(url, body, { responseType: 'text' });
    return request.pipe(
      map((text) =>
        JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
          if (
            [
              'amount',
              'baseAmount',
              'unitAmount',
              'grossUnitAmount',
              'grossAmount',
              'discountAmount',
              'discountPercentage',
              'orderDiscountPercentage',
              'netUnitAmount',
              'netTotalAmount',
              'paidAmount',
              'refundedAmount',
              'eligibleAmount',
              'balanceAmount',
              'lineTotalAmount',
              'subtotalAmount',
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
        }) as T,
      ),
    );
  }

  private writeJson<T>(
    url: string,
    method: 'PUT' | 'DELETE' | 'POST',
    body: string,
  ) {
    const options = {
      headers: { 'Content-Type': 'application/json' },
      responseType: 'text' as const,
    };
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => {
        if (method === 'PUT') return this.http.put(url, body, options);
        if (method === 'DELETE') return this.http.delete(url, { ...options, body });
        return this.http.post(url, body, options);
      }),
      map((text) =>
        JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
          if (
            [
              'amount',
              'grossUnitAmount',
              'grossAmount',
              'discountAmount',
              'discountPercentage',
              'orderDiscountPercentage',
              'netUnitAmount',
              'netTotalAmount',
              'paidAmount',
              'refundedAmount',
              'eligibleAmount',
              'balanceAmount',
              'lineTotalAmount',
              'subtotalAmount',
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
        }) as T,
      ),
    );
  }
}
