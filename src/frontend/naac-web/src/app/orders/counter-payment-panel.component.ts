import { DatePipe } from '@angular/common';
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
import { RouterLink } from '@angular/router';
import { forkJoin, of } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { CashApiService, CashSession } from '../cash/cash-api.service';
import { cop } from '../catalog/catalog-api.service';
import {
  CounterPaymentLine,
  CounterPaymentSummary,
  Order,
  OrderLine,
  OrdersApiService,
  PaymentAllocation,
  PaymentRefundResponse,
} from './orders-api.service';
import { PaymentRefundPanelComponent } from './payment-refund-panel.component';

const AMOUNT_PATTERN = /^(?:0|[1-9]\d{0,16})(?:[.,]\d{1,2})?$/;
const PERCENTAGE_PATTERN = /^(?:0|[1-9]\d{0,2})(?:[.,]\d{1,4})?$/;
const CASH_PERMISSIONS = [
  'cash.open',
  'cash.record_movement',
  'cash.close',
  'cash.close_with_difference',
] as const;

type PaymentMethod = 'Cash' | 'Card' | 'BankTransfer';
type CashCheckState = 'unchecked' | 'loading' | 'open' | 'closed' | 'error';

interface PendingPaymentAttempt {
  organizationId: string;
  restaurantId: string;
  branchId: string;
  orderId: string;
  serializedPayload: string;
  idempotencyKey: string;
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

function validPercentage(value: string): boolean {
  const decimal = normalized(value);
  if (!PERCENTAGE_PATTERN.test(decimal)) return false;
  const [whole, fraction = ''] = decimal.split('.');
  const scaled = BigInt(whole) * 10_000n + BigInt(fraction.padEnd(4, '0'));
  return scaled > 0n && scaled <= 1_000_000n;
}

@Component({
  imports: [DatePipe, MatButtonModule, PaymentRefundPanelComponent, RouterLink],
  selector: 'app-counter-payment-panel',
  styleUrl: './counter-payment-panel.component.scss',
  templateUrl: './counter-payment-panel.component.html',
})
export class CounterPaymentPanelComponent implements OnChanges {
  @Input({ required: true }) organizationId = '';
  @Input({ required: true }) restaurantId = '';
  @Input({ required: true }) branchId = '';
  @Input({ required: true }) order!: Order;
  @Input() open = false;
  @Input() refreshVersion = 0;
  @Output() readonly orderUpdated = new EventEmitter<Order>();
  @Output() readonly paymentAttemptPendingChange = new EventEmitter<boolean>();

  private readonly api = inject(OrdersApiService);
  private readonly auth = inject(AuthApiService);
  private readonly cashApi = inject(CashApiService);
  private readonly destroyRef = inject(DestroyRef);
  private loadedScopeKey = '';
  private permissionOrganizationId = '';
  private pendingPaymentAttempt: PendingPaymentAttempt | null = null;
  private cashCheckedBranchKey = '';

  readonly currentOrder = signal<Order | null>(null);
  readonly paymentSummary = signal<CounterPaymentSummary | null>(null);
  readonly permissionGrants = signal<EffectivePermissionGrant[]>([]);
  readonly loading = signal(false);
  readonly refreshing = signal(false);
  readonly permissionsLoading = signal(false);
  readonly savingDiscount = signal('');
  readonly savingPayment = signal(false);
  readonly paymentOutcomeUnknown = signal(false);
  readonly pendingRefundPaymentId = signal<string | null>(null);
  readonly paymentError = signal('');
  readonly paymentNotice = signal('');
  readonly cashCheckState = signal<CashCheckState>('unchecked');
  readonly cashSession = signal<CashSession | null>(null);
  readonly cashCheckError = signal('');
  readonly orderDiscountInput = signal('');
  readonly lineDiscountInputs = signal<Record<string, string>>({});
  readonly allocations = signal<Record<string, string>>({});
  readonly allocationsTouched = signal(false);
  readonly paymentMethod = signal<PaymentMethod>('Cash');
  readonly externalReference = signal('');
  readonly externalPaymentConfirmed = signal(false);

