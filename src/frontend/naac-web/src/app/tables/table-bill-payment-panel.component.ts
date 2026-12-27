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
import { catchError, forkJoin, map, of, switchMap, throwError } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { CashApiService, CashSession } from '../cash/cash-api.service';
import { cop } from '../catalog/catalog-api.service';
import {
  CounterPaymentSummary,
  Order,
  OrderLine,
  OrdersApiService,
  PaymentRefundResponse,
} from '../orders/orders-api.service';
import { PaymentRefundPanelComponent } from '../orders/payment-refund-panel.component';
import {
  TableBill,
  TableBillPaymentLine,
  TableBillPaymentSummary,
  TableSession,
  TablesApiService,
} from './tables-api.service';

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
  tableSessionId: string;
  tableBillId: string;
  serializedPayload: string;
}

interface RelatedOrderData {
  details: Record<string, Order>;
  paymentSummaries: Record<string, CounterPaymentSummary>;
}

interface PaymentAttemptPendingEvent {
  tableBillId: string;
  pending: boolean;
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
  selector: 'app-table-bill-payment-panel',
  styleUrl: './table-bill-payment-panel.component.scss',
  templateUrl: './table-bill-payment-panel.component.html',
})
export class TableBillPaymentPanelComponent implements OnChanges {
  @Input({ required: true }) organizationId = '';
  @Input({ required: true }) restaurantId = '';
  @Input({ required: true }) branchId = '';
  @Input({ required: true }) session!: TableSession;
  @Input({ required: true }) bill!: TableBill;
  @Input() set paymentOperationsLocked(value: boolean) {
    this.otherPaymentPending.set(value);
  }
  @Output() readonly paymentAttemptPendingChange =
    new EventEmitter<PaymentAttemptPendingEvent>();
  @Output() readonly summaryUpdated = new EventEmitter<TableBillPaymentSummary>();
  @Output() readonly ordersUpdated = new EventEmitter<Order[]>();

  private readonly tablesApi = inject(TablesApiService);
  private readonly ordersApi = inject(OrdersApiService);
  private readonly auth = inject(AuthApiService);
  private readonly cashApi = inject(CashApiService);
  private readonly destroyRef = inject(DestroyRef);
  private loadedScopeKey = '';
  private permissionOrganizationId = '';
  private pendingPaymentAttempt: PendingPaymentAttempt | null = null;
  private cashCheckedBranchKey = '';
  readonly otherPaymentPending = signal(false);

  readonly open = signal(false);
  readonly paymentSummary = signal<TableBillPaymentSummary | null>(null);
  readonly orderDetails = signal<Record<string, Order>>({});
  readonly orderPaymentSummaries = signal<Record<string, CounterPaymentSummary>>({});
  readonly permissionGrants = signal<EffectivePermissionGrant[]>([]);
  readonly loading = signal(false);
  readonly refreshing = signal(false);
  readonly orderDataReady = signal(false);
  readonly orderDataError = signal('');
  readonly paymentError = signal('');
  readonly paymentNotice = signal('');
  readonly savingDiscount = signal('');
  readonly savingPayment = signal(false);
  readonly paymentOutcomeUnknown = signal(false);
  readonly pendingRefundPaymentId = signal<string | null>(null);
  readonly allocations = signal<Record<string, string>>({});
  readonly allocationsTouched = signal(false);
  readonly orderDiscountInputs = signal<Record<string, string>>({});
  readonly lineDiscountInputs = signal<Record<string, string>>({});
  readonly paymentMethod = signal<PaymentMethod>('Cash');
  readonly externalReference = signal('');
  readonly externalPaymentConfirmed = signal(false);
  readonly cashCheckState = signal<CashCheckState>('unchecked');
  readonly cashSession = signal<CashSession | null>(null);
  readonly cashCheckError = signal('');

