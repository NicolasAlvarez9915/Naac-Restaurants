import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  EventEmitter,
  Input,
  OnChanges,
  Output,
  SimpleChanges,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { cop } from '../catalog/catalog-api.service';
import {
  OrdersApiService,
  PaymentRefundContext,
  PaymentRefundResponse,
} from './orders-api.service';

const AMOUNT_PATTERN = /^(?:0|[1-9]\d{0,16})(?:[.,]\d{1,2})?$/;
const REFUND_REASONS = [
  { code: 'CUSTOMER_REQUEST', label: 'Solicitud del cliente' },
  { code: 'DUPLICATE_ORDER', label: 'Pedido duplicado' },
  { code: 'ITEM_UNAVAILABLE', label: 'Producto no disponible' },
  { code: 'ORDER_ENTRY_ERROR', label: 'Error al ingresar el pedido' },
  { code: 'PAYMENT_ISSUE', label: 'Problema de pago' },
  { code: 'OPERATIONAL_ISSUE', label: 'Problema operativo' },
  { code: 'RESTAURANT_DELIVERY_ERROR', label: 'Error de entrega del restaurante' },
  { code: 'SAFETY_OR_FRAUD', label: 'Seguridad o posible fraude' },
  { code: 'OTHER', label: 'Otro motivo' },
] as const;

type RefundReasonCode = (typeof REFUND_REASONS)[number]['code'];

interface PendingRefundAttempt {
  organizationId: string;
  restaurantId: string;
  branchId: string;
  paymentId: string;
  serializedPayload: string;
}

interface RefundPayloadAllocation {
  orderId: string;
  orderLineId: string;
  amount: string;
}

function normalized(value: string): string {
  return value.trim().replace(',', '.');
}

function amountCents(value: string): bigint {
  const [whole, fraction = ''] = normalized(value).split('.');
  return BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'));
}

function amountText(value: bigint): string {
  return `${value / 100n}.${(value % 100n).toString().padStart(2, '0')}`;
}

function validAmount(value: string): boolean {
  return AMOUNT_PATTERN.test(normalized(value));
}

function allocationKey(orderId: string, orderLineId: string): string {
  return `${orderId}|${orderLineId}`;
}

@Component({
  imports: [MatButtonModule],
  selector: 'app-payment-refund-panel',
  templateUrl: './payment-refund-panel.component.html',
  styleUrl: './payment-refund-panel.component.scss',
})
export class PaymentRefundPanelComponent implements OnChanges {
  @Input({ required: true }) organizationId = '';
  @Input({ required: true }) restaurantId = '';
  @Input({ required: true }) branchId = '';
  @Input({ required: true }) paymentId = '';
  @Input() canRefund = false;
  @Input() set operationsLocked(value: boolean) {
    this.operationLock.set(value);
  }
  @Output() readonly refundCompleted = new EventEmitter<PaymentRefundResponse>();
  @Output() readonly attemptPendingChange = new EventEmitter<boolean>();

