import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { cop } from '../catalog/catalog-api.service';
import { Order } from '../orders/orders-api.service';
import { TableBillPaymentPanelComponent } from './table-bill-payment-panel.component';
import {
  DiningTable,
  TableBill,
  TableBillAssignmentInput,
  TableBillLine,
  TableBillPaymentSummary,
  TablesApiService,
  TablesBranch,
  TablesContext,
  TableSession,
} from './tables-api.service';

type BillAction = { kind: 'split' | 'transfer'; billId: string };

@Component({
  imports: [DatePipe, FormsModule, RouterLink, TableBillPaymentPanelComponent],
  selector: 'app-tables-page',
  styleUrl: './tables-page.component.scss',
  templateUrl: './tables-page.component.html',
})
export class TablesPageComponent {
  private readonly session = inject(SessionService);
  private readonly api = inject(TablesApiService);
  private readonly destroyRef = inject(DestroyRef);
  private branchLoadId = 0;
  readonly organizationId = this.session.selectedOrganizationId()!;
  readonly organizationLoading = signal(true);
  readonly branchLoading = signal(false);
  readonly saving = signal(false);
  readonly pendingTablePayments = signal<string[]>([]);
  readonly hasPendingTablePayment = computed(() => this.pendingTablePayments().length > 0);
  readonly error = signal('');
  readonly notice = signal('');
  readonly branches = signal<TablesBranch[]>([]);
  readonly context = signal<TablesContext | null>(null);
  readonly selectedRestaurantId = signal('');
  readonly selectedBranchId = signal('');
  readonly restaurants = computed(() => {
    const seen = new Set<string>();
    return this.branches().filter((branch) => {
      if (seen.has(branch.restaurantId)) return false;
      seen.add(branch.restaurantId);
      return true;
    });
  });
  readonly availableBranches = computed(() =>
    this.branches().filter((branch) => branch.restaurantId === this.selectedRestaurantId()),
  );
  readonly selectedBranch = computed(
    () => this.availableBranches().find((branch) => branch.branchId === this.selectedBranchId()) ?? null,
  );
  readonly tables = computed(() =>
    [...(this.context()?.tables ?? [])].sort((a, b) =>
      a.code.localeCompare(b.code, 'es', { numeric: true, sensitivity: 'base' }),
    ),
  );
  readonly tableEditorOpen = signal(false);
  readonly editingTable = signal<DiningTable | null>(null);
  readonly movingSessionId = signal('');
  readonly billAction = signal<BillAction | null>(null);
  tableCode = '';
  tableName = '';
  tableCapacity = 2;
  moveDestinationId = '';
  selectedOrderLineId = '';
  selectedQuantity = 1;
  destinationBillId = '';

  constructor() {
    this.loadOrganizationContext();
  }