  readonly canApplyDiscount = computed(() =>
    this.hasEffectivePermission('discounts.apply'),
  );
  readonly canRecordPayment = computed(() =>
    this.hasEffectivePermission('payments.record'),
  );
  readonly canRefundCash = computed(() =>
    this.hasEffectivePermission('payments.refund_cash'),
  );
  readonly canCheckCashSession = computed(() =>
    CASH_PERMISSIONS.some((permission) => this.hasEffectivePermission(permission)),
  );
  readonly discountsLocked = computed(() =>
    (this.paymentSummary()?.payments.length ?? 0) > 0,
  );
  readonly paymentLines = computed(() => this.paymentSummary()?.lines ?? []);
  readonly allocationTotalCents = computed(() => {
    let total = 0n;
    for (const line of this.paymentLines()) {
      const value = this.allocations()[line.orderLineId]?.trim();
      if (value && validAmount(value)) total += amountCents(value);
    }
    return total;
  });
  readonly allocationTotal = computed(() => amountText(this.allocationTotalCents()));
  readonly allocationIssue = computed(() => {
    const summary = this.paymentSummary();
    if (!summary) return 'El resumen de pago aún no está disponible.';
    let total = 0n;
    for (const line of summary.lines) {
      const value = this.allocations()[line.orderLineId]?.trim();
      if (!value) continue;
      if (!validAmount(value)) return 'Cada asignación debe ser positiva y tener máximo dos decimales.';
      const assigned = amountCents(value);
      if (assigned <= 0n) return 'Cada asignación debe ser mayor que cero.';
      if (assigned > amountCents(line.balanceAmount))
        return 'Una asignación supera el saldo disponible de su línea.';
      total += assigned;
    }
    return total > 0n ? null : 'Asigna un importe positivo a una o más líneas con saldo.';
  });
  readonly canSubmitPayment = computed(() => {
    if (!this.canRecordPayment() || !this.paymentSummary()
      || amountCents(this.paymentSummary()!.balanceAmount) === 0n
      || this.allocationIssue() !== null
      || this.savingPayment() || this.savingDiscount() !== ''
      || this.pendingRefundPaymentId() !== null) return false;
    if (this.paymentMethod() === 'Cash')
      return this.cashCheckState() === 'open' && this.cashSession()?.registerCode === 'MAIN';
    return this.externalPaymentConfirmed() && this.externalReference().trim().length <= 100;
  });

  ngOnChanges(changes: SimpleChanges): void {
    if (!this.order) return;
    const scopeKey = `${this.organizationId}|${this.restaurantId}|${this.branchId}|${this.order.orderId}`;
    const scopeChanged = scopeKey !== this.loadedScopeKey;
    if (scopeChanged) {
      const organizationChanged = this.permissionOrganizationId !== this.organizationId;
      this.loadedScopeKey = scopeKey;
      this.currentOrder.set(this.order);
      this.paymentSummary.set(null);
      this.orderDiscountInput.set(this.order.discountPercentage ?? '');
      this.lineDiscountInputs.set(Object.fromEntries(
        (this.order.lines ?? []).map((line) => [line.orderLineId, line.discountPercentage ?? '']),
      ));
      this.allocations.set({});
      this.allocationsTouched.set(false);
      this.paymentError.set('');
      this.paymentNotice.set('');
      this.cashCheckState.set('unchecked');
      this.cashSession.set(null);
      this.cashCheckError.set('');
      this.cashCheckedBranchKey = '';
      this.pendingPaymentAttempt = null;
      this.paymentOutcomeUnknown.set(false);
      this.pendingRefundPaymentId.set(null);
      this.paymentAttemptPendingChange.emit(false);
      if (organizationChanged) {
        this.permissionOrganizationId = '';
        this.permissionGrants.set([]);
      }
    } else if (changes['order']) {
      this.currentOrder.set(this.order);
    }

    const opened = changes['open']?.currentValue === true;
    const refreshRequested = !!changes['refreshVersion'];
    if (this.open && (scopeChanged || !this.paymentSummary() || opened || refreshRequested))
      this.loadPanel(opened || refreshRequested);
  }

