import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { KitchenBoardComponent } from './kitchen-board.component';

const api = `${environment.apiBaseUrl}/api`;
const contextUrl = `${api}/organizations/org/kitchen/tickets-context`;
const ticketsUrl = `${api}/organizations/org/restaurants/restaurant/branches/branch/kitchen/tickets`;

const queue = {
  stations: [
    {
      stationId: 'station',
      code: 'HOT',
      name: 'Caliente',
      tickets: [
        {
          kitchenTicketId: 'ticket',
          kitchenRoundId: 'round',
          roundNumber: 2,
          orderId: 'order',
          orderNumber: 42,
          status: 'PartiallyDelivered',
          lines: [
            {
              orderLineId: 'queued-line',
              productName: 'Sopa',
              variantName: 'Grande',
              quantity: 2,
              status: 'Queued',
            },
            {
              orderLineId: 'preparing-line',
              productName: 'Agua',
              variantName: null,
              quantity: 1,
              status: 'Preparing',
            },
            {
              orderLineId: 'ready-line',
              productName: 'Postre',
              variantName: null,
              quantity: 1,
              status: 'Ready',
            },
          ],
        },
      ],
    },
    {
      stationId: 'station-2',
      code: 'COLD',
      name: 'Fría',
      tickets: [
        {
          kitchenTicketId: 'ticket-2',
          kitchenRoundId: 'round-2',
          roundNumber: 1,
          orderId: 'order-2',
          orderNumber: 41,
          status: 'Queued',
          lines: [{
            orderLineId: 'cold-line',
            productName: 'Ensalada',
            variantName: null,
            quantity: 3,
            status: 'Queued',
          }],
        },
      ],
    },
  ],
};

describe('Tablero KDS', () => {
  let fixture: ComponentFixture<KitchenBoardComponent>;
  let http: HttpTestingController;
  let host: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(SessionService).selectedOrganizationId.set('org');
    fixture = TestBed.createComponent(KitchenBoardComponent);
    host = fixture.nativeElement;
  });

  afterEach(() => http.verify());

  function load(canStart: boolean, canMarkReady: boolean, response = queue) {
    fixture.detectChanges();
    http.expectOne(contextUrl).flush([{
      restaurantId: 'restaurant',
      name: 'Centro',
      branches: [{ branchId: 'branch', name: 'Norte', canStart, canMarkReady }],
    }]);
    fixture.detectChanges();
    http.expectOne(ticketsUrl).flush(response);
    fixture.detectChanges();
  }

  function click(label: string) {
    const button = Array.from(host.querySelectorAll('button')).find(
      (item) => item.textContent?.trim() === label,
    );
    expect(button, label).toBeDefined();
    button!.click();
    fixture.detectChanges();
  }

  it('renders multiple stations, rounds and partial line states without customer data', () => {
    load(true, true);
    expect(host.textContent).toContain('Caliente');
    expect(host.textContent).toContain('Fría');
    expect(host.textContent).toContain('Pedido #42 · Ronda 2');
    expect(host.textContent).toContain('Entrega parcial');
    expect(host.textContent).toContain('En preparación');
    expect(host.textContent).toContain('Lista');
    expect(host.textContent).not.toContain('customer');
    expect(host.textContent).not.toContain('@');
  });

  it('shows only permitted actions for the current line state and refreshes after success', () => {
    load(true, false);
    expect(host.textContent).toContain('Iniciar preparación');
    expect(host.textContent).not.toContain('Marcar lista');

    click('Iniciar preparación');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    const start = http.expectOne({
      method: 'POST',
      url: `${ticketsUrl.replace('/tickets', '')}/orders/order/tickets/ticket/lines/queued-line/start`,
    });
    expect(start.request.headers.get('X-XSRF-TOKEN')).toBe('test-token');
    start.flush(null);
    const refreshed = structuredClone(queue);
    refreshed.stations[0].tickets[0].lines[0].status = 'Preparing';
    refreshed.stations[0].tickets[0].status = 'PartiallyReady';
    http.expectOne(ticketsUrl).flush(refreshed);
    fixture.detectChanges();
    expect(host.textContent).toContain('La preparación comenzó.');
    const soupLine = Array.from(host.querySelectorAll('li')).find((line) =>
      line.textContent?.includes('Sopa'));
    expect(soupLine?.querySelector('button')).toBeNull();
    expect(host.textContent).not.toContain('Marcar lista');
  });

  it('shows Marcar lista only when allowed for Preparing lines', () => {
    load(false, true);
    expect(host.textContent).not.toContain('Iniciar preparación');
    expect(host.textContent).toContain('Marcar lista');
    const readyLine = host.querySelector('li strong');
    expect(readyLine?.textContent).toBe('Sopa');
    expect(host.textContent).not.toContain('Marcar entregada');
  });

  it('preserves the branch and offers a queue refresh after 409', () => {
    load(true, false);
    click('Iniciar preparación');
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'test-token' });
    http.expectOne({ method: 'POST' }).flush(
      { error: 'La línea ya cambió.' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('La línea ya cambió.');
    expect(host.textContent).toContain('Actualizar cola');
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');

    click('Actualizar cola');
    http.expectOne(ticketsUrl).flush(queue);
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');
  });

  it('explains authorization, missing-resource and network failures without dropping the branch', () => {
    load(true, false);
    click('Actualizar cola');
    http.expectOne(ticketsUrl).flush(
      { error: 'Sin autorización.' },
      { status: 403, statusText: 'Forbidden' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('No tienes permiso para consultar o actualizar esta cola.');
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');

    click('Reintentar');
    http.expectOne(ticketsUrl).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(host.textContent).toContain('No hay conexión con el servidor.');
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');

    click('Reintentar');
    http.expectOne(ticketsUrl).flush(
      { error: 'Sesión terminada.' },
      { status: 401, statusText: 'Unauthorized' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('Tu sesión terminó. Inicia sesión nuevamente.');

    click('Reintentar');
    http.expectOne(ticketsUrl).flush(
      { error: 'Sucursal no encontrada.' },
      { status: 404, statusText: 'Not Found' },
    );
    fixture.detectChanges();
    expect(host.textContent).toContain('La sucursal o el recurso ya no está disponible.');
    expect(fixture.componentInstance.selectedBranchId()).toBe('branch');
  });
});