  loadOrganizationContext(): void {
    if (this.hasPendingTablePayment()) {
      this.notice.set('Resuelve el cobro pendiente antes de volver a cargar el contexto.');
      return;
    }
    this.organizationLoading.set(true);
    this.error.set('');
    this.api
      .organizationContext(this.organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (branches) => {
          this.branches.set(branches);
          const first = branches[0];
          this.organizationLoading.set(false);
          if (!first) {
            this.context.set(null);
            this.selectedRestaurantId.set('');
            this.selectedBranchId.set('');
            return;
          }
          this.selectedRestaurantId.set(first.restaurantId);
          this.selectedBranchId.set(first.branchId);
          this.loadBranchContext();
        },
        error: (error: unknown) => {
          this.organizationLoading.set(false);
          this.error.set(this.readError(error));
        },
      });
  }

  selectRestaurant(restaurantId: string): void {
    if (this.hasPendingTablePayment()) {
      this.notice.set('Resuelve el cobro pendiente antes de cambiar de restaurante o sucursal.');
      return;
    }
    this.selectedRestaurantId.set(restaurantId);
    const first = this.availableBranches()[0];
    this.selectedBranchId.set(first?.branchId ?? '');
    this.loadBranchContext();
  }

  selectBranch(branchId: string): void {
    if (this.hasPendingTablePayment()) {
      this.notice.set('Resuelve el cobro pendiente antes de cambiar de restaurante o sucursal.');
      return;
    }
    this.selectedBranchId.set(branchId);
    this.loadBranchContext();
  }

  loadBranchContext(): void {
    if (this.hasPendingTablePayment()) {
      this.notice.set('Resuelve el cobro pendiente antes de actualizar la sucursal.');
      return;
    }
    const loadId = ++this.branchLoadId;
    const branch = this.selectedBranch();
    this.context.set(null);
    this.error.set('');
    if (!branch) {
      this.branchLoading.set(false);
      return;
    }

    this.branchLoading.set(true);
    this.api
      .branchContext(this.organizationId, branch.restaurantId, branch.branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (context) => {
          if (loadId !== this.branchLoadId) return;
          this.context.set(context);
          this.branchLoading.set(false);
        },
        error: (error: unknown) => {
          if (loadId !== this.branchLoadId) return;
          this.branchLoading.set(false);
          this.error.set(this.readError(error));
        },
      });
  }

  openTableEditor(table: DiningTable | null = null): void {
    this.editingTable.set(table);
    this.tableCode = table?.code ?? '';
    this.tableName = table?.name ?? '';
    this.tableCapacity = table?.capacity ?? 2;
    this.tableEditorOpen.set(true);
    this.error.set('');
    this.notice.set('');
  }

  closeTableEditor(): void {
    this.tableEditorOpen.set(false);
    this.editingTable.set(null);
  }

  saveTable(): void {
    const branch = this.selectedBranch();
    if (!branch || this.saving()) return;
    const code = this.tableCode.trim();
    const name = this.tableName.trim();
    if (!code || code.length > 40 || !name || name.length > 80 ||
        !Number.isInteger(this.tableCapacity) || this.tableCapacity < 1 || this.tableCapacity > 999) {
      this.error.set('Ingresa código (máx. 40), nombre (máx. 80) y capacidad entre 1 y 999.');
      return;
    }

    const table = this.editingTable();
    const body = table
      ? { code, name, capacity: this.tableCapacity, expectedVersion: table.version }
      : { code, name, capacity: this.tableCapacity };
    const request = table
      ? this.api.updateTable(
          this.organizationId, branch.restaurantId, branch.branchId, table.diningTableId, body,
        )
      : this.api.createTable(
          this.organizationId, branch.restaurantId, branch.branchId, body,
        );
    this.runMutation(request, table ? 'Mesa actualizada.' : 'Mesa creada.', () => this.closeTableEditor());
  }

  changeAvailability(table: DiningTable, action: 'out-of-service' | 'restore-service'): void {
    this.tableMutation(table, action, 'Estado de mesa actualizado.');
  }

  openSession(table: DiningTable): void {
    this.tableMutation(table, 'sessions', 'Sesión abierta.');
  }

  markClean(table: DiningTable): void {
    this.tableMutation(table, 'mark-clean', 'Mesa marcada como disponible.');
  }

  beginMove(session: TableSession): void {
    const destination = this.availableTables()[0];
    this.moveDestinationId = destination?.diningTableId ?? '';
    this.movingSessionId.set(session.tableSessionId);
  }

  availableTables(): DiningTable[] {
    return this.tables().filter((table) => table.status === 'Available');
  }

  cancelMove(): void {
    this.movingSessionId.set('');
    this.moveDestinationId = '';
  }

  moveSession(table: DiningTable, session: TableSession): void {
    const branch = this.selectedBranch();
    const destination = this.tables().find((item) => item.diningTableId === this.moveDestinationId);
    if (!branch || !destination || destination.status !== 'Available' || this.saving()) return;
    this.runMutation(
      this.api.sessionAction(
        this.organizationId, branch.restaurantId, branch.branchId, session.tableSessionId, 'move',
        {
          destinationDiningTableId: destination.diningTableId,
          expectedSessionVersion: session.version,
          expectedSourceTableVersion: table.version,
          expectedDestinationTableVersion: destination.version,
        },
      ),
      'Sesión trasladada.',
      () => this.cancelMove(),
    );
  }

  requestBill(session: TableSession): void {
    this.sessionMutation(session, 'request-bill', 'Cuenta solicitada.');
  }

  closeSession(session: TableSession): void {
    this.sessionMutation(session, 'close', 'Sesión cerrada; la mesa quedó pendiente de limpieza.');
  }

  beginBillAction(kind: 'split' | 'transfer', bill: TableBill): void {
    const line = bill.lines[0];
    this.selectedOrderLineId = line?.orderLineId ?? '';
    this.selectedQuantity = 1;
    const sessionId = this.activeSessionForBill(bill.tableBillId);
    const session = this.tables().find(
      (table) => table.activeSession?.tableSessionId === sessionId,
    )?.activeSession;
    const destination = session?.openBills.find(
      (item) => item.tableBillId !== bill.tableBillId,
    );
    this.destinationBillId = destination?.tableBillId ?? '';
    this.billAction.set({ kind, billId: bill.tableBillId });
  }

  cancelBillAction(): void {
    this.billAction.set(null);
  }

  selectLine(orderLineId: string, bill: TableBill): void {
    this.selectedOrderLineId = orderLineId;
    this.selectedQuantity = 1;
    const line = bill.lines.find((item) => item.orderLineId === orderLineId);
    if (line && this.selectedQuantity > line.quantity) this.selectedQuantity = line.quantity;
  }

  saveBillAction(session: TableSession, bill: TableBill): void {
    const branch = this.selectedBranch();
    const action = this.billAction();
    const line = bill.lines.find((item) => item.orderLineId === this.selectedOrderLineId);
    if (!branch || !action || action.billId !== bill.tableBillId || !line ||
        !Number.isInteger(this.selectedQuantity) ||
        this.selectedQuantity < 1 || this.selectedQuantity > line.quantity || this.saving()) {
      this.error.set('Selecciona una línea y una cantidad válida.');
      return;
    }
    const lines: TableBillAssignmentInput[] = [{
      orderId: line.orderId,
      orderLineId: line.orderLineId,
      quantity: this.selectedQuantity,
      expectedAssignmentVersion: line.version,
    }];
    const transfer = action.kind === 'transfer';
    const destination = this.openBills().find(
      (item) => item.tableBillId === this.destinationBillId && item.tableBillId !== bill.tableBillId,
    );
    if (transfer && !destination) {
      this.error.set('Selecciona otra cuenta abierta como destino.');
      return;
    }
    const body = transfer
      ? { sourceTableBillId: bill.tableBillId, destinationTableBillId: destination!.tableBillId, lines }
      : { sourceTableBillId: bill.tableBillId, lines };
    this.runMutation(
      this.api.sessionAction(
        this.organizationId,
        branch.restaurantId,
        branch.branchId,
        session.tableSessionId,
        transfer ? 'bills/transfer' : 'bills/split',
        body,
      ),
      transfer ? 'Líneas trasladadas a la otra cuenta.' : 'Se creó una cuenta con las líneas seleccionadas.',
      () => this.cancelBillAction(),
    );
  }

  openBills(): TableBill[] {
    const sessionId = this.billAction() ? this.activeSessionForBill(this.billAction()!.billId) : null;
    const session = this.tables().find((table) => table.activeSession?.tableSessionId === sessionId)
      ?.activeSession;
    return session?.openBills ?? [];
  }

  cop(value: string): string {
    return cop(value);
  }

  onTableBillPaymentPendingChange(event: { tableBillId: string; pending: boolean }): void {
    this.pendingTablePayments.update((current) => event.pending
      ? current.includes(event.tableBillId) ? current : [...current, event.tableBillId]
      : current.filter((billId) => billId !== event.tableBillId));
  }

  paymentOperationsLockedFor(tableBillId: string): boolean {
    return this.pendingTablePayments().some((billId) => billId !== tableBillId);
  }

  onTableBillPaymentSummaryUpdated(summary: TableBillPaymentSummary): void {
    this.context.update((current) => {
      if (!current) return current;
      return {
        tables: current.tables.map((table) => {
          const session = table.activeSession;
          if (session?.tableSessionId !== summary.tableSessionId) return table;
          return {
            ...table,
            activeSession: {
              ...session,
              status: summary.sessionStatus,
              openBills: session.openBills.map((bill) => {
                if (bill.tableBillId !== summary.tableBillId) return bill;
                const paymentLines = new Map(summary.lines.map((line) => [
                  `${line.orderId}|${line.orderLineId}`,
                  line,
                ]));
                return {
                  ...bill,
                  status: summary.billStatus,
                  totalAmount: summary.amount,
                  lines: bill.lines.map((line) => {
                    const paymentLine = paymentLines.get(`${line.orderId}|${line.orderLineId}`);
                    return paymentLine ? { ...line, totalAmount: paymentLine.amount } : line;
                  }),
                };
              }),
            },
          };
        }),
      };
    });
  }

  onTableBillOrdersUpdated(orders: Order[]): void {
    if (orders.length === 0) return;
    const updatedById = new Map(orders.map((order) => [order.orderId, order]));
    this.context.update((current) => current ? ({
      tables: current.tables.map((table) => {
        const session = table.activeSession;
        if (!session) return table;
        return {
          ...table,
          activeSession: {
            ...session,
            orders: session.orders.map((order) => {
              const updated = updatedById.get(order.orderId);
              return updated
                ? {
                    ...order,
                    status: updated.status,
                    paymentStatus: updated.paymentStatus,
                    totalAmount: updated.totalAmount,
                  }
                : order;
            }),
          },
        };
      }),
    }) : current);
  }

  lineLabel(line: TableBillLine): string {
    return `${line.productName} · ${line.quantity} · ${this.cop(line.totalAmount)}`;
  }

  selectedLine(bill: TableBill): TableBillLine | undefined {
    return bill.lines.find((line) => line.orderLineId === this.selectedOrderLineId);
  }

  private activeSessionForBill(billId: string): string | null {
    for (const table of this.tables()) {
      if (table.activeSession?.openBills.some((bill) => bill.tableBillId === billId)) {
        return table.activeSession.tableSessionId;
      }
    }
    return null;
  }

  private tableMutation(
    table: DiningTable,
    action: 'out-of-service' | 'restore-service' | 'mark-clean' | 'sessions',
    success: string,
  ): void {
    const branch = this.selectedBranch();
    if (!branch || this.saving()) return;
    this.runMutation(
      this.api.tableAction(
        this.organizationId,
        branch.restaurantId,
        branch.branchId,
        table.diningTableId,
        action,
        { expectedVersion: table.version },
      ),
      success,
    );
  }

  private sessionMutation(
    session: TableSession,
    action: 'request-bill' | 'close',
    success: string,
  ): void {
    const branch = this.selectedBranch();
    if (!branch || this.saving()) return;
    this.runMutation(
      this.api.sessionAction(
        this.organizationId, branch.restaurantId, branch.branchId, session.tableSessionId, action,
        { expectedSessionVersion: session.version },
      ),
      success,
    );
  }

  private runMutation(
    request: Observable<unknown>,
    success: string,
    afterSuccess?: () => void,
  ): void {
    if (this.hasPendingTablePayment()) {
      this.notice.set('Resuelve el cobro pendiente antes de cambiar la sesión o las cuentas.');
      return;
    }
    this.saving.set(true);
    this.error.set('');
    this.notice.set('');
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false);
        afterSuccess?.();
        this.notice.set(success);
        this.loadBranchContext();
      },
      error: (error: unknown) => {
        this.saving.set(false);
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.notice.set('Los datos cambiaron; actualizando…');
          this.loadBranchContext();
          return;
        }
        this.error.set(this.readError(error));
      },
    });
  }

  private readError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      const message =
        typeof error.error?.error === 'string'
          ? error.error.error
          : typeof error.error?.message === 'string'
            ? error.error.message
            : '';
      if (message) return message;
      if (error.status === 0) return 'No se pudo conectar con el servidor. Inténtalo nuevamente.';
      if (error.status === 400) return 'La solicitud no es válida. Revisa los datos e inténtalo nuevamente.';
      if (error.status === 403) return 'No tienes permiso para esta operación.';
      if (error.status === 404) return 'La mesa, sesión o cuenta ya no está disponible.';
      return 'No se pudo completar la operación. Inténtalo nuevamente.';
    }
    return 'No se pudo completar la operación. Inténtalo nuevamente.';
  }
}
