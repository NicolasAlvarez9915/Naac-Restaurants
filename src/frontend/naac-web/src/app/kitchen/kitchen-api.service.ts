import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export interface KitchenBranch {
  branchId: string;
  name: string;
  isActive: boolean;
}

export interface KitchenTicketsBranch {
  branchId: string;
  name: string;
  canStart: boolean;
  canMarkReady: boolean;
}

export interface KitchenTicketsRestaurant {
  restaurantId: string;
  name: string;
  branches: KitchenTicketsBranch[];
}

export interface KitchenTicketLine {
  orderLineId: string;
  productName: string;
  variantName: string | null;
  quantity: number;
  status: 'Queued' | 'Preparing' | 'Ready';
}

export interface KitchenTicket {
  kitchenTicketId: string;
  kitchenRoundId: string;
  roundNumber: number;
  orderId: string;
  orderNumber: number;
  status: string;
  lines: KitchenTicketLine[];
}

export interface KitchenTicketStation {
  stationId: string;
  code: string;
  name: string;
  tickets: KitchenTicket[];
}

export interface KitchenTicketsResponse {
  stations: KitchenTicketStation[];
}

export interface KitchenRestaurant {
  restaurantId: string;
  name: string;
  isActive: boolean;
  branches: KitchenBranch[];
}

export interface KitchenStation {
  stationId: string;
  code: string;
  name: string;
  isActive: boolean;
  isDefault: boolean;
  displayOrder: number;
  version: string;
}

export interface KitchenRoute {
  routeId: string;
  stationId: string;
  productId: string | null;
  categoryId: string | null;
  version: string;
}

export interface KitchenCategory {
  categoryId: string;
  name: string;
  status: 'Active' | 'Inactive';
  displayOrder: number;
}

export interface KitchenProduct {
  productId: string;
  categoryId: string;
  name: string;
  status: 'Active' | 'Inactive';
  displayOrder: number;
}

export interface KitchenRoutingContext {
  stations: KitchenStation[];
  routes: KitchenRoute[];
  categories: KitchenCategory[];
  products: KitchenProduct[];
}

export interface CreateStation {
  code: string;
  name: string;
  displayOrder: number;
  isDefault: boolean;
}

export interface UpdateStation extends CreateStation {
  isActive: boolean;
  expectedVersion: string;
}

export interface RouteTarget {
  stationId: string;
  productId: string | null;
  categoryId: string | null;
}

export interface UpdateRoute extends RouteTarget {
  expectedVersion: string;
}

@Injectable({ providedIn: 'root' })
export class KitchenApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly base = `${environment.apiBaseUrl}/api/organizations`;

  branchContext(organizationId: string) {
    return this.http.get<KitchenRestaurant[]>(
      `${this.base}/${organizationId}/kitchen/context`,
    );
  }

  ticketsContext(organizationId: string) {
    return this.http.get<KitchenTicketsRestaurant[]>(
      `${this.base}/${organizationId}/kitchen/tickets-context`,
    );
  }

  tickets(organizationId: string, restaurantId: string, branchId: string) {
    return this.http.get<KitchenTicketsResponse>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/tickets`,
    );
  }

  startLine(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    ticketId: string,
    orderLineId: string,
  ) {
    return this.write<void>(
      `${this.lineRoot(organizationId, restaurantId, branchId, orderId, ticketId, orderLineId)}/start`,
      'POST',
    );
  }

  markLineReady(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    ticketId: string,
    orderLineId: string,
  ) {
    return this.write<void>(
      `${this.lineRoot(organizationId, restaurantId, branchId, orderId, ticketId, orderLineId)}/ready`,
      'POST',
    );
  }

  routingContext(organizationId: string, restaurantId: string, branchId: string) {
    return this.http.get<KitchenRoutingContext>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/routing-context`,
    );
  }

  createStation(organizationId: string, restaurantId: string, branchId: string, body: CreateStation) {
    return this.write<KitchenStation>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/stations`,
      'POST',
      body,
    );
  }

  updateStation(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    stationId: string,
    body: UpdateStation,
  ) {
    return this.write<KitchenStation>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/stations/${stationId}`,
      'PUT',
      body,
    );
  }

  createRoute(organizationId: string, restaurantId: string, branchId: string, body: RouteTarget) {
    return this.write<KitchenRoute>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/routes`,
      'POST',
      body,
    );
  }

  updateRoute(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    routeId: string,
    body: UpdateRoute,
  ) {
    return this.write<KitchenRoute>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/routes/${routeId}`,
      'PUT',
      body,
    );
  }

  deleteRoute(organizationId: string, restaurantId: string, branchId: string, routeId: string) {
    return this.write<void>(
      `${this.branchRoot(organizationId, restaurantId, branchId)}/routes/${routeId}`,
      'DELETE',
    );
  }

  private branchRoot(organizationId: string, restaurantId: string, branchId: string) {
    return `${this.base}/${organizationId}/restaurants/${restaurantId}/branches/${branchId}/kitchen`;
  }

  private lineRoot(
    organizationId: string,
    restaurantId: string,
    branchId: string,
    orderId: string,
    ticketId: string,
    orderLineId: string,
  ) {
    return `${this.branchRoot(organizationId, restaurantId, branchId)}/orders/${orderId}`
      + `/tickets/${ticketId}/lines/${orderLineId}`;
  }

  private write<T>(url: string, method: 'POST' | 'PUT' | 'DELETE', body?: object) {
    return this.auth.refreshAntiforgeryToken().pipe(
      switchMap(() => {
        if (method === 'POST') return this.http.post<T>(url, body);
        if (method === 'PUT') return this.http.put<T>(url, body);
        return this.http.delete<T>(url);
      }),
    );
  }
}