  retryPanelLoad(): void {
    this.loadPanel(true);
  }

  onRefundCompleted(response: PaymentRefundResponse): void {
    this.refreshAfterChange(
      `Reembolso confirmado: ${this.exactCop(response.amount)}; movimiento de caja ${response.cashMovementId}.`,
      null,
      true,
    );
  }

  onRefundAttemptPendingChange(paymentId: string, pending: boolean): void {
    if (pending) {
      this.pendingRefundPaymentId.set(paymentId);
      this.paymentAttemptPendingChange.emit(true);
      return;
    }
    if (this.pendingRefundPaymentId() === paymentId)
      this.pendingRefundPaymentId.set(null);
    this.paymentAttemptPendingChange.emit(
      this.paymentOutcomeUnknown() || this.pendingRefundPaymentId() !== null,
    );
  }

  refundOperationsLocked(paymentId: string): boolean {
    return this.pendingRefundPaymentId() !== null
      && this.pendingRefundPaymentId() !== paymentId
      || this.paymentOutcomeUnknown()
      || this.savingPayment()
      || this.savingDiscount() !== '';
  }

  setOrderDiscount(value: string): void {
    this.orderDiscountInput.set(value);
  }

  setLineDiscount(orderLineId: string, value: string): void {
    this.lineDiscountInputs.update((current) => ({ ...current, [orderLineId]: value }));
  }

  setAllocation(orderLineId: string, value: string): void {
    if (this.paymentOutcomeUnknown()) return;
    this.allocationsTouched.set(true);
    this.allocations.update((current) => ({ ...current, [orderLineId]: value }));
    this.paymentError.set('');
  }

  allocationValue(line: CounterPaymentLine): string {
    return this.allocations()[line.orderLineId] ?? '';
  }

  lineFor(line: CounterPaymentLine): OrderLine | undefined {
    return this.currentOrder()?.lines?.find((item) => item.orderLineId === line.orderLineId);
  }

  allocationLineFor(allocation: PaymentAllocation): OrderLine | undefined {
    return this.currentOrder()?.lines?.find((line) => line.orderLineId === allocation.orderLineId);
  }

  hasBalance(value: string): boolean {
    return amountCents(value) > 0n;
  }

  changePaymentMethod(method: PaymentMethod): void {
    if (this.paymentOutcomeUnknown()) return;
    this.paymentMethod.set(method);
    this.externalPaymentConfirmed.set(false);
    this.paymentError.set('');
    this.paymentNotice.set('');
    if (method === 'Cash') this.checkCashSession();
  }

  checkCashSession(force = false): void {
    if (!this.canRecordPayment() || !this.canCheckCashSession()) {
      this.cashCheckState.set('error');
      this.cashCheckError.set('No tienes permiso para consultar una sesión de caja.');
      return;
    }
    const branchKey = `${this.organizationId}|${this.restaurantId}|${this.branchId}`;
    if (!force && (this.cashCheckedBranchKey === branchKey || this.cashCheckState() === 'loading'))
      return;
    this.cashCheckedBranchKey = branchKey;
    this.cashCheckState.set('loading');
    this.cashCheckError.set('');
    this.cashApi.session(this.organizationId, this.restaurantId, this.branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (session) => {
          if (branchKey !== this.currentBranchKey()) return;
          if (session?.registerCode === 'MAIN' && session.status === 'Open') {
            this.cashSession.set(session);
            this.cashCheckState.set('open');
          } else {
            this.cashSession.set(null);
            this.cashCheckState.set('closed');
          }
        },
        error: (error: unknown) => {
          if (branchKey !== this.currentBranchKey()) return;
          this.cashSession.set(null);
          this.cashCheckState.set('error');
          this.cashCheckError.set(this.describeError(error));
        },
      });
  }