  readonly canReadTables = computed(() => this.hasEffectivePermission('tables.read'));
  readonly canRecordPayment = computed(() => this.hasEffectivePermission('payments.record'));
  readonly canRefundCash = computed(() => this.hasEffectivePermission('payments.refund_cash'));
  readonly canApplyDiscount = computed(() => this.hasEffectivePermission('discounts.apply'));
  readonly canReadOrders = computed(() => this.hasEffectivePermission('orders.read'));
  readonly canCheckCashSession = computed(() =>
    CASH_PERMISSIONS.some((permission) => this.hasEffectivePermission(permission)),
  );
  readonly paymentLines = computed(() => this.paymentSummary()?.lines ?? []);
  readonly accountCanAcceptPayment = computed(() => {
    const summary = this.paymentSummary();
    return !!summary
      && summary.sessionStatus !== 'Closed'
      && summary.billStatus === 'Open'
      && amountCents(summary.balanceAmount) > 0n;
  });
  readonly allocationTotalCents = computed(() => {
    let total = 0n;
    for (const line of this.paymentLines()) {
      const value = this.allocations()[this.allocationKey(line)]?.trim();
      if (value && validAmount(value)) total += amountCents(value);
    }
    return total;
  });
  readonly allocationTotal = computed(() => amountText(this.allocationTotalCents()));
  readonly allocationIssue = computed(() => {
    const summary = this.paymentSummary();
    if (!summary) return 'El resumen de la cuenta aún no está disponible.';
    let total = 0n;
    for (const line of summary.lines) {
      const value = this.allocations()[this.allocationKey(line)]?.trim();
      if (!value) continue;
      if (!validAmount(value))
        return 'Cada asignación debe ser positiva y tener máximo dos decimales.';
      const assigned = amountCents(value);
      if (assigned <= 0n) return 'Cada asignación debe ser mayor que cero.';
      if (assigned > amountCents(line.balanceAmount))
        return 'Una asignación supera el saldo disponible de su línea.';
      total += assigned;
    }
    return total > 0n ? null : 'Asigna un importe positivo a una o más líneas con saldo.';
  });
  readonly canSubmitPayment = computed(() => {
    if (!this.canRecordPayment() || !this.accountCanAcceptPayment()
      || this.allocationIssue() !== null || this.savingPayment()
      || this.savingDiscount() !== '' || this.otherPaymentPending()) return false;
    if (this.pendingRefundPaymentId() !== null) return false;
    if (this.paymentMethod() === 'Cash')
      return this.cashCheckState() === 'open' && this.cashSession()?.registerCode === 'MAIN';
    return this.externalPaymentConfirmed() && this.externalReference().trim().length <= 100;
  });

  ngOnChanges(changes: SimpleChanges): void {
    if (!this.session || !this.bill) return;
    const scopeKey = `${this.organizationId}|${this.restaurantId}|${this.branchId}`
      + `|${this.session.tableSessionId}|${this.bill.tableBillId}`;
    if (scopeKey !== this.loadedScopeKey) {
      this.loadedScopeKey = scopeKey;
      this.open.set(false);
      this.paymentSummary.set(null);
      this.orderDetails.set({});
      this.orderPaymentSummaries.set({});
      this.orderDataReady.set(false);
      this.orderDataError.set('');
      this.allocations.set({});
      this.allocationsTouched.set(false);
      this.orderDiscountInputs.set({});
      this.lineDiscountInputs.set({});
      this.paymentError.set('');
      this.paymentNotice.set('');
      this.cashCheckState.set('unchecked');
      this.cashSession.set(null);
      this.cashCheckError.set('');
      this.cashCheckedBranchKey = '';
      this.pendingPaymentAttempt = null;
      this.paymentOutcomeUnknown.set(false);
      this.pendingRefundPaymentId.set(null);
      this.paymentAttemptPendingChange.emit({
        tableBillId: this.bill.tableBillId,
        pending: false,
      });
      if (this.permissionOrganizationId !== this.organizationId) {
        this.permissionOrganizationId = '';
        this.permissionGrants.set([]);
      }
    }
  }

  togglePanel(): void {
    if (this.otherPaymentPending() && !this.open()) return;
    if (this.paymentOutcomeUnknown()) return;
    if (this.open()) {
      this.open.set(false);
      return;
    }
    this.open.set(true);
    this.loadPanel(true);
  }

  refundOperationsLocked(paymentId: string): boolean {
    return this.pendingRefundPaymentId() !== null
      && this.pendingRefundPaymentId() !== paymentId
      || this.paymentOutcomeUnknown()
      || this.savingPayment()
      || this.savingDiscount() !== ''
      || this.otherPaymentPending();
  }

  onRefundAttemptPendingChange(paymentId: string, pending: boolean): void {
    if (pending) {
      this.pendingRefundPaymentId.set(paymentId);
      this.paymentAttemptPendingChange.emit({
        tableBillId: this.bill.tableBillId,
        pending: true,
      });
      return;
    }
    if (this.pendingRefundPaymentId() === paymentId)
      this.pendingRefundPaymentId.set(null);
    this.paymentAttemptPendingChange.emit({
      tableBillId: this.bill.tableBillId,
      pending: this.paymentOutcomeUnknown() || this.pendingRefundPaymentId() !== null,
    });
  }

