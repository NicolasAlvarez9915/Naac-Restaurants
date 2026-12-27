import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { SessionService } from '../auth/session.service';
import {
  KitchenApiService,
  KitchenTicket,
  KitchenTicketLine,
  KitchenTicketsBranch,
  KitchenTicketsRestaurant,
  KitchenTicketsResponse,
} from './kitchen-api.service';

@Component({
  selector: 'app-kitchen-board',
  imports: [MatButtonModule, RouterLink],
  styleUrl: './kitchen-board.component.scss',
  templateUrl: './kitchen-board.component.html',
})
export class KitchenBoardComponent {
  readonly session = inject(SessionService);
  private readonly api = inject(KitchenApiService);
  private readonly destroyRef = inject(DestroyRef);
  private contextRequestId = 0;
  private ticketsRequestId = 0;

  readonly loadingContext = signal(false);
  readonly loadingTickets = signal(false);
  readonly savingLineId = signal<string | null>(null);
  readonly contextError = signal('');
  readonly ticketsError = signal('');
  readonly operationError = signal('');
  readonly notice = signal('');
  readonly conflict = signal(false);
  readonly restaurants = signal<KitchenTicketsRestaurant[]>([]);
  readonly selectedRestaurantId = signal('');
  readonly selectedBranchId = signal('');
  readonly tickets = signal<KitchenTicketsResponse | null>(null);

  readonly restaurant = computed(() =>
    this.restaurants().find((item) => item.restaurantId === this.selectedRestaurantId()),
  );
  readonly branch = computed(() =>
    this.restaurant()?.branches.find((item) => item.branchId === this.selectedBranchId()),
  );
  readonly organizationName = computed(() => {
    const organization = this.session.organizations().find(
      (item) => item.organizationId === this.session.selectedOrganizationId(),
    );
    return organization?.commercialName || organization?.legalName || '';
  });

  constructor() {
    effect(() => {
      const organizationId = this.session.selectedOrganizationId();
      untracked(() => {
        this.resetOrganizationState();
        if (organizationId) this.loadContext(organizationId);
      });
    });
  }

