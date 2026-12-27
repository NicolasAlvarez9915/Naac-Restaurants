import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  ViewChild,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { DatePipe } from '@angular/common';
import { forkJoin } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { cop, Sale } from '../catalog/catalog-api.service';
import {
  CreateOrderLine,
  CreateOrderPayload,
  Order,
  OrderCustomer,
  OrderLine,
  OrderPage,
  OrdersApiService,
  OrdersBranch,
  OrdersRestaurant,
  CancelOrderLineResponse,
  CounterPaymentSummary,
  DeliveryCorrectionPayload,
  DeliveryCorrectionResponse,
  SubmittedKitchenRound,
} from './orders-api.service';
import { CounterPaymentPanelComponent } from './counter-payment-panel.component';
import {
  TablesApiService,
  TablesBranch,
  TableBillPaymentSummary,
  TablesContext,
} from '../tables/tables-api.service';

interface DraftLine extends CreateOrderLine {
  draftId: string;
  productName: string;
  variantName: string | null;
  optionNames: string[];
}

interface PendingAttempt {
  serializedPayload: string;
  idempotencyKey: string;
}

interface PendingSubmission {
  orderId: string;
  idempotencyKey: string;
}

interface PendingDeliveryCorrectionAttempt {
  serializedPayload: string;
  idempotencyKey: string;
}

interface TableSessionOption {
  tableSessionId: string;
  diningTableId: string;
  tableCode: string;
  tableName: string;
  status: 'Active' | 'BillRequested';
}

interface DineInBillReference {
  tableSessionId: string;
  tableBillId: string;
}