  private readonly api = inject(OrdersApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly operationLock = signal(false);
  private loadedScopeKey = '';
  private pendingAttempt: PendingRefundAttempt | null = null;
  readonly refundReasons = REFUND_REASONS;

  readonly open = signal(false);
  readonly loadingContext = signal(false);
  readonly savingRefund = signal(false);
  readonly refundOutcomeUnknown = signal(false);
  readonly refundContext = signal<PaymentRefundContext | null>(null);
  readonly refundError = signal('');
  readonly refundNotice = signal('');
  readonly reasonCode = signal<RefundReasonCode | ''>('');
  readonly reasonText = signal('');
  readonly allocations = signal<Record<string, string>>({});
  readonly operationLocked = this.operationLock.asReadonly();

  readonly eligibleAllocations = computed(() =>
    (this.refundContext()?.allocations ?? [])
      .filter((allocation) => amountCents(allocation.eligibleAmount) > 0n),
  );
  readonly allocationTotalCents = computed(() => {
    let total = 0n;
    for (const allocation of this.eligibleAllocations()) {
      const value = this.allocations()[allocationKey(allocation.orderId, allocation.orderLineId)] ?? '';
      if (value && validAmount(value)) total += amountCents(value);
    }
    return total;
  });
  readonly allocationTotal = computed(() => amountText(this.allocationTotalCents()));
  readonly allocationIssue = computed(() => {
    const context = this.refundContext();
    if (!context) return 'El contexto de reembolso aún no está disponible.';
    let total = 0n;
    for (const [key, value] of Object.entries(this.allocations())) {
      if (!value.trim()) continue;
      if (!validAmount(value))
        return 'Cada asignación debe ser positiva y tener máximo dos decimales.';
      const [orderId, orderLineId] = key.split('|');
      const allocation = context.allocations.find((item) =>
        item.orderId === orderId && item.orderLineId === orderLineId,
      );
      if (!allocation || amountCents(allocation.eligibleAmount) <= 0n)
        return 'La asignación no pertenece al contexto elegible de este pago.';
      const amount = amountCents(value);
      if (amount <= 0n) return 'Cada asignación debe ser mayor que cero.';
      if (amount > amountCents(allocation.eligibleAmount))
        return 'Una asignación supera el saldo reembolsable de su línea.';
      total += amount;
    }
    return total > 0n ? null : 'Asigna un importe positivo a una o más líneas elegibles.';
  });
  readonly reasonIssue = computed(() => {
    if (!this.reasonCode()) return 'Selecciona una categoría de reembolso.';
    if (this.reasonText().trim().length > 500)
      return 'El motivo no puede superar 500 caracteres.';
    if (this.reasonCode() === 'OTHER' && !this.reasonText().trim())
      return 'Describe el motivo cuando seleccionas «Otro motivo».';
    return null;
  });
  readonly canSubmitRefund = computed(() =>
    this.canRefund
    && !this.operationLock()
    && this.refundContext()?.method === 'Cash'
    && this.eligibleAllocations().length > 0
    && this.allocationIssue() === null
    && this.reasonIssue() === null
    && !this.savingRefund()
    && !this.refundOutcomeUnknown(),
  );

  ngOnChanges(changes: SimpleChanges): void {
    if (!this.organizationId || !this.restaurantId || !this.branchId || !this.paymentId) return;
    const scopeKey = `${this.organizationId}|${this.restaurantId}|${this.branchId}|${this.paymentId}`;
    if (scopeKey === this.loadedScopeKey && !changes['paymentId']) return;
    if (this.refundOutcomeUnknown()) return;
    this.loadedScopeKey = scopeKey;
    this.open.set(false);
    this.refundContext.set(null);
    this.refundError.set('');
    this.refundNotice.set('');
    this.reasonCode.set('');
    this.reasonText.set('');
    this.allocations.set({});
    this.pendingAttempt = null;
  }

  toggle(): void {
    if (!this.canRefund || this.operationLock() || this.savingRefund()) return;
    if (this.refundOutcomeUnknown()) {
      this.open.set(true);
      return;
    }
    this.open.update((value) => !value);
    if (this.open()) this.loadContext();
  }

  retryContext(): void {
    this.loadContext();
  }

  setReasonCode(value: string): void {
    this.reasonCode.set(
      REFUND_REASONS.find((reason) => reason.code === value)?.code ?? '',
    );
  }

  setAllocation(orderId: string, orderLineId: string, value: string): void {
    if (this.refundOutcomeUnknown() || this.savingRefund()) return;
    const allocation = this.refundContext()?.allocations.find((item) =>
      item.orderId === orderId && item.orderLineId === orderLineId,
    );
    if (!allocation || amountCents(allocation.eligibleAmount) <= 0n) return;
    const key = allocationKey(orderId, orderLineId);
    this.allocations.update((current) => ({ ...current, [key]: value }));
    this.refundError.set('');
  }

  allocationValue(orderId: string, orderLineId: string): string {
    return this.allocations()[allocationKey(orderId, orderLineId)] ?? '';
  }

  exactCop(value: string): string {
    return cop(value);
  }

  submitRefund(): void {
    if (this.refundOutcomeUnknown()) {
      this.retrySameRefund();
      return;
    }
    if (!this.canSubmitRefund()) return;
    const reasonCode = this.reasonCode();
    if (!reasonCode) return;
    const reasonText = this.reasonText().trim();
    if (reasonText.length > 500) {
      this.refundError.set('El motivo no puede superar 500 caracteres.');
      return;
    }
    if (reasonCode === 'OTHER' && !reasonText) {
      this.refundError.set('Describe el motivo cuando seleccionas «Otro motivo».');
      return;
    }

    const allocations: RefundPayloadAllocation[] = [];
    for (const allocation of this.eligibleAllocations()) {
      const value = this.allocationValue(allocation.orderId, allocation.orderLineId);
      if (!value.trim()) continue;
      allocations.push({
        orderId: allocation.orderId,
        orderLineId: allocation.orderLineId,
        amount: amountText(amountCents(value)),
      });
    }
    if (!allocations.length) return;

    const serializedPayload = `{"reasonCode":${JSON.stringify(reasonCode)},`
      + `"reasonText":${JSON.stringify(reasonText || null)},`
      + `"idempotencyKey":${JSON.stringify(crypto.randomUUID())},`
      + `"allocations":[${allocations.map((allocation) =>
        `{"orderId":${JSON.stringify(allocation.orderId)},`
          + `"orderLineId":${JSON.stringify(allocation.orderLineId)},`
          + `"amount":${allocation.amount}}`,
      ).join(',')}]}`;
    this.pendingAttempt = {
      organizationId: this.organizationId,
      restaurantId: this.restaurantId,
      branchId: this.branchId,
      paymentId: this.paymentId,
      serializedPayload,
    };
    this.refundNotice.set('');
    this.refundError.set('');
    this.sendRefund(this.pendingAttempt);
  }

  private loadContext(preserveError = false): void {
    if (!this.canRefund || this.loadingContext()) return;
    const scopeKey = this.loadedScopeKey;
    this.loadingContext.set(true);
    if (!preserveError) this.refundError.set('');
    this.api.paymentRefundContext(
      this.organizationId,
      this.restaurantId,
      this.branchId,
      this.paymentId,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (context) => {
        if (scopeKey !== this.loadedScopeKey) return;
        if (context.paymentId !== this.paymentId) {
          this.refundContext.set(null);
          this.refundError.set('La API devolvió un contexto para otro pago.');
        } else {
          this.refundContext.set(context);
          this.allocations.set({});
          this.reasonCode.set('');
          this.reasonText.set('');
        }
        this.loadingContext.set(false);
      },
      error: (error: unknown) => {
        if (scopeKey !== this.loadedScopeKey) return;
        this.loadingContext.set(false);
        this.refundError.set(this.describeError(error));
      },
    });
  }