  onRefundCompleted(response: PaymentRefundResponse): void {
    this.refreshAfterChange(
      `Reembolso confirmado: ${this.exactCop(response.amount)}; movimiento de caja ${response.cashMovementId}.`,
      null,
      true,
    );
  }

  retryPanelLoad(): void {
    this.loadPanel(true);
  }

  allocationKey(line: Pick<TableBillPaymentLine, 'orderId' | 'orderLineId'>): string {
    return `${line.orderId}|${line.orderLineId}`;
  }

  allocationValue(line: TableBillPaymentLine): string {
    return this.allocations()[this.allocationKey(line)] ?? '';
  }

  setAllocation(line: TableBillPaymentLine, value: string): void {
    if (this.paymentOutcomeUnknown() || this.otherPaymentPending()) return;
    if (!this.paymentSummary()?.lines.some((item) =>
      item.orderId === line.orderId && item.orderLineId === line.orderLineId)) return;
    this.allocationsTouched.set(true);
    this.allocations.update((current) => ({
      ...current,
      [this.allocationKey(line)]: value,
    }));
    this.paymentError.set('');
  }

  hasBalance(value: string): boolean {
    return amountCents(value) > 0n;
  }

  exactCop(value: string): string {
    return cop(value);
  }

  billLineFor(line: TableBillPaymentLine) {
    return this.bill.lines.find((item) =>
      item.orderId === line.orderId && item.orderLineId === line.orderLineId);
  }

  orderIds(): string[] {
    return [...new Set(this.paymentLines().map((line) => line.orderId))];
  }

  orderFor(orderId: string): Order | undefined {
    return this.orderDetails()[orderId];
  }

  orderLineFor(orderId: string, orderLineId: string): OrderLine | undefined {
    return this.orderFor(orderId)?.lines?.find((line) => line.orderLineId === orderLineId);
  }

  discountsLocked(orderId: string): boolean {
    return (this.orderPaymentSummaries()[orderId]?.payments.length ?? 0) > 0;
  }

  canEditDiscount(orderId: string): boolean {
    const order = this.orderFor(orderId);
    return this.canApplyDiscount()
      && this.canReadOrders()
      && this.orderDataReady()
      && !!order
      && !!this.orderPaymentSummaries()[orderId]
      && !this.discountsLocked(orderId)
      && (order.status === 'Open' || order.status === 'Submitted')
      && this.paymentSummary()?.sessionStatus !== 'Closed'
      && this.paymentSummary()?.billStatus === 'Open'
      && !this.savingDiscount()
      && !this.savingPayment()
      && !this.paymentOutcomeUnknown()
      && !this.otherPaymentPending();
  }

  setOrderDiscount(orderId: string, value: string): void {
    this.orderDiscountInputs.update((current) => ({ ...current, [orderId]: value }));
  }

  setLineDiscount(orderId: string, orderLineId: string, value: string): void {
    const key = `${orderId}|${orderLineId}`;
    this.lineDiscountInputs.update((current) => ({ ...current, [key]: value }));
  }

  applyOrderDiscount(orderId: string): void {
    const order = this.orderFor(orderId);
    const percentage = normalized(this.orderDiscountInputs()[orderId] ?? '');
    if (!this.canEditDiscount(orderId) || !order || !validPercentage(percentage)) {
      this.paymentError.set(this.discountValidationMessage(orderId, percentage));
      return;
    }
    this.runDiscount(
      `order:${orderId}`,
      this.ordersApi.applyOrderDiscount(
        this.organizationId, this.restaurantId, this.branchId,
        orderId, percentage, order.version,
      ),
    );
  }

  removeOrderDiscount(orderId: string): void {
    const order = this.orderFor(orderId);
    if (!this.canEditDiscount(orderId) || !order?.discountPercentage) return;
    this.runDiscount(
      `order:${orderId}`,
      this.ordersApi.removeOrderDiscount(
        this.organizationId, this.restaurantId, this.branchId, orderId, order.version,
      ),
    );
  }