  applyOrderDiscount(): void {
    const order = this.currentOrder();
    const summary = this.paymentSummary();
    const percentage = normalized(this.orderDiscountInput());
    if (!order || !summary || !this.canApplyDiscount() || this.discountsLocked()
      || this.savingDiscount() || this.savingPayment() || !validPercentage(percentage)) {
      this.paymentError.set('Ingresa un porcentaje mayor que 0 y hasta 100, con máximo cuatro decimales.');
      return;
    }
    this.runDiscount(
      'order',
      this.api.applyOrderDiscount(
        this.organizationId, this.restaurantId, this.branchId, order.orderId,
        percentage, order.version,
      ),
    );
  }

  removeOrderDiscount(): void {
    const order = this.currentOrder();
    if (!order || !this.paymentSummary() || !this.canApplyDiscount()
      || this.discountsLocked() || !order.discountPercentage || this.savingDiscount()
      || this.savingPayment()) return;
    this.runDiscount(
      'order',
      this.api.removeOrderDiscount(
        this.organizationId, this.restaurantId, this.branchId, order.orderId, order.version,
      ),
    );
  }

  applyLineDiscount(line: OrderLine): void {
    const order = this.currentOrder();
    const summary = this.paymentSummary();
    const percentage = normalized(this.lineDiscountInputs()[line.orderLineId] ?? '');
    if (!order || !summary || !this.canApplyDiscount() || this.discountsLocked()
      || this.savingDiscount() || this.savingPayment() || line.status === 'Cancelled'
      || !validPercentage(percentage)) {
      this.paymentError.set('Ingresa un porcentaje mayor que 0 y hasta 100, con máximo cuatro decimales.');
      return;
    }
    this.runDiscount(
      line.orderLineId,
      this.api.applyLineDiscount(
        this.organizationId, this.restaurantId, this.branchId, order.orderId,
        line.orderLineId, percentage, order.version,
      ),
    );
  }

  removeLineDiscount(line: OrderLine): void {
    const order = this.currentOrder();
    if (!order || !this.paymentSummary() || !this.canApplyDiscount()
      || this.discountsLocked() || !line.discountPercentage || this.savingDiscount()
      || this.savingPayment() || line.status === 'Cancelled') return;
    this.runDiscount(
      line.orderLineId,
      this.api.removeLineDiscount(
        this.organizationId, this.restaurantId, this.branchId,
        order.orderId, line.orderLineId, order.version,
      ),
    );
  }

  submitPayment(): void {
    if (this.pendingPaymentAttempt) {
      this.sendPayment(this.pendingPaymentAttempt);
      return;
    }
    const order = this.currentOrder();
    const summary = this.paymentSummary();
    const issue = this.allocationIssue();
    if (!order || !summary) {
      this.paymentError.set('El pedido o el resumen de pago aún no están disponibles.');
      return;
    }
    if (!this.canRecordPayment()) {
      this.paymentError.set('No tienes permiso para registrar pagos.');
      return;
    }
    if (this.savingDiscount()) {
      this.paymentError.set('Espera a que termine el cambio de descuento antes de cobrar.');
      return;
    }
    if (amountCents(summary.balanceAmount) === 0n) {
      this.paymentError.set('El pedido no tiene saldo pendiente; no se puede registrar un pago de cero.');
      return;
    }
    if (issue) {
      this.paymentError.set(issue);
      return;
    }
    if (this.paymentMethod() === 'Cash'
      && (this.cashCheckState() !== 'open' || this.cashSession()?.registerCode !== 'MAIN')) {
      this.paymentError.set('Cash solo está disponible cuando la API confirma una sesión MAIN abierta.');
      return;
    }
    if (this.paymentMethod() !== 'Cash' && !this.externalPaymentConfirmed()) {
      this.paymentError.set('Confirma que el proveedor o medio externo ya aceptó el pago.');
      return;
    }
    const reference = this.paymentMethod() === 'Cash' ? '' : this.externalReference().trim();
    if (reference.length > 100) {
      this.paymentError.set('La referencia externa admite hasta 100 caracteres.');
      return;
    }

    const idempotencyKey = crypto.randomUUID();
    const allocations = summary.lines
      .map((line) => ({
        orderId: line.orderId,
        orderLineId: line.orderLineId,
        amount: normalized(this.allocationValue(line)),
      }))
      .filter((allocation) => allocation.amount !== '');
    const serializedPayload = `{"method":${JSON.stringify(this.paymentMethod())},`
      + `"amount":${this.allocationTotal()},`
      + `"externalReference":${JSON.stringify(reference || null)},`
      + `"idempotencyKey":${JSON.stringify(idempotencyKey)},`
      + `"allocations":[${allocations.map((allocation) =>
        `{"orderId":${JSON.stringify(allocation.orderId)},`
        + `"orderLineId":${JSON.stringify(allocation.orderLineId)},`
        + `"amount":${allocation.amount}}`,
      ).join(',')}]}`;
    this.pendingPaymentAttempt = {
      organizationId: this.organizationId,
      restaurantId: this.restaurantId,
      branchId: this.branchId,
      orderId: order.orderId,
      serializedPayload,
      idempotencyKey,
    };
    this.sendPayment(this.pendingPaymentAttempt);
  }