  private retrySameRefund(): void {
    if (!this.refundOutcomeUnknown() || this.savingRefund() || !this.pendingAttempt) return;
    this.refundError.set('');
    this.sendRefund(this.pendingAttempt);
  }

  private sendRefund(attempt: PendingRefundAttempt): void {
    this.savingRefund.set(true);
    this.api.recordPaymentRefund(
      attempt.organizationId,
      attempt.restaurantId,
      attempt.branchId,
      attempt.paymentId,
      attempt.serializedPayload,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (response) => {
        this.savingRefund.set(false);
        this.refundOutcomeUnknown.set(false);
        this.attemptPendingChange.emit(false);
        this.pendingAttempt = null;
        this.refundNotice.set(
          `Reembolso confirmado. Salida de caja ${this.exactCop(response.amount)}; `
          + `movimiento ${response.cashMovementId}.`,
        );
        this.refundContext.set(null);
        this.loadContext();
        this.refundCompleted.emit(response);
      },
      error: (error: unknown) => {
        this.savingRefund.set(false);
        const status = error instanceof HttpErrorResponse ? error.status : -1;
        if (status === 0 || status >= 500) {
          this.refundOutcomeUnknown.set(true);
          this.attemptPendingChange.emit(true);
          this.refundError.set(
            'No se pudo confirmar la respuesta. Reintenta exactamente el mismo reembolso; '
            + 'se conservaron las asignaciones y la clave de idempotencia.',
          );
          this.open.set(true);
          return;
        }

        this.refundOutcomeUnknown.set(false);
        this.attemptPendingChange.emit(false);
        this.pendingAttempt = null;
        if (status === 409) {
          this.refundError.set(
            `${this.apiError(error) || 'La operación entró en conflicto.'} `
            + 'Se actualizó el contexto; revisa los saldos antes de confirmar de nuevo. '
            + 'Si falta una sesión MAIN abierta, abre Caja y vuelve a revisar.',
          );
          this.refundContext.set(null);
          this.loadContext(true);
        } else {
          this.refundError.set(this.describeError(error));
        }
      },
    });
  }

  private describeError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 401) return 'Tu sesión terminó. Inicia sesión nuevamente.';
      if (error.status === 403)
        return 'No tienes el permiso efectivo payments.refund_cash para este pago.';
      if (error.status === 404) return 'El pago ya no está disponible en esta sucursal.';
      if (error.status === 400)
        return this.apiError(error) || 'Revisa la categoría y las asignaciones del reembolso.';
      if (error.status === 409)
        return this.apiError(error) || 'El saldo cambió o no hay una sesión MAIN abierta.';
      if (error.status === 0)
        return 'No se pudo consultar el contexto del reembolso por un problema de conexión.';
    }
    return this.apiError(error) || 'No se pudo completar la operación de reembolso.';
  }

  private apiError(error: unknown): string {
    if (!(error instanceof HttpErrorResponse)) return '';
    const body = error.error;
    if (typeof body === 'string') {
      try {
        const parsed: unknown = JSON.parse(body);
        if (typeof parsed === 'object' && parsed !== null && 'error' in parsed
          && typeof parsed.error === 'string') return parsed.error;
      } catch {
        return body;
      }
    }
    if (typeof body === 'object' && body !== null && 'error' in body
      && typeof body.error === 'string') return body.error;
    return '';
  }
}