  applyLineDiscount(orderId: string, orderLineId: string): void {
    const order = this.orderFor(orderId);
    const line = this.orderLineFor(orderId, orderLineId);
    const percentage = normalized(this.lineDiscountInputs()[`${orderId}|${orderLineId}`] ?? '');
    if (!this.canEditDiscount(orderId) || !order || !line || line.status === 'Cancelled'
      || !validPercentage(percentage)) {
      this.paymentError.set(this.discountValidationMessage(orderId, percentage));
      return;
    }
    this.runDiscount(
      `line:${orderLineId}`,
      this.ordersApi.applyLineDiscount(
        this.organizationId, this.restaurantId, this.branchId,
        orderId, orderLineId, percentage, order.version,
      ),
    );
  }

  removeLineDiscount(orderId: string, orderLineId: string): void {
    const order = this.orderFor(orderId);
    const line = this.orderLineFor(orderId, orderLineId);
    if (!this.canEditDiscount(orderId) || !order || !line || line.status === 'Cancelled'
      || !line.discountPercentage) return;
    this.runDiscount(
      `line:${orderLineId}`,
      this.ordersApi.removeLineDiscount(
        this.organizationId, this.restaurantId, this.branchId,
        orderId, orderLineId, order.version,
      ),
    );
  }

  changePaymentMethod(method: PaymentMethod): void {
    if (this.paymentOutcomeUnknown() || this.otherPaymentPending()) return;
    if (method !== 'Cash' && method !== 'Card' && method !== 'BankTransfer') {
      this.paymentError.set('Selecciona un método de pago disponible.');
      return;
    }
    this.paymentMethod.set(method);
    this.externalPaymentConfirmed.set(false);
    this.paymentError.set('');
    this.paymentNotice.set('');
    if (method === 'Cash') this.checkCashSession(true);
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

  submitPayment(): void {
    if (this.pendingPaymentAttempt) {
      this.sendPayment(this.pendingPaymentAttempt);
      return;
    }
    if (this.otherPaymentPending()) {
      this.paymentError.set('Resuelve el cobro pendiente de otra cuenta antes de iniciar otro pago.');
      return;
    }
    const summary = this.paymentSummary();
    if (!summary || !this.canRecordPayment()) {
      this.paymentError.set('No tienes permiso para registrar pagos o el resumen no está disponible.');
      return;
    }
    if (!this.accountCanAcceptPayment()) {
      this.paymentError.set('La sesión o la cuenta está cerrada o no tiene saldo cobrable.');
      return;
    }
    if (this.savingDiscount()) {
      this.paymentError.set('Espera a que termine el cambio de descuento antes de cobrar.');
      return;
    }
    const issue = this.allocationIssue();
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
      tableSessionId: this.session.tableSessionId,
      tableBillId: this.bill.tableBillId,
      serializedPayload,
    };
    this.sendPayment(this.pendingPaymentAttempt);
  }