  exactCop(value: string): string {
    return cop(value);
  }

  private loadPanel(force = false): void {
    if (this.loading() || (!force && this.paymentSummary()?.orderId === this.order.orderId))
      return;
    this.loading.set(true);
    this.paymentError.set('');
    const permissions$ = this.permissionOrganizationId === this.organizationId
      ? of(this.permissionGrants())
      : this.auth.getEffectivePermissions(this.organizationId);
    forkJoin({
      summary: this.api.paymentSummary(
        this.organizationId, this.restaurantId, this.branchId, this.order.orderId,
      ),
      permissions: permissions$,
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: ({ summary, permissions }) => {
        if (this.loadedScopeKey !== this.currentScopeKey()) return;
        this.loading.set(false);
        if (summary.orderId !== this.order.orderId || summary.channel !== 'Counter') {
          this.paymentError.set('El resumen recibido no corresponde a este pedido Counter.');
          return;
        }
        this.permissionOrganizationId = this.organizationId;
        this.permissionGrants.set(permissions);
        this.paymentSummary.set(summary);
        if (this.paymentMethod() === 'Cash' && this.canRecordPayment())
          this.checkCashSession();
      },
      error: (error: unknown) => {
        if (this.loadedScopeKey !== this.currentScopeKey()) return;
        this.loading.set(false);
        this.paymentError.set(this.describeError(error));
      },
    });
  }