  loadContext(organizationId = this.session.selectedOrganizationId()) {
    if (!organizationId) return;
    const requestId = ++this.contextRequestId;
    const previousRestaurantId = this.selectedRestaurantId();
    const previousBranchId = this.selectedBranchId();
    this.loadingContext.set(true);
    this.contextError.set('');
    this.api.ticketsContext(organizationId).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (restaurants) => {
        if (requestId !== this.contextRequestId
          || this.session.selectedOrganizationId() !== organizationId) return;
        this.loadingContext.set(false);
        this.restaurants.set(restaurants);
        const previousRestaurant = restaurants.find((item) =>
          item.restaurantId === previousRestaurantId
          && item.branches.some((branch) => branch.branchId === previousBranchId));
        const restaurant = previousRestaurant ?? restaurants[0];
        const branch = previousRestaurant
          ? previousRestaurant.branches.find((item) => item.branchId === previousBranchId)
          : restaurant?.branches[0];
        if (restaurant && branch)
          this.selectBranch(restaurant.restaurantId, branch.branchId);
        else {
          this.selectedRestaurantId.set('');
          this.selectedBranchId.set('');
          this.tickets.set(null);
        }
      },
      error: (error: unknown) => {
        if (requestId !== this.contextRequestId) return;
        this.loadingContext.set(false);
        this.contextError.set(this.describeError(error, 'No se pudieron cargar las sucursales autorizadas.'));
      },
    });
  }

  selectRestaurant(restaurantId: string) {
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    const branch = restaurant?.branches[0];
    if (restaurant && branch) this.selectBranch(restaurantId, branch.branchId);
  }

  selectBranch(restaurantId: string, branchId: string) {
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    const branch = restaurant?.branches.find((item) => item.branchId === branchId);
    if (!restaurant || !branch) return;
    this.selectedRestaurantId.set(restaurantId);
    this.selectedBranchId.set(branchId);
    this.tickets.set(null);
    this.ticketsError.set('');
    this.operationError.set('');
    this.notice.set('');
    this.conflict.set(false);
    this.savingLineId.set(null);
    this.refreshTickets();
  }

  refreshTickets(clearSavingLine = false) {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId) return;

    const requestId = ++this.ticketsRequestId;
    this.loadingTickets.set(true);
    this.ticketsError.set('');
    this.operationError.set('');
    this.conflict.set(false);
    this.api.tickets(organizationId, restaurantId, branchId).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (response) => {
        if (requestId !== this.ticketsRequestId || !this.sameScope(organizationId, restaurantId, branchId))
          return;
        this.loadingTickets.set(false);
        if (clearSavingLine) this.savingLineId.set(null);
        this.tickets.set(response);
      },
      error: (error: unknown) => {
        if (requestId !== this.ticketsRequestId) return;
        this.loadingTickets.set(false);
        if (clearSavingLine) this.savingLineId.set(null);
        this.ticketsError.set(this.describeError(error, 'No se pudo actualizar la cola de cocina.'));
        if (error instanceof HttpErrorResponse && error.status === 409)
          this.conflict.set(true);
      },
    });
  }

  startPreparation(ticket: KitchenTicket, line: KitchenTicketLine) {
    if (line.status !== 'Queued' || !this.branch()?.canStart) return;
    this.advanceLine(ticket, line, 'start');
  }

  markReady(ticket: KitchenTicket, line: KitchenTicketLine) {
    if (line.status !== 'Preparing' || !this.branch()?.canMarkReady) return;
    this.advanceLine(ticket, line, 'ready');
  }

  statusLabel(status: string) {
    switch (status) {
      case 'Queued': return 'En cola';
      case 'Preparing': return 'En preparación';
      case 'Ready': return 'Lista';
      case 'Delivered': return 'Entregada';
      case 'PartiallyDelivered': return 'Entrega parcial';
      case 'PartiallyReady': return 'Parcialmente lista';
      default: return status;
    }
  }

  private advanceLine(ticket: KitchenTicket, line: KitchenTicketLine, action: 'start' | 'ready') {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId || this.savingLineId()) return;

    this.savingLineId.set(line.orderLineId);
    this.operationError.set('');
    this.notice.set('');
    this.conflict.set(false);
    const request = action === 'start'
      ? this.api.startLine(
        organizationId, restaurantId, branchId, ticket.orderId, ticket.kitchenTicketId, line.orderLineId,
      )
      : this.api.markLineReady(
        organizationId, restaurantId, branchId, ticket.orderId, ticket.kitchenTicketId, line.orderLineId,
      );
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.notice.set(action === 'start'
          ? 'La preparación comenzó.'
          : 'La línea quedó lista para entregar.');
        this.refreshTickets(true);
      },
      error: (error: unknown) => {
        this.savingLineId.set(null);
        this.operationError.set(this.describeError(error, 'No se pudo actualizar el estado de la línea.'));
        if (error instanceof HttpErrorResponse && error.status === 409)
          this.conflict.set(true);
      },
    });
  }

  private sameScope(organizationId: string, restaurantId: string, branchId: string) {
    return this.session.selectedOrganizationId() === organizationId
      && this.selectedRestaurantId() === restaurantId
      && this.selectedBranchId() === branchId;
  }

  private resetOrganizationState() {
    this.contextRequestId++;
    this.ticketsRequestId++;
    this.loadingContext.set(false);
    this.loadingTickets.set(false);
    this.savingLineId.set(null);
    this.contextError.set('');
    this.ticketsError.set('');
    this.operationError.set('');
    this.notice.set('');
    this.conflict.set(false);
    this.restaurants.set([]);
    this.selectedRestaurantId.set('');
    this.selectedBranchId.set('');
    this.tickets.set(null);
  }

  private describeError(error: unknown, fallback: string) {
    if (!(error instanceof HttpErrorResponse)) return fallback;
    if (error.status === 0)
      return 'No hay conexión con el servidor. Revisa la red e inténtalo nuevamente.';
    if (error.status === 401) return 'Tu sesión terminó. Inicia sesión nuevamente.';
    if (error.status === 403) return 'No tienes permiso para consultar o actualizar esta cola.';
    if (error.status === 404) return 'La sucursal o el recurso ya no está disponible.';
    if (error.status === 409)
      return this.apiMessage(error) || 'La cola cambió. Actualízala para consultar el estado vigente.';
    return fallback;
  }

  private apiMessage(error: HttpErrorResponse) {
    if (typeof error.error === 'object' && error.error !== null
      && 'error' in error.error && typeof error.error.error === 'string')
      return error.error.error;
    return '';
  }
}