  private loadPanel(force = false): void {
    if (this.loading() || (!force && this.paymentSummary())) return;
    if (!this.canReadTables() && this.permissionOrganizationId === this.organizationId) {
      this.paymentError.set('No tienes el permiso efectivo tables.read para consultar esta cuenta.');
      return;
    }
    this.loading.set(true);
    this.paymentError.set('');
    this.paymentNotice.set('');
    this.loadSnapshot().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (snapshot) => {
        this.loading.set(false);
        this.paymentSummary.set(snapshot.summary);
        this.orderDetails.set(snapshot.related.details);
        this.orderPaymentSummaries.set(snapshot.related.paymentSummaries);
        this.initializeDiscountInputs(snapshot.related.details);
        this.summaryUpdated.emit(snapshot.summary);
        this.ordersUpdated.emit(Object.values(snapshot.related.details));
        if (this.paymentMethod() === 'Cash' && this.canRecordPayment())
          this.checkCashSession(true);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.paymentError.set(this.describeError(error));
      },
    });
  }

  private loadSnapshot() {
    const permissions$ = this.permissionOrganizationId === this.organizationId
      ? of(this.permissionGrants())
      : this.auth.getEffectivePermissions(this.organizationId);
    return forkJoin({
      summary: this.tablesApi.tableBillPaymentSummary(
        this.organizationId, this.restaurantId, this.branchId,
        this.session.tableSessionId, this.bill.tableBillId,
      ),
      permissions: permissions$,
    }).pipe(
      switchMap(({ summary, permissions }) => {
        this.permissionOrganizationId = this.organizationId;
        this.permissionGrants.set(permissions);
        if (summary.tableSessionId !== this.session.tableSessionId
          || summary.tableBillId !== this.bill.tableBillId) {
          return throwError(() => new Error('El resumen recibido no corresponde a esta cuenta.'));
        }
        return this.loadRelatedOrders(summary.lines.map((line) => line.orderId))
          .pipe(map((related) => ({ summary, related })));
      }),
    );
  }

  private loadRelatedOrders(orderIds: string[]) {
    this.orderDataError.set('');
    this.orderDataReady.set(false);
    if (!this.canApplyDiscount()) {
      this.orderDataReady.set(true);
      return of({ details: {}, paymentSummaries: {} } satisfies RelatedOrderData);
    }
    if (!this.canReadOrders()) {
      this.orderDataError.set(
        'Para aplicar descuentos se necesita además orders.read, requerido para obtener la versión actual y comprobar pagos del pedido.',
      );
      return of({ details: {}, paymentSummaries: {} } satisfies RelatedOrderData);
    }
    const distinctOrderIds = [...new Set(orderIds)];
    if (distinctOrderIds.length === 0) {
      this.orderDataReady.set(true);
      return of({ details: {}, paymentSummaries: {} } satisfies RelatedOrderData);
    }
    return forkJoin(distinctOrderIds.map((orderId) => forkJoin({
      detail: this.ordersApi.detail(
        this.organizationId, this.restaurantId, this.branchId, orderId,
      ),
      paymentSummary: this.ordersApi.paymentSummary(
        this.organizationId, this.restaurantId, this.branchId, orderId,
      ),
    }))).pipe(
      map((items) => {
        const details: Record<string, Order> = {};
        const paymentSummaries: Record<string, CounterPaymentSummary> = {};
        items.forEach(({ detail, paymentSummary }, index) => {
          const orderId = distinctOrderIds[index];
          if (detail.orderId !== orderId || detail.channel !== 'DineIn'
            || detail.tableSessionId !== this.session.tableSessionId
            || paymentSummary.orderId !== orderId || paymentSummary.channel !== 'DineIn') {
            throw new Error('Un pedido relacionado no corresponde a esta sesión DineIn.');
          }
          details[orderId] = detail;
          paymentSummaries[orderId] = paymentSummary;
        });
        this.orderDataReady.set(true);
        return { details, paymentSummaries };
      }),
      catchError((error: unknown) => {
        this.orderDataError.set(
          `No se pudieron confirmar versiones y pagos de los pedidos; los descuentos quedan bloqueados. ${this.describeError(error)}`,
        );
        this.orderDataReady.set(false);
        return of({ details: {}, paymentSummaries: {} } satisfies RelatedOrderData);
      }),
    );
  }

  private initializeDiscountInputs(details: Record<string, Order>): void {
    this.orderDiscountInputs.set(Object.fromEntries(
      Object.values(details).map((order) => [order.orderId, order.discountPercentage ?? '']),
    ));
    this.lineDiscountInputs.set(Object.fromEntries(
      Object.values(details).flatMap((order) =>
        (order.lines ?? []).map((line) => [`${order.orderId}|${line.orderLineId}`, line.discountPercentage ?? '']),
      ),
    ));
  }

  private runDiscount(
    actionKey: string,
    request: ReturnType<OrdersApiService['applyOrderDiscount']>,
  ): void {
    this.savingDiscount.set(actionKey);
    this.paymentError.set('');
    this.paymentNotice.set('');
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.refreshAfterChange(
        'Descuento actualizado.',
        null,
      ),
      error: (error: unknown) => {
        this.savingDiscount.set('');
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.refreshAfterChange(
            null,
            'El pedido cambió, está cerrado o ya tiene pagos.',
          );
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
    this.tablesApi.recordTableBillPayment(
      attempt.organizationId,
      attempt.restaurantId,
      attempt.branchId,
      attempt.tableSessionId,
      attempt.tableBillId,
      attempt.serializedPayload,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.savingPayment.set(false);
        this.pendingPaymentAttempt = null;
        this.paymentOutcomeUnknown.set(false);
        this.paymentAttemptPendingChange.emit({
          tableBillId: attempt.tableBillId,
          pending: false,
        });
        this.allocations.set({});
        this.allocationsTouched.set(false);
        this.externalReference.set('');
        this.externalPaymentConfirmed.set(false);
        this.paymentMethod.set('Cash');
        this.refreshAfterChange('Pago registrado.', null, true);
      },
      error: (error: unknown) => {
        this.savingPayment.set(false);
        if (!(error instanceof HttpErrorResponse) || error.status === 0 || error.status >= 500) {
          this.paymentOutcomeUnknown.set(true);
          this.paymentAttemptPendingChange.emit({
            tableBillId: attempt.tableBillId,
            pending: true,
          });
          this.paymentError.set(
            'No se confirmó el resultado del cobro. Reintenta la misma operación; se conservan la clave y las asignaciones originales.',
          );
          return;
        }
        this.pendingPaymentAttempt = null;
        this.paymentOutcomeUnknown.set(false);
        this.paymentAttemptPendingChange.emit({
          tableBillId: attempt.tableBillId,
          pending: false,
        });
        this.allocations.set({});
        this.allocationsTouched.set(false);
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.refreshAfterChange(
            null,
            'La cuenta o sus saldos cambiaron. Revisa las asignaciones antes de iniciar otro cobro.',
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
    this.refreshing.set(true);
    this.loadSnapshot().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (snapshot) => {
        this.refreshing.set(false);
        this.paymentSummary.set(snapshot.summary);
        this.orderDetails.set(snapshot.related.details);
        this.orderPaymentSummaries.set(snapshot.related.paymentSummaries);
        this.initializeDiscountInputs(snapshot.related.details);
        this.savingDiscount.set('');
        this.allocations.set({});
        this.allocationsTouched.set(false);
        if (paymentChanged) {
          this.cashSession.set(null);
          this.cashCheckState.set('unchecked');
          this.cashCheckedBranchKey = '';
          if (this.canRecordPayment()) this.checkCashSession(true);
        }
        this.paymentNotice.set(successMessage ?? '');
        this.paymentError.set(conflictMessage
          ? `${conflictMessage} Se actualizaron los datos de la cuenta.`
          : '');
        this.summaryUpdated.emit(snapshot.summary);
        this.ordersUpdated.emit(Object.values(snapshot.related.details));
      },
      error: (error: unknown) => {
        this.refreshing.set(false);
        this.savingDiscount.set('');
        this.paymentNotice.set('');
        this.paymentError.set(successMessage
          ? `${successMessage} No se pudo actualizar la cuenta: ${this.describeError(error)}`
          : conflictMessage
            ? `${conflictMessage} No se pudo actualizar la cuenta: ${this.describeError(error)}`
            : this.describeError(error));
      },
    });
  }

  private discountValidationMessage(orderId: string, percentage: string): string {
    if (!validPercentage(percentage))
      return 'Ingresa un porcentaje mayor que 0 y hasta 100, con máximo cuatro decimales.';
    if (!this.canApplyDiscount())
      return 'No tienes el permiso efectivo discounts.apply.';
    if (!this.canReadOrders() || !this.orderDataReady())
      return this.orderDataError() || 'No se pudo confirmar la versión actual del pedido.';
    if (this.discountsLocked(orderId))
      return 'Los descuentos quedan bloqueados después del primer pago del pedido.';
    const order = this.orderFor(orderId);
    if (order && order.status !== 'Open' && order.status !== 'Submitted')
      return 'No se pueden cambiar descuentos de un pedido cerrado o terminal.';
    return 'No se puede cambiar el descuento; revisa el estado de la cuenta y del pedido.';
  }

  private hasEffectivePermission(permission: string): boolean {
    return this.permissionGrants().some((grant) =>
      grant.permissionKey === permission
      && ((grant.scopeType === 'Organization' && grant.resourceId === this.organizationId)
        || (grant.scopeType === 'Restaurant' && grant.resourceId === this.restaurantId)
        || (grant.scopeType === 'Branch' && grant.resourceId === this.branchId)),
    );
  }

  private currentBranchKey(): string {
    return `${this.organizationId}|${this.restaurantId}|${this.branchId}`;
  }

  private describeError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      let detail = typeof error.error?.error === 'string' ? error.error.error : '';
      if (!detail && typeof error.error === 'string') {
        try {
          const parsed = JSON.parse(error.error) as { error?: unknown; message?: unknown };
          if (typeof parsed.error === 'string') detail = parsed.error;
          else if (typeof parsed.message === 'string') detail = parsed.message;
        } catch {
          detail = error.error;
        }
      }
      if (error.status === 0) return 'No se pudo conectar con el servidor.';
      if (error.status === 400) return detail || 'La solicitud contiene datos no válidos.';
      if (error.status === 403) return 'No tienes permiso para esta operación.';
      if (error.status === 404) return 'La sesión o cuenta ya no está disponible.';
      if (error.status === 409) return detail || 'La cuenta cambió; actualiza sus saldos.';
      return detail || 'No se pudo completar la operación.';
    }
    return error instanceof Error ? error.message : 'No se pudo completar la operación.';
  }
}