  private runDiscount(actionKey: string, request: ReturnType<OrdersApiService['applyOrderDiscount']>): void {
    this.savingDiscount.set(actionKey);
    this.paymentError.set('');
    this.paymentNotice.set('');
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.refreshAfterChange('Descuento actualizado.', null),
      error: (error: unknown) => {
        this.savingDiscount.set('');
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.refreshAfterChange(null, 'El pedido cambió, es terminal o ya tiene pagos. Se actualizaron el detalle y los saldos.');
          return;
        }
        this.paymentError.set(this.describeError(error));
      },
    });
  }

  private sendPayment(attempt: PendingPaymentAttempt): void {
    this.savingPayment.set(true);
    this.paymentError.set('');
    this.paymentNotice.set('');
    this.api.recordCounterPayment(
      attempt.organizationId,
      attempt.restaurantId,
      attempt.branchId,
      attempt.orderId,
      attempt.serializedPayload,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.savingPayment.set(false);
        this.pendingPaymentAttempt = null;
        this.paymentOutcomeUnknown.set(false);
        this.paymentAttemptPendingChange.emit(false);
        this.allocations.set({});
        this.allocationsTouched.set(false);
        this.externalPaymentConfirmed.set(false);
        this.refreshAfterChange('Pago registrado.', null, true);
      },
      error: (error: unknown) => {
        this.savingPayment.set(false);
        if (error instanceof HttpErrorResponse && (error.status === 0 || error.status >= 500)) {
          this.paymentOutcomeUnknown.set(true);
          this.paymentAttemptPendingChange.emit(true);
          this.paymentError.set('No se confirmó el resultado del cobro. Reintenta la misma operación; no cambies método ni asignaciones.');
          return;
        }
        this.pendingPaymentAttempt = null;
        this.paymentOutcomeUnknown.set(false);
        this.paymentAttemptPendingChange.emit(false);
        this.allocations.set({});
        this.allocationsTouched.set(false);
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.refreshAfterChange(
            null,
            'Los saldos cambiaron. Se recargaron detalle y resumen; revisa las asignaciones antes de iniciar otro cobro.',
            true,
          );
          return;
        }
        this.paymentError.set(this.describeError(error));
      },
    });
  }

  private refreshAfterChange(
    successMessage: string | null,
    conflictMessage: string | null,
    paymentChanged = false,
  ): void {
    const order = this.currentOrder();
    if (!order) return;
    this.refreshing.set(true);
    forkJoin({
      order: this.api.detail(this.organizationId, this.restaurantId, this.branchId, order.orderId),
      summary: this.api.paymentSummary(
        this.organizationId, this.restaurantId, this.branchId, order.orderId,
      ),
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: ({ order: updatedOrder, summary }) => {
        this.refreshing.set(false);
        this.currentOrder.set(updatedOrder);
        this.paymentSummary.set(summary);
        this.orderDiscountInput.set(updatedOrder.discountPercentage ?? '');
        this.lineDiscountInputs.set(Object.fromEntries(
          (updatedOrder.lines ?? []).map((line) => [line.orderLineId, line.discountPercentage ?? '']),
        ));
        this.savingDiscount.set('');
        this.allocations.set({});
        this.allocationsTouched.set(false);
        if (paymentChanged) {
          this.paymentMethod.set('Cash');
          this.cashSession.set(null);
          this.cashCheckState.set('unchecked');
          this.cashCheckedBranchKey = '';
          if (this.canRecordPayment()) this.checkCashSession();
        }
        this.paymentNotice.set(successMessage ?? '');
        this.paymentError.set(conflictMessage ?? '');
        this.orderUpdated.emit(updatedOrder);
      },
      error: (error: unknown) => {
        this.refreshing.set(false);
        this.savingDiscount.set('');
        this.paymentNotice.set('');
        this.paymentError.set(
          successMessage
            ? `${successMessage} No se pudo actualizar el resumen: ${this.describeError(error)}`
            : conflictMessage ?? this.describeError(error),
        );
      },
    });
  }

  private hasEffectivePermission(permission: string): boolean {
    const organizationId = this.organizationId;
    const restaurantId = this.restaurantId;
    const branchId = this.branchId;
    return this.permissionGrants().some((grant) =>
      grant.permissionKey === permission
      && ((grant.scopeType === 'Organization' && grant.resourceId === organizationId)
        || (grant.scopeType === 'Restaurant' && grant.resourceId === restaurantId)
        || (grant.scopeType === 'Branch' && grant.resourceId === branchId)),
    );
  }

  private currentBranchKey(): string {
    return `${this.organizationId}|${this.restaurantId}|${this.branchId}`;
  }

  private currentScopeKey(): string {
    return `${this.organizationId}|${this.restaurantId}|${this.branchId}|${this.order.orderId}`;
  }

  private describeError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      const detail = typeof error.error?.error === 'string' ? error.error.error : '';
      if (error.status === 0) return 'No se pudo conectar con el servidor.';
      if (error.status === 400) return detail || 'La solicitud contiene datos no válidos.';
      if (error.status === 403) return 'No tienes permiso para esta operación.';
      if (error.status === 404) return 'El pedido o la sesión de caja ya no está disponible.';
      if (error.status === 409) return detail || 'El pedido cambió; actualiza el detalle y los saldos.';
      return detail || 'No se pudo completar la operación.';
    }
    return 'No se pudo completar la operación.';
  }
}