const cancellationReasons = [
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

type CancellationReasonCode = (typeof cancellationReasons)[number]['code'];

@Component({
  selector: 'app-orders-page',
  imports: [CounterPaymentPanelComponent, DatePipe, MatButtonModule, RouterLink],
  styleUrl: './orders-page.component.scss',
  templateUrl: './orders-page.component.html',
})
export class OrdersPageComponent {
  readonly session = inject(SessionService);
  private readonly api = inject(OrdersApiService);
  private readonly tablesApi = inject(TablesApiService);
  private readonly destroyRef = inject(DestroyRef);
  private pendingAttempt: PendingAttempt | null = null;
  private pendingSubmission: PendingSubmission | null = null;
  private pendingDeliveryCorrectionAttempt: PendingDeliveryCorrectionAttempt | null = null;
  private loadVersion = 0;
  private tableLoadVersion = 0;

  readonly loadingContext = signal(false);
  readonly loadingSale = signal(false);
  readonly loadingOrders = signal(false);
  readonly loadingCustomers = signal(false);
  readonly loadingTablesContext = signal(false);
  readonly creating = signal(false);
  readonly submitting = signal(false);
  readonly deliveringLineId = signal<string | null>(null);
  readonly cancellingLineId = signal<string | null>(null);
  readonly correctingLineId = signal<string | null>(null);
  readonly orderRefreshAvailable = signal(false);
  readonly cancellationDialogLine = signal<OrderLine | null>(null);
  readonly cancellationReasonCode = signal<CancellationReasonCode | ''>('');
  readonly cancellationReasonText = signal('');
  readonly cancellationDialogError = signal('');
  readonly cancellationResult = signal<CancelOrderLineResponse | null>(null);
  readonly cancellationPaymentSummary = signal<CounterPaymentSummary | null>(null);
  readonly cancellationBillSummaries = signal<TableBillPaymentSummary[]>([]);
  readonly paymentPanelRefreshVersion = signal(0);
  readonly deliveryCorrectionResult = signal<DeliveryCorrectionResponse | null>(null);
  readonly deliveryCorrectionDialogLine = signal<OrderLine | null>(null);
  readonly actualDeliveredProductId = signal('');
  readonly actualDeliveredProductVariantId = signal('');
  readonly replacementProductId = signal('');
  readonly replacementProductVariantId = signal('');
  readonly replacementModifierOptionIds = signal<string[]>([]);
  readonly replacementNote = signal('');
  readonly deliveryCorrectionReasonText = signal('');
  readonly deliveryCorrectionDialogError = signal('');
  readonly loadingDeliveryCorrectionCatalog = signal(false);
  readonly deliveryCorrectionCatalogError = signal('');
  readonly contextError = signal('');
  readonly saleError = signal('');
  readonly orderError = signal('');
  readonly customerError = signal('');
  readonly tablesContextError = signal('');
  readonly customerQuery = signal('');
  readonly customerCandidates = signal<OrderCustomer[]>([]);
  readonly selectedCustomer = signal<OrderCustomer | null>(null);
  readonly orderChannel = signal<'Counter' | 'DineIn'>('Counter');
  readonly authorizedTableBranches = signal<TablesBranch[]>([]);
  readonly tablesContext = signal<TablesContext | null>(null);
  readonly selectedTableSessionId = signal('');
  readonly notice = signal('');
  readonly submissionResult = signal<SubmittedKitchenRound | null>(null);
  readonly restaurants = signal<OrdersRestaurant[]>([]);
  readonly selectedRestaurantId = signal('');
  readonly selectedBranchId = signal('');
  readonly sale = signal<Sale | null>(null);
  readonly deliveryCorrectionCatalog = signal<Sale | null>(null);
  readonly orders = signal<Order[]>([]);
  readonly selectedOrder = signal<Order | null>(null);
  readonly counterPaymentPanelOpen = signal(false);
  readonly paymentAttemptPending = signal(false);
  readonly nextCursor = signal<string | null>(null);
  readonly productId = signal('');
  readonly variantId = signal('');
  readonly quantity = signal(1);
  readonly lineNote = signal('');
  readonly selectedOptionIds = signal<string[]>([]);
  readonly draftLines = signal<DraftLine[]>([]);
  readonly orderNote = signal('');
  readonly editingDraftId = signal<string | null>(null);
  readonly organizationName = computed(() => {
    const organization = this.session.organizations().find(
      (item) => item.organizationId === this.session.selectedOrganizationId(),
    );
    return organization?.commercialName || organization?.legalName || '';
  });
  readonly selectedRestaurant = computed(() =>
    this.restaurants().find((item) => item.restaurantId === this.selectedRestaurantId()),
  );
  readonly selectedBranch = computed(() =>
    this.selectedRestaurant()?.branches.find(
      (item) => item.branchId === this.selectedBranchId(),
    ),
  );
  readonly canRead = computed(() => this.selectedBranch()?.canRead ?? false);
  readonly canCreate = computed(() => this.selectedBranch()?.canCreate ?? false);
  readonly canSubmit = computed(() => this.selectedBranch()?.canSubmit ?? false);
  readonly canCorrectDeliveryError = computed(() =>
    this.selectedBranch()?.canCorrectDeliveryError ?? false,
  );
  readonly canCancelUnservedLines = computed(() =>
    this.selectedBranch()?.canCancelUnservedLines ?? false,
  );
  readonly canMarkDelivered = computed(() => this.selectedBranch()?.canMarkDelivered ?? false);
  readonly canReadCustomers = computed(() =>
    this.canCreate() && (this.selectedBranch()?.canReadCustomers ?? false),
  );
  readonly canReadTables = computed(() => this.authorizedTableBranches().some(
    (branch) => branch.restaurantId === this.selectedRestaurantId()
      && branch.branchId === this.selectedBranchId()
      && branch.canRead,
  ));
  readonly tableSessionOptions = computed<TableSessionOption[]>(() => {
    if (!this.canReadTables()) return [];
    return (this.tablesContext()?.tables ?? []).flatMap((table) => {
      const session = table.activeSession;
      if (!session || (session.status !== 'Active' && session.status !== 'BillRequested'))
        return [];
      return [{
        tableSessionId: session.tableSessionId,
        diningTableId: table.diningTableId,
        tableCode: table.code,
        tableName: table.name,
        status: session.status,
      }];
    });
  });
  readonly selectedTableSession = computed(() =>
    this.tableSessionOptions().find(
      (session) => session.tableSessionId === this.selectedTableSessionId(),
    ),
  );
  readonly products = computed(() => this.sale()?.categories.flatMap((category) =>
    category.products.map((product) => ({
      ...product,
      categoryName: category.name,
    })),
  ) ?? []);
  readonly deliveryCorrectionProducts = computed(() =>
    this.deliveryCorrectionCatalog()?.categories.flatMap((category) =>
      category.products.map((product) => ({ ...product, categoryName: category.name })),
    ) ?? [],
  );
  readonly actualDeliveredProduct = computed(() =>
    this.deliveryCorrectionProducts().find(
      (item) => item.productId === this.actualDeliveredProductId(),
    ),
  );
  readonly replacementProduct = computed(() =>
    this.deliveryCorrectionProducts().find(
      (item) => item.productId === this.replacementProductId(),
    ),
  );
  readonly selectedProduct = computed(() =>
    this.products().find((item) => item.productId === this.productId()),
  );
  readonly cop = cop;
  readonly cancellationReasons = cancellationReasons;
  @ViewChild('cancelLineDialog') private cancelLineDialog?: ElementRef<HTMLDialogElement>;
  @ViewChild('deliveryCorrectionDialog')
  private deliveryCorrectionDialog?: ElementRef<HTMLDialogElement>;

  constructor() {
    effect(() => {
      const organizationId = this.session.selectedOrganizationId();
      this.resetOrganizationState();
      if (!organizationId) return;
      this.loadContext(organizationId);
    });
  }

  loadContext(organizationId = this.session.selectedOrganizationId()) {
    if (!organizationId) return;
    this.loadingContext.set(true);
    this.contextError.set('');
    this.api.context(organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (restaurants) => {
          if (this.session.selectedOrganizationId() !== organizationId) return;
          this.loadingContext.set(false);
          this.restaurants.set(restaurants);
          const firstRestaurant = restaurants[0];
          const firstBranch = firstRestaurant?.branches[0];
          if (firstRestaurant && firstBranch)
            this.selectBranch(firstRestaurant.restaurantId, firstBranch.branchId);
        },
        error: (error: unknown) => {
          if (this.session.selectedOrganizationId() !== organizationId) return;
          this.loadingContext.set(false);
          this.contextError.set(this.describeError(error));
        },
      });
  }

  changeRestaurant(restaurantId: string) {
    if (this.paymentAttemptPending()) {
      this.notice.set('Resuelve el cobro pendiente antes de cambiar de restaurante o sucursal.');
      return;
    }
    const firstBranch = this.restaurants().find(
      (restaurant) => restaurant.restaurantId === restaurantId,
    )?.branches[0];
    if (firstBranch) this.selectBranch(restaurantId, firstBranch.branchId);
  }

  selectBranch(restaurantId: string, branchId: string) {
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    const branch = restaurant?.branches.find((item) => item.branchId === branchId);
    if (!restaurant || !branch) return;
    if (this.paymentAttemptPending()) {
      this.notice.set('Resuelve el cobro pendiente antes de cambiar de restaurante o sucursal.');
      return;
    }

    this.dismissCancellationDialog();
    this.dismissDeliveryCorrectionDialog();
    this.loadVersion++;
    this.clearTablesContext();
    this.selectedRestaurantId.set(restaurantId);
    this.selectedBranchId.set(branchId);
    this.sale.set(null);
    this.deliveryCorrectionCatalog.set(null);
    this.saleError.set('');
    this.deliveryCorrectionCatalogError.set('');
    this.loadingDeliveryCorrectionCatalog.set(false);
    this.orders.set([]);
    this.selectedOrder.set(null);
    this.counterPaymentPanelOpen.set(false);
    this.deliveringLineId.set(null);
    this.cancellingLineId.set(null);
    this.correctingLineId.set(null);
    this.orderRefreshAvailable.set(false);
    this.cancellationResult.set(null);
    this.cancellationPaymentSummary.set(null);
    this.cancellationBillSummaries.set([]);
    this.deliveryCorrectionResult.set(null);
    this.dismissCancellationDialog();
    this.nextCursor.set(null);
    this.resetCustomerSelection();
    this.resetDraft();
    const organizationId = this.session.selectedOrganizationId();
    if (!organizationId) return;

    const version = this.loadVersion;
    if (branch.canCreate) {
      this.loadingSale.set(true);
      this.api.sale(organizationId, restaurantId, branchId)
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe({
          next: (sale) => {
            if (version !== this.loadVersion) return;
            this.sale.set(sale);
            this.loadingSale.set(false);
          },
          error: (error: unknown) => {
            if (version !== this.loadVersion) return;
            this.loadingSale.set(false);
            this.saleError.set(this.describeError(error));
          },
        });
    }

    if (branch.canCorrectDeliveryError) {
      this.loadDeliveryCorrectionCatalog(organizationId, restaurantId, branchId, version);
    }

    if (branch.canRead) this.loadOrders(true);
    if (this.orderChannel() === 'DineIn')
      this.loadTablesContext(organizationId, restaurantId, branchId, this.loadVersion);
  }

  changeOrderChannel(channel: 'Counter' | 'DineIn') {
    if (this.orderChannel() === channel || this.creating()) return;
    this.orderChannel.set(channel);
    this.invalidateAttempt();
    this.orderError.set('');
    this.notice.set('');
    this.clearTablesContext();
    if (channel !== 'DineIn') return;

    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (organizationId && restaurantId && branchId)
      this.loadTablesContext(organizationId, restaurantId, branchId, this.loadVersion);
  }

  selectTableSession(tableSessionId: string) {
    if (!this.tableSessionOptions().some((session) =>
      session.tableSessionId === tableSessionId)) return;
    if (this.selectedTableSessionId() === tableSessionId) return;
    this.selectedTableSessionId.set(tableSessionId);
    this.invalidateAttempt();
    this.orderError.set('');
    this.notice.set('');
  }

  reloadTablesContext() {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (this.orderChannel() !== 'DineIn' || !organizationId || !restaurantId || !branchId)
      return;
    this.loadTablesContext(organizationId, restaurantId, branchId, this.loadVersion, true);
  }

  private loadTablesContext(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    branchVersion: number,
    preserveSelection = false,
  ) {
    const requestVersion = ++this.tableLoadVersion;
    const previousSessionId = preserveSelection ? this.selectedTableSessionId() : '';
    this.loadingTablesContext.set(true);
    this.tablesContextError.set('');
    this.authorizedTableBranches.set([]);
    this.tablesContext.set(null);
    if (!preserveSelection) this.selectedTableSessionId.set('');

    this.tablesApi.organizationContext(organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (branches) => {
          if (!this.isCurrentTableLoad(
            requestVersion, branchVersion, restaurantId, branchId,
          )) return;
          this.authorizedTableBranches.set(branches);
          const authorizedBranch = branches.find((item) =>
            item.restaurantId === restaurantId
            && item.branchId === branchId
            && item.canRead,
          );
          if (!authorizedBranch) {
            this.loadingTablesContext.set(false);
            this.selectedTableSessionId.set('');
            this.tablesContextError.set(
              'Esta sucursal no tiene permiso de lectura de mesas. Cambia a Counter o solicita acceso a Mesas y cuentas.',
            );
            return;
          }

          this.tablesApi.branchContext(organizationId, restaurantId, branchId)
            .pipe(takeUntilDestroyed(this.destroyRef))
            .subscribe({
              next: (context) => {
                if (!this.isCurrentTableLoad(
                  requestVersion, branchVersion, restaurantId, branchId,
                )) return;
                this.tablesContext.set(context);
                this.loadingTablesContext.set(false);
                if (previousSessionId && this.tableSessionOptions().some(
                  (item) => item.tableSessionId === previousSessionId,
                )) {
                  this.selectedTableSessionId.set(previousSessionId);
                } else if (previousSessionId) {
                  this.selectedTableSessionId.set('');
                }
              },
              error: (error: unknown) => {
                if (!this.isCurrentTableLoad(
                  requestVersion, branchVersion, restaurantId, branchId,
                )) return;
                this.loadingTablesContext.set(false);
                this.selectedTableSessionId.set('');
                this.tablesContextError.set(this.describeTablesError(error));
              },
            });
        },
        error: (error: unknown) => {
          if (!this.isCurrentTableLoad(
            requestVersion, branchVersion, restaurantId, branchId,
          )) return;
          this.loadingTablesContext.set(false);
          this.tablesContextError.set(this.describeTablesError(error));
        },
      });
  }

  private isCurrentTableLoad(
    requestVersion: number,
    branchVersion: number,
    restaurantId: string,
    branchId: string,
  ): boolean {
    return requestVersion === this.tableLoadVersion
      && branchVersion === this.loadVersion
      && this.orderChannel() === 'DineIn'
      && this.selectedRestaurantId() === restaurantId
      && this.selectedBranchId() === branchId;
  }

  private clearTablesContext() {
    this.tableLoadVersion++;
    this.loadingTablesContext.set(false);
    this.tablesContextError.set('');
    this.authorizedTableBranches.set([]);
    this.tablesContext.set(null);
    this.selectedTableSessionId.set('');
  }

  reloadDeliveryCorrectionCatalog() {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId || !this.canCorrectDeliveryError()) return;
    this.loadDeliveryCorrectionCatalog(
      organizationId, restaurantId, branchId, this.loadVersion,
    );
  }

  isDeliveryCorrectionReplacement(order: Order, line: OrderLine): boolean {
    return order.lines?.some((original) =>
    (original.deliveryCorrections ?? []).some(
      (correction) => correction.replacementOrderLineId === line.orderLineId,
    ),
    ) ?? false;
  }

  private loadDeliveryCorrectionCatalog(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    version: number,
  ) {
    this.loadingDeliveryCorrectionCatalog.set(true);
    this.deliveryCorrectionCatalogError.set('');
    this.api.deliveryCorrectionCatalog(organizationId, restaurantId, branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (catalog) => {
          if (version !== this.loadVersion) return;
          this.deliveryCorrectionCatalog.set(catalog);
          this.loadingDeliveryCorrectionCatalog.set(false);
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.loadingDeliveryCorrectionCatalog.set(false);
          this.deliveryCorrectionCatalogError.set(this.describeError(error));
        },
      });
  }

  loadOrders(reset: boolean, cursor?: string | null) {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId || !this.canRead()) return;

    const version = this.loadVersion;
    this.loadingOrders.set(true);
    this.orderError.set('');
    this.api.list(organizationId, restaurantId, branchId, cursor)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (page: OrderPage) => {
          if (version !== this.loadVersion) return;
          this.loadingOrders.set(false);
          this.orders.set(reset ? page.items : [...this.orders(), ...page.items]);
          this.nextCursor.set(page.nextCursor);
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.loadingOrders.set(false);
          this.orderError.set(this.describeError(error));
        },
      });
  }

  loadMore() {
    const cursor = this.nextCursor();
    if (cursor && !this.loadingOrders()) this.loadOrders(false, cursor);
  }

  searchCustomers() {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    const query = this.customerQuery().trim();
    if (!this.canReadCustomers() || !organizationId || !restaurantId || !branchId) return;
    if (query.length < 2 || query.length > 80) {
      this.customerError.set('La búsqueda debe tener entre 2 y 80 caracteres.');
      this.customerCandidates.set([]);
      return;
    }

    const version = this.loadVersion;
    this.loadingCustomers.set(true);
    this.customerError.set('');
    this.api.customers(organizationId, restaurantId, branchId, query)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (customers) => {
          if (version !== this.loadVersion) return;
          this.loadingCustomers.set(false);
          this.customerCandidates.set(customers);
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.loadingCustomers.set(false);
          this.customerError.set(this.describeError(error));
        },
      });
  }

  chooseCustomer(customer: OrderCustomer) {
    if (!this.canReadCustomers()) return;
    this.selectedCustomer.set(customer);
    this.customerQuery.set('');
    this.customerCandidates.set([]);
    this.customerError.set('');
    this.invalidateAttempt();
  }

  continueAsGuest() {
    this.selectedCustomer.set(null);
    this.customerQuery.set('');
    this.customerCandidates.set([]);
    this.customerError.set('');
    this.invalidateAttempt();
  }

  selectOrder(orderId: string) {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId || !this.canRead()
      || this.correctingLineId()) return;
    if (this.paymentAttemptPending()) {
      this.notice.set('Resuelve el cobro pendiente del pedido antes de abrir otro pedido.');
      return;
    }
    this.counterPaymentPanelOpen.set(false);
    this.dismissCancellationDialog();
    this.dismissDeliveryCorrectionDialog();
    this.orderError.set('');
    this.orderRefreshAvailable.set(false);
    this.cancellationResult.set(null);
    this.cancellationPaymentSummary.set(null);
    this.cancellationBillSummaries.set([]);
    this.deliveryCorrectionResult.set(null);
    this.submissionResult.set(null);
    this.api.detail(organizationId, restaurantId, branchId, orderId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (order) => this.selectedOrder.set(order),
        error: (error: unknown) => this.orderError.set(this.describeError(error)),
      });
  }

  toggleCounterPaymentPanel(): void {
    if (this.paymentAttemptPending()) return;
    this.counterPaymentPanelOpen.update((open) => !open);
  }

  onCounterPaymentAttemptPendingChange(pending: boolean): void {
    this.paymentAttemptPending.set(pending);
    if (pending) this.counterPaymentPanelOpen.set(true);
  }

  onCounterOrderUpdated(order: Order): void {
    if (this.selectedOrder()?.orderId !== order.orderId) return;
    this.selectedOrder.set(order);
    this.orders.update((items) => items.map((item) =>
      item.orderId === order.orderId ? { ...item, ...order, lines: item.lines } : item));
  }

  canSubmitOrder(order: Order): boolean {
    return this.canSubmit()
      && (order.status === 'Open' || order.status === 'Submitted')
      && (order.lines?.some((line) => line.status === 'Open') ?? false);
  }

  submitOrder(order: Order) {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!this.canSubmit() || !organizationId || !restaurantId || !branchId
      || !this.canSubmitOrder(order) || this.submitting()) return;

    if (this.pendingSubmission?.orderId !== order.orderId) {
      this.pendingSubmission = { orderId: order.orderId, idempotencyKey: crypto.randomUUID() };
    }
    const pending = this.pendingSubmission;
    this.submitting.set(true);
    this.orderError.set('');
    this.notice.set('');
    this.api.submitToKitchen(
      organizationId, restaurantId, branchId, order.orderId, pending.idempotencyKey,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        this.submitting.set(false);
        this.pendingSubmission = null;
        this.submissionResult.set(result);
        const submittedLineIds = new Set(result.tickets.flatMap((ticket) =>
          ticket.lines.map((line) => line.orderLineId)));
        this.selectedOrder.update((current) => current?.orderId !== order.orderId ? current : ({
          ...current,
          status: 'Submitted',
          lines: current.lines?.map((line) => submittedLineIds.has(line.orderLineId)
            ? { ...line, status: 'Queued' }
            : line),
        }));
        this.notice.set(`Pedido enviado a cocina en la ronda ${result.roundNumber}.`);
        if (this.canRead()) {
          this.loadOrders(true);
          this.api.detail(organizationId, restaurantId, branchId, order.orderId)
            .pipe(takeUntilDestroyed(this.destroyRef))
            .subscribe({
              next: (updated) => this.selectedOrder.set(updated),
              error: () => this.orderError.set(
                'El pedido se enviÃ³ a cocina, pero no se pudo actualizar su detalle. Recarga el pedido.',
              ),
            });
        }
      },
      error: (error: unknown) => {
        this.submitting.set(false);
        if (error instanceof HttpErrorResponse && error.status > 0 && error.status < 500)
          this.pendingSubmission = null;
        this.orderError.set(this.describeError(error));
      },
    });
  }

  markDelivered(order: Order, line: NonNullable<Order['lines']>[number]) {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    const ticketId = line.kitchenTicketId;
    if (!this.canMarkDelivered() || !this.canRead() || line.status !== 'Ready'
      || !ticketId || !organizationId || !restaurantId || !branchId
      || this.deliveringLineId()) return;

    const version = this.loadVersion;
    this.deliveringLineId.set(line.orderLineId);
    this.orderRefreshAvailable.set(false);
    this.cancellationResult.set(null);
    this.orderError.set('');
    this.notice.set('');
    this.api.deliverLine(
      organizationId, restaurantId, branchId, order.orderId, ticketId, line.orderLineId,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        if (version !== this.loadVersion) return;
        this.selectedOrder.update((current) => current?.orderId !== order.orderId ? current : ({
          ...current,
          lines: current.lines?.map((item) => item.orderLineId === line.orderLineId
            ? { ...item, status: 'Delivered' }
            : item),
        }));
        this.loadOrders(true);
        this.api.detail(organizationId, restaurantId, branchId, order.orderId)
          .pipe(takeUntilDestroyed(this.destroyRef))
          .subscribe({
            next: (updated) => {
              if (version !== this.loadVersion) return;
              this.deliveringLineId.set(null);
              if (this.selectedOrder()?.orderId === order.orderId)
                this.selectedOrder.set(updated);
              this.notice.set('La entrega quedó registrada.');
            },
            error: (error: unknown) => {
              if (version !== this.loadVersion) return;
              this.deliveringLineId.set(null);
              this.orderError.set(
                `La entrega se registró, pero no se pudo actualizar el detalle. ${this.describeError(error)}`,
              );
            },
          });
      },
      error: (error: unknown) => {
        if (version !== this.loadVersion) return;
        this.deliveringLineId.set(null);
        this.orderRefreshAvailable.set(error instanceof HttpErrorResponse && error.status === 409);
        this.orderError.set(this.describeError(error));
      },
    });
  }

  canCorrectDelivery(order: Order, line: OrderLine): boolean {
    return this.canRead()
      && this.canCorrectDeliveryError()
      && (order.status === 'Submitted' || order.status === 'Fulfilled')
      && line.status === 'Delivered'
      && !(line.deliveryCorrections ?? []).some(
        (correction) => correction.originalOrderLineId === line.orderLineId,
      );
  }

  openDeliveryCorrectionDialog(order: Order, line: OrderLine) {
    if (!this.canCorrectDelivery(order, line) || this.correctingLineId()) return;
    this.deliveryCorrectionDialogLine.set(line);
    this.actualDeliveredProductId.set('');
    this.actualDeliveredProductVariantId.set('');
    this.replacementProductId.set('');
    this.replacementProductVariantId.set('');
    this.replacementModifierOptionIds.set([]);
    this.replacementNote.set('');
    this.deliveryCorrectionReasonText.set('');
    this.deliveryCorrectionDialogError.set('');
    this.pendingDeliveryCorrectionAttempt = null;
    this.deliveryCorrectionDialog?.nativeElement.showModal();
  }

  changeActualDeliveredProduct(productId: string) {
    this.actualDeliveredProductId.set(productId);
    this.actualDeliveredProductVariantId.set('');
    this.invalidateDeliveryCorrectionAttempt();
  }

  changeReplacementProduct(productId: string) {
    this.replacementProductId.set(productId);
    this.replacementProductVariantId.set('');
    this.replacementModifierOptionIds.set([]);
    this.invalidateDeliveryCorrectionAttempt();
  }

  toggleReplacementOption(optionId: string, checked: boolean) {
    this.replacementModifierOptionIds.update((ids) => checked
      ? [...ids, optionId]
      : ids.filter((id) => id !== optionId));
    this.invalidateDeliveryCorrectionAttempt();
  }

  correctSelectedDelivery(order: Order) {
    if (this.correctingLineId()) return;
    const line = this.deliveryCorrectionDialogLine();
    const error = this.deliveryCorrectionValidationError(order, line);
    if (error) {
      this.deliveryCorrectionDialogError.set(error);
      return;
    }

    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!line || !organizationId || !restaurantId || !branchId) return;

    const payloadWithoutKey = {
      actualDeliveredProductId: this.actualDeliveredProductId(),
      actualDeliveredProductVariantId: this.actualDeliveredProductVariantId() || null,
      replacementProductId: this.replacementProductId(),
      replacementProductVariantId: this.replacementProductVariantId() || null,
      replacementModifierOptionIds: [...this.replacementModifierOptionIds()].sort(),
      replacementNote: this.normalizeText(this.replacementNote()),
      reasonText: this.normalizeText(this.deliveryCorrectionReasonText()),
    };
    const serializedPayload = JSON.stringify(payloadWithoutKey);
    if (this.pendingDeliveryCorrectionAttempt?.serializedPayload !== serializedPayload) {
      this.pendingDeliveryCorrectionAttempt = {
        serializedPayload,
        idempotencyKey: crypto.randomUUID(),
      };
    }
    const payload: DeliveryCorrectionPayload = {
      ...payloadWithoutKey,
      idempotencyKey: this.pendingDeliveryCorrectionAttempt.idempotencyKey,
    };

    const version = this.loadVersion;
    this.correctingLineId.set(line.orderLineId);
    this.deliveryCorrectionDialogError.set('');
    this.orderRefreshAvailable.set(false);
    this.orderError.set('');
    this.notice.set('');
    this.api.correctDelivery(
      organizationId,
      restaurantId,
      branchId,
      order.orderId,
      line.orderLineId,
      payload,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        if (version !== this.loadVersion) return;
        this.correctingLineId.set(null);
        this.pendingDeliveryCorrectionAttempt = null;
        this.deliveryCorrectionResult.set(result);
        this.closeDeliveryCorrectionDialog();
        this.notice.set(
          `Reposición sin cargo confirmada por ${result.quantity}. `
          + `Pedido ${result.orderStatus}; total y pago originales conservados.`,
        );
        if (!this.canSubmit()) {
          this.notice.update((message) =>
            `${message} Un usuario con permiso orders.submit debe enviarla a cocina.`,
          );
        }
        this.loadOrders(true);
        this.api.detail(organizationId, restaurantId, branchId, order.orderId)
          .pipe(takeUntilDestroyed(this.destroyRef))
          .subscribe({
            next: (updated) => {
              if (version !== this.loadVersion) return;
              if (this.selectedOrder()?.orderId === order.orderId)
                this.selectedOrder.set(updated);
            },
            error: (error: unknown) => {
              if (version !== this.loadVersion) return;
              this.orderRefreshAvailable.set(true);
              this.orderError.set(
                `La corrección se confirmó, pero no se pudo actualizar el detalle. ${this.describeError(error)}`,
              );
            },
          });
      },
      error: (error: unknown) => {
        if (version !== this.loadVersion) return;
        this.correctingLineId.set(null);
        const status = error instanceof HttpErrorResponse ? error.status : -1;
        if (status === 409 || status === 0) this.orderRefreshAvailable.set(true);
        this.deliveryCorrectionDialogError.set(this.describeDeliveryCorrectionError(error));
      },
    });
  }

  closeDeliveryCorrectionDialog() {
    if (this.correctingLineId()) return;
    const dialog = this.deliveryCorrectionDialog?.nativeElement;
    if (dialog?.open) dialog.close();
    else this.clearDeliveryCorrectionDialog();
  }

  preventDeliveryCorrectionWhilePending(event: Event) {
    if (this.correctingLineId()) event.preventDefault();
  }

  onDeliveryCorrectionDialogClosed() {
    this.clearDeliveryCorrectionDialog();
  }

  private deliveryCorrectionValidationError(order: Order, line: OrderLine | null): string {
    if (!line || !this.canCorrectDelivery(order, line))
      return 'Esta línea ya no está disponible para corregir. Actualiza el pedido.';
    if (!this.deliveryCorrectionCatalog())
      return 'No se pudo cargar el catálogo de reposición. Actualízalo e intenta de nuevo.';

    const actualProduct = this.actualDeliveredProduct();
    if (!actualProduct) return 'Selecciona el producto que realmente recibió el cliente.';
    if (actualProduct.variants.length
      && !actualProduct.variants.some((variant) =>
        variant.productVariantId === this.actualDeliveredProductVariantId(),
      )) {
      return 'Selecciona la variante que realmente recibió el cliente.';
    }

    const replacement = this.replacementProduct();
    if (!replacement) return 'Selecciona el producto correcto de reposición.';
    if (replacement.variants.length
      && !replacement.variants.some((variant) =>
        variant.productVariantId === this.replacementProductVariantId(),
      )) {
      return 'Selecciona una variante para la reposición.';
    }

    const availableOptions = replacement.modifierGroups.flatMap((group) => group.options);
    if (this.replacementModifierOptionIds().some((id) =>
      !availableOptions.some((option) => option.modifierOptionId === id),
    )) {
      return 'Una opción de reposición dejó de estar disponible.';
    }
    for (const group of replacement.modifierGroups) {
      const count = group.options.filter((option) =>
        this.replacementModifierOptionIds().includes(option.modifierOptionId),
      ).length;
      if (count < group.minimumSelections || count > group.maximumSelections) {
        return `El grupo «${group.name}» requiere de ${group.minimumSelections} a ${group.maximumSelections} opciones.`;
      }
    }
    if (this.replacementNote().length > 500 || this.deliveryCorrectionReasonText().length > 500)
      return 'Las notas no pueden superar 500 caracteres.';
    return '';
  }

  invalidateDeliveryCorrectionAttempt() {
    this.pendingDeliveryCorrectionAttempt = null;
    this.deliveryCorrectionDialogError.set('');
  }

  private clearDeliveryCorrectionDialog() {
    this.deliveryCorrectionDialogLine.set(null);
    this.actualDeliveredProductId.set('');
    this.actualDeliveredProductVariantId.set('');
    this.replacementProductId.set('');
    this.replacementProductVariantId.set('');
    this.replacementModifierOptionIds.set([]);
    this.replacementNote.set('');
    this.deliveryCorrectionReasonText.set('');
    this.deliveryCorrectionDialogError.set('');
    this.pendingDeliveryCorrectionAttempt = null;
  }

  private dismissDeliveryCorrectionDialog() {
    const dialog = this.deliveryCorrectionDialog?.nativeElement;
    if (dialog?.open) dialog.close();
    this.clearDeliveryCorrectionDialog();
  }

  private describeDeliveryCorrectionError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 0)
        return 'No se pudo confirmar la respuesta. Actualiza el pedido antes de volver a intentar.';
      if (error.status === 401)
        return 'Tu sesión terminó. Inicia sesión nuevamente antes de corregir la entrega.';
      if (error.status === 403)
        return 'No tienes permiso para leer o corregir pedidos en esta sucursal.';
      if (error.status === 404)
        return 'El pedido, la línea o un producto ya no está disponible en esta sucursal.';
      if (error.status === 409)
        return this.apiError(error)
          || 'El pedido o el inventario cambió. Actualiza el pedido antes de volver a intentar.';
      if (error.status === 400)
        return this.apiError(error) || 'Revisa el producto, la variante y las opciones de reposición.';
    }
    return 'No se pudo registrar la corrección. Revisa la conexión y vuelve a intentar.';
  }

  canCancelLine(order: Order, line: OrderLine): boolean {
    return this.canCancelUnservedLines()
      && (order.status === 'Open' || order.status === 'Submitted')
      && ['Open', 'Queued', 'Preparing', 'Ready'].includes(line.status);
  }

  shouldExplainPaidCancellation(order: Order, line: OrderLine): boolean {
    return this.canCancelUnservedLines()
      && order.paymentStatus !== 'Unpaid'
      && (order.status === 'Open' || order.status === 'Submitted')
      && ['Open', 'Queued', 'Preparing', 'Ready'].includes(line.status);
  }

  openCancellationDialog(order: Order, line: OrderLine) {
    if (!this.canCancelLine(order, line) || this.cancellingLineId()) return;
    this.cancellationDialogLine.set(line);
    this.cancellationReasonCode.set('');
    this.cancellationReasonText.set('');
    this.cancellationDialogError.set('');
    this.cancelLineDialog?.nativeElement.showModal();
  }

  setCancellationReasonCode(value: string) {
    const reason = cancellationReasons.find((item) => item.code === value);
    this.cancellationReasonCode.set(reason?.code ?? '');
  }

  closeCancellationDialog() {
    if (this.cancellingLineId()) return;
    const dialog = this.cancelLineDialog?.nativeElement;
    if (dialog?.open) dialog.close();
    else this.clearCancellationDialog();
  }

  preventCancellationWhilePending(event: Event) {
    if (this.cancellingLineId()) event.preventDefault();
  }

  cancelSelectedLine(order: Order) {
    const line = this.cancellationDialogLine();
    const reasonCode = this.cancellationReasonCode();
    const reasonText = this.cancellationReasonText().trim();
    if (!line || !this.canCancelLine(order, line) || this.cancellingLineId()) return;
    if (!reasonCode) {
      this.cancellationDialogError.set('Selecciona una categoría de cancelación.');
      return;
    }
    if (reasonText.length > 500) {
      this.cancellationDialogError.set('El motivo no puede superar 500 caracteres.');
      return;
    }
    if (reasonCode === 'OTHER' && !reasonText) {
      this.cancellationDialogError.set('Describe el motivo cuando seleccionas «Otro motivo».');
      return;
    }

    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId) return;

    const version = this.loadVersion;
    this.cancellingLineId.set(line.orderLineId);
    this.cancellationDialogError.set('');
    this.cancellationResult.set(null);
    this.cancellationPaymentSummary.set(null);
    this.cancellationBillSummaries.set([]);
    this.orderRefreshAvailable.set(false);
    this.orderError.set('');
    this.notice.set('');
    const startCancellation = (billReferences: DineInBillReference[] | null) => {
      this.api.cancelUnservedLine(
        organizationId,
        restaurantId,
        branchId,
        order.orderId,
        line.orderLineId,
        reasonCode,
        reasonText || null,
      ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        if (version !== this.loadVersion) return;
        this.cancellingLineId.set(null);
        this.cancellationResult.set(result);
        this.closeCancellationDialog();
        this.notice.set('La cancelación fue confirmada por el servidor.');
        this.loadOrders(true);
        this.paymentPanelRefreshVersion.update((current) => current + 1);
        this.refreshAfterCancellation(
          organizationId,
          restaurantId,
          branchId,
          order,
          result,
          billReferences,
          version,
        );
      },
      error: (error: unknown) => {
        if (version !== this.loadVersion) return;
        this.cancellingLineId.set(null);
        const status = error instanceof HttpErrorResponse ? error.status : -1;
        if (status === 409 || status === 0) {
          this.closeCancellationDialog();
          this.orderRefreshAvailable.set(true);
          this.orderError.set(status === 0
            ? 'No se pudo confirmar la respuesta. Actualiza el pedido antes de volver a intentar.'
            : this.describeError(error));
        } else if (status === 401 || status === 403 || status === 404) {
          this.closeCancellationDialog();
          this.orderError.set(status === 403 && order.paymentStatus !== 'Unpaid'
            ? 'La API rechazó la cancelación del pedido pagado. Si la línea tiene pagos Card o '
              + 'BankTransfer, se requiere orders.correct_paid_non_cash; no se registró un '
              + 'reembolso ni se modificó el pago.'
            : this.describeError(error));
        } else {
          this.cancellationDialogError.set(this.describeError(error));
        }
      },
      });
    };

    if (order.channel === 'DineIn' && order.tableSessionId) {
      this.tablesApi.branchContext(organizationId, restaurantId, branchId)
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe({
          next: (context) => {
            if (version !== this.loadVersion) return;
            const references = context.tables.flatMap((table) => {
              const session = table.activeSession;
              if (!session || session.tableSessionId !== order.tableSessionId) return [];
              return session.openBills
                .filter((bill) => bill.lines.some((billLine) =>
                  billLine.orderId === order.orderId
                  && billLine.orderLineId === line.orderLineId,
                ))
                .map((bill) => ({
                  tableSessionId: session.tableSessionId,
                  tableBillId: bill.tableBillId,
                }));
            });
            startCancellation(references);
          },
          error: () => {
            if (version === this.loadVersion) startCancellation(null);
          },
        });
    } else {
      startCancellation([]);
    }
  }

  private refreshAfterCancellation(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    order: Order,
    result: CancelOrderLineResponse,
    billReferences: DineInBillReference[] | null,
    version: number,
  ): void {
    this.api.detail(organizationId, restaurantId, branchId, order.orderId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          if (version !== this.loadVersion) return;
          if (this.selectedOrder()?.orderId === order.orderId)
            this.selectedOrder.set(updated);
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.orderError.set(
            `La API confirmó línea ${result.lineStatus} y pedido ${result.orderStatus}, `
            + `pero no se pudo actualizar el detalle. ${this.describeError(error)}`,
          );
        },
      });

    this.api.paymentSummary(organizationId, restaurantId, branchId, order.orderId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (summary) => {
          if (version === this.loadVersion) this.cancellationPaymentSummary.set(summary);
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.orderError.set(
            `La cancelación fue confirmada, pero no se pudo actualizar el resumen de pagos. `
            + this.describeError(error),
          );
        },
      });

    if (order.channel !== 'DineIn') return;
    if (billReferences === null) {
      this.orderError.set(
        'La cancelación fue confirmada, pero no se pudo identificar la cuenta DineIn para '
        + 'refrescarla. Verifica tables.read y vuelve a consultar Mesas.',
      );
      return;
    }
    if (billReferences.length === 0) {
      this.orderError.set(
        'La cancelación fue confirmada, pero no se encontró una cuenta abierta con esta línea. '
        + 'Vuelve a consultar Mesas para verificar la asignación.',
      );
      return;
    }

    this.tablesApi.branchContext(organizationId, restaurantId, branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (context) => {
          if (version !== this.loadVersion) return;
          this.tablesContext.set(context);
          forkJoin(billReferences.map((reference) =>
            this.tablesApi.tableBillPaymentSummary(
              organizationId,
              restaurantId,
              branchId,
              reference.tableSessionId,
              reference.tableBillId,
            ),
          )).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
            next: (summaries) => {
              if (version === this.loadVersion) this.cancellationBillSummaries.set(summaries);
            },
            error: (error: unknown) => {
              if (version !== this.loadVersion) return;
              this.orderError.set(
                `La cancelación fue confirmada, pero no se pudo actualizar el resumen de la `
                + `cuenta DineIn. ${this.describeTablesError(error)}`,
              );
            },
          });
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          this.orderError.set(
            `La cancelación fue confirmada, pero no se pudo actualizar el contexto de Mesas. `
            + this.describeTablesError(error),
          );
        },
      });
  }

  onCancellationDialogClosed() {
    this.clearCancellationDialog();
  }

  refreshSelectedOrder() {
    const orderId = this.selectedOrder()?.orderId;
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!orderId || !organizationId || !restaurantId || !branchId || !this.canRead()) return;
    const version = this.loadVersion;
    this.orderRefreshAvailable.set(false);
    this.orderError.set('');
    this.cancellationResult.set(null);
    this.api.detail(organizationId, restaurantId, branchId, orderId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (order) => {
          if (version !== this.loadVersion) return;
          this.selectedOrder.set(order);
          this.loadOrders(true);
          const correctionLine = this.deliveryCorrectionDialogLine();
          if (correctionLine) {
            const refreshedLine = order.lines?.find(
              (line) => line.orderLineId === correctionLine.orderLineId,
            );
            if (!refreshedLine || !this.canCorrectDelivery(order, refreshedLine))
              this.closeDeliveryCorrectionDialog();
            else {
              this.deliveryCorrectionDialogLine.set(refreshedLine);
              this.deliveryCorrectionDialogError.set('');
            }
          }
        },
        error: (error: unknown) => {
          if (version !== this.loadVersion) return;
          const message = this.describeError(error);
          this.orderRefreshAvailable.set(true);
          this.orderError.set(message);
          if (this.deliveryCorrectionDialogLine()) {
            this.deliveryCorrectionDialogError.set(`No se pudo actualizar el pedido. ${message}`);
          }
        },
      });
  }

  changeProduct(productId: string) {
    this.productId.set(productId);
    this.variantId.set('');
    this.selectedOptionIds.set([]);
    this.invalidateAttempt();
  }

  toggleOption(optionId: string, checked: boolean) {
    this.selectedOptionIds.update((ids) => checked
      ? [...ids, optionId]
      : ids.filter((id) => id !== optionId));
    this.invalidateAttempt();
  }

  addOrUpdateLine() {
    const product = this.selectedProduct();
    if (!product) {
      this.notice.set('Selecciona un producto publicado para venta.');
      return;
    }
    if (!Number.isInteger(this.quantity()) || this.quantity() < 1 || this.quantity() > 999) {
      this.notice.set('La cantidad debe ser un número entero entre 1 y 999.');
      return;
    }
    const variant = product.variants.find((item) => item.productVariantId === this.variantId());
    if (product.variants.length && !variant) {
      this.notice.set('Selecciona una variante disponible.');
      return;
    }

    for (const group of product.modifierGroups) {
      const count = group.options.filter((option) =>
        this.selectedOptionIds().includes(option.modifierOptionId),
      ).length;
      if (count < group.minimumSelections || count > group.maximumSelections) {
        this.notice.set(
          `El grupo «${group.name}» requiere de ${group.minimumSelections} a ${group.maximumSelections} opciones.`,
        );
        return;
      }
    }
    const availableOptions = product.modifierGroups.flatMap((group) => group.options);
    if (this.selectedOptionIds().some((id) =>
      !availableOptions.some((option) => option.modifierOptionId === id),
    )) {
      this.notice.set('Una opción seleccionada dejó de estar disponible.');
      return;
    }

    const line: DraftLine = {
      draftId: this.editingDraftId() ?? crypto.randomUUID(),
      productId: product.productId,
      productVariantId: variant?.productVariantId ?? null,
      quantity: this.quantity(),
      note: this.normalizeText(this.lineNote()),
      modifierOptionIds: [...this.selectedOptionIds()].sort(),
      productName: product.name,
      variantName: variant?.name ?? null,
      optionNames: availableOptions
        .filter((option) => this.selectedOptionIds().includes(option.modifierOptionId))
        .map((option) => option.name),
    };
    this.draftLines.update((lines) => this.editingDraftId()
      ? lines.map((item) => item.draftId === line.draftId ? line : item)
      : [...lines, line]);
    this.resetLineEditor();
    this.notice.set('');
    this.invalidateAttempt();
  }

  editLine(line: DraftLine) {
    this.editingDraftId.set(line.draftId);
    this.productId.set(line.productId);
    this.variantId.set(line.productVariantId ?? '');
    this.quantity.set(line.quantity);
    this.lineNote.set(line.note ?? '');
    this.selectedOptionIds.set([...line.modifierOptionIds]);
    this.notice.set('');
    this.invalidateAttempt();
  }

  removeLine(draftId: string) {
    this.draftLines.update((lines) => lines.filter((line) => line.draftId !== draftId));
    if (this.editingDraftId() === draftId) this.resetLineEditor();
    this.invalidateAttempt();
  }

  sendOrder() {
    const branch = this.selectedBranch();
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!branch?.canCreate || !organizationId || !restaurantId || !branchId) return;
    if (!this.draftLines().length) {
      this.notice.set('Agrega al menos una línea al pedido.');
      return;
    }
    if (this.creating()) return;
    const tableSession = this.orderChannel() === 'DineIn'
      ? this.selectedTableSession()
      : undefined;
    if (this.orderChannel() === 'DineIn' && (!this.canReadTables() || !tableSession)) {
      this.notice.set(
        'Selecciona una sesión activa de una sucursal con permiso de lectura de mesas antes de crear el pedido.',
      );
      return;
    }

    const payloadLines = this.draftLines().map((line) => ({
      productId: line.productId,
      productVariantId: line.productVariantId,
      quantity: line.quantity,
      note: line.note,
      modifierOptionIds: [...line.modifierOptionIds],
    }));
    const commonPayload = {
      customerId: this.selectedCustomer()?.customerId ?? null,
      note: this.normalizeText(this.orderNote()),
      lines: payloadLines,
    };
    const payloadWithoutKey = this.orderChannel() === 'DineIn'
      ? {
          channel: 'DineIn' as const,
          tableSessionId: tableSession!.tableSessionId,
          ...commonPayload,
        }
      : {
          channel: 'Counter' as const,
          ...commonPayload,
        };
    const serializedPayload = JSON.stringify(payloadWithoutKey);
    if (this.pendingAttempt?.serializedPayload !== serializedPayload) {
      this.pendingAttempt = {
        serializedPayload,
        idempotencyKey: crypto.randomUUID(),
      };
    }
    const payload: CreateOrderPayload = {
      ...payloadWithoutKey,
      idempotencyKey: this.pendingAttempt.idempotencyKey,
    };

    this.creating.set(true);
    this.notice.set('');
    this.orderError.set('');
    this.api.create(organizationId, restaurantId, branchId, payload)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (order) => {
          this.creating.set(false);
          this.pendingAttempt = null;
          this.selectedOrder.set(order);
          const tableSessionLabel = this.selectedTableSession();
          this.notice.set(order.channel === 'DineIn'
            ? `Pedido #${order.orderNumber} creado para la sesión ${order.tableSessionId}`
              + (tableSessionLabel
                ? ` · Mesa ${tableSessionLabel.tableCode} ${tableSessionLabel.tableName}.`
                : '.')
            : `Pedido #${order.orderNumber} creado.`);
          this.continueAsGuest();
          this.draftLines.set([]);
          this.orderNote.set('');
          this.resetLineEditor();
          if (branch.canRead) this.loadOrders(true);
          if (order.channel === 'DineIn')
            this.loadTablesContext(
              organizationId, restaurantId, branchId, this.loadVersion, true,
            );
        },
        error: (error: unknown) => {
          this.creating.set(false);
          if (
            this.orderChannel() === 'DineIn'
            && error instanceof HttpErrorResponse
            && (error.status === 404 || error.status === 409)
          ) {
            this.selectedTableSessionId.set('');
            this.invalidateAttempt();
            this.orderError.set(error.status === 409
              ? 'La sesión cambió o dejó de estar activa. Se actualizaron las sesiones; selecciona una y vuelve a crear el pedido.'
              : 'La sesión seleccionada ya no está disponible. Se actualizaron las sesiones; selecciona otra.');
            this.loadTablesContext(
              organizationId, restaurantId, branchId, this.loadVersion,
            );
            return;
          }
          this.orderError.set(this.describeError(error));
        },
      });
  }

  productAmount(productId: string): string | null {
    const product = this.products().find((item) => item.productId === productId);
    if (!product) return null;
    const variant = product.variants.find((item) => item.productVariantId === this.variantId());
    return variant?.amount ?? product.baseAmount;
  }

  selectedOptionNames(line: DraftLine): string {
    return line.optionNames.join(', ');
  }

  private resetOrganizationState() {
    this.loadVersion++;
    this.clearTablesContext();
    this.loadingContext.set(false);
    this.loadingSale.set(false);
    this.loadingOrders.set(false);
    this.loadingDeliveryCorrectionCatalog.set(false);
    this.submitting.set(false);
    this.deliveringLineId.set(null);
    this.cancellingLineId.set(null);
    this.correctingLineId.set(null);
    this.orderRefreshAvailable.set(false);
    this.cancellationResult.set(null);
    this.cancellationPaymentSummary.set(null);
    this.cancellationBillSummaries.set([]);
    this.deliveryCorrectionResult.set(null);
    this.clearCancellationDialog();
    this.dismissDeliveryCorrectionDialog();
    this.contextError.set('');
    this.saleError.set('');
    this.deliveryCorrectionCatalogError.set('');
    this.orderError.set('');
    this.notice.set('');
    this.restaurants.set([]);
    this.selectedRestaurantId.set('');
    this.selectedBranchId.set('');
    this.orderChannel.set('Counter');
    this.sale.set(null);
    this.deliveryCorrectionCatalog.set(null);
    this.orders.set([]);
    this.selectedOrder.set(null);
    this.submissionResult.set(null);
    this.nextCursor.set(null);
    this.resetCustomerSelection();
    this.resetDraft();
    this.pendingSubmission = null;
  }

  private resetCustomerSelection() {
    this.loadingCustomers.set(false);
    this.customerError.set('');
    this.customerQuery.set('');
    this.customerCandidates.set([]);
    this.selectedCustomer.set(null);
  }

  private resetDraft() {
    this.draftLines.set([]);
    this.orderNote.set('');
    this.resetLineEditor();
    this.pendingAttempt = null;
  }

  private clearCancellationDialog() {
    this.cancellationDialogLine.set(null);
    this.cancellationReasonCode.set('');
    this.cancellationReasonText.set('');
    this.cancellationDialogError.set('');
  }

  private dismissCancellationDialog() {
    const dialog = this.cancelLineDialog?.nativeElement;
    if (dialog?.open) dialog.close();
    this.clearCancellationDialog();
  }

  resetLineEditor() {
    this.editingDraftId.set(null);
    this.productId.set('');
    this.variantId.set('');
    this.quantity.set(1);
    this.lineNote.set('');
    this.selectedOptionIds.set([]);
  }

  invalidateAttempt() {
    this.pendingAttempt = null;
  }

  private normalizeText(value: string): string | null {
    const normalized = value.trim();
    return normalized || null;
  }

  private describeError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 0)
        return 'No hay conexión con el servidor. Reintenta sin modificar el pedido.';
      if (error.status === 401) return 'Tu sesión terminó. Inicia sesión nuevamente.';
      if (error.status === 403) return 'No tienes permiso para esta operación en esta sucursal.';
      if (error.status === 409)
        return this.apiError(error) || 'El pedido entra en conflicto. Revisa la clave y reintenta.';
      if (error.status === 400)
        return this.apiError(error) || 'Revisa los productos, opciones y cantidades del pedido.';
      if (error.status === 404) return 'La sucursal o el catálogo ya no están disponibles.';
    }
    return 'No se pudo completar la operación. Inténtalo nuevamente.';
  }

  private describeTablesError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 0)
        return 'No se pudo conectar para consultar las sesiones. Inténtalo nuevamente.';
      if (error.status === 403)
        return 'Ya no tienes permiso de lectura de mesas en esta sucursal.';
      if (error.status === 404)
        return 'La sucursal ya no está disponible. Selecciona otra sucursal.';
      return this.apiError(error) || 'No se pudieron cargar las sesiones de mesa.';
    }
    return 'No se pudieron cargar las sesiones de mesa.';
  }

  private apiError(error: HttpErrorResponse): string {
    if (typeof error.error?.error === 'string') return error.error.error;
    if (typeof error.error === 'string') {
      try {
        const parsed: unknown = JSON.parse(error.error);
        if (typeof parsed === 'object' && parsed !== null && 'error' in parsed
          && typeof parsed.error === 'string') return parsed.error;
      } catch {
        return '';
      }
    }
    return '';
  }
}
