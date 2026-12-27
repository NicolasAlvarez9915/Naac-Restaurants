import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { SessionService } from '../auth/session.service';
import {
  CreateStation,
  KitchenApiService,
  KitchenBranch,
  KitchenCategory,
  KitchenProduct,
  KitchenRestaurant,
  KitchenRoute,
  KitchenRoutingContext,
  KitchenStation,
  RouteTarget,
  UpdateRoute,
  UpdateStation,
} from './kitchen-api.service';

type RouteKind = 'Product' | 'Category';
type Conflict = { kind: 'station' | 'route'; id: string | null };

@Component({
  selector: 'app-kitchen-routing-page',
  imports: [MatButtonModule, RouterLink],
  styleUrls: ['./kitchen-routing-page.component.scss'],
  templateUrl: './kitchen-routing-page.component.html',
})
export class KitchenRoutingPageComponent {
  readonly session = inject(SessionService);
  private readonly api = inject(KitchenApiService);
  private readonly destroyRef = inject(DestroyRef);
  private branchLoadId = 0;
  private routingLoadId = 0;

  readonly loadingBranches = signal(false);
  readonly loadingRouting = signal(false);
  readonly saving = signal(false);
  readonly branchError = signal('');
  readonly routingError = signal('');
  readonly operationError = signal('');
  readonly notice = signal('');
  readonly restaurants = signal<KitchenRestaurant[]>([]);
  readonly selectedRestaurantId = signal('');
  readonly selectedBranchId = signal('');
  readonly routing = signal<KitchenRoutingContext | null>(null);
  readonly conflict = signal<Conflict | null>(null);
  readonly editingStationId = signal<string | null>(null);
  readonly editingRouteId = signal<string | null>(null);
  readonly routeKind = signal<RouteKind>('Product');
  readonly routeTargetId = signal('');

  readonly newStation = signal<CreateStation>({
    code: '',
    name: '',
    displayOrder: 0,
    isDefault: false,
  });
  readonly stationEdit = signal<UpdateStation | null>(null);
  readonly routeDraft = signal<RouteTarget>({ stationId: '', productId: null, categoryId: null });
  readonly routeExpectedVersion = signal('');

  readonly restaurant = computed(() =>
    this.restaurants().find((item) => item.restaurantId === this.selectedRestaurantId()),
  );
  readonly selectedBranch = computed(() =>
    this.restaurant()?.branches.find((item) => item.branchId === this.selectedBranchId()),
  );
  readonly canConfigureBranch = computed(
    () => !!this.restaurant()?.isActive && !!this.selectedBranch()?.isActive,
  );
  readonly stations = computed(() => this.routing()?.stations ?? []);
  readonly activeStations = computed(() => this.stations().filter((station) => station.isActive));
  readonly routes = computed(() => this.routing()?.routes ?? []);
  readonly categories = computed(() => this.routing()?.categories ?? []);
  readonly products = computed(() => this.routing()?.products ?? []);
  readonly organizationName = computed(() => {
    const organization = this.session.organizations().find(
      (item) => item.organizationId === this.session.selectedOrganizationId(),
    );
    return organization?.commercialName || organization?.legalName || '';
  });
  readonly hasUnsavedDraft = computed(() => {
    const station = this.newStation();
    const route = this.routeDraft();
    return !!this.editingStationId()
      || !!this.editingRouteId()
      || !!station.code.trim()
      || !!station.name.trim()
      || station.displayOrder !== 0
      || station.isDefault
      || !!route.stationId
      || this.routeKind() !== 'Product'
      || !!this.routeTargetId();
  });

  constructor() {
    effect(() => {
      const organizationId = this.session.selectedOrganizationId();
      this.resetOrganizationState();
      if (organizationId) this.loadBranchContext(organizationId);
    });
  }

  loadBranchContext(organizationId = this.session.selectedOrganizationId()) {
    if (!organizationId) return;
    const requestId = ++this.branchLoadId;
    this.loadingBranches.set(true);
    this.branchError.set('');
    this.api.branchContext(organizationId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (restaurants) => {
        if (requestId !== this.branchLoadId
          || this.session.selectedOrganizationId() !== organizationId) return;
        this.loadingBranches.set(false);
        this.restaurants.set(restaurants);
        const firstActiveRestaurant = restaurants.find((item) => item.isActive
          && item.branches.some((branch) => branch.isActive));
        const firstRestaurant = firstActiveRestaurant ?? restaurants[0];
        const firstBranch = firstRestaurant?.branches.find((branch) => branch.isActive)
          ?? firstRestaurant?.branches[0];
        if (firstRestaurant && firstBranch)
          this.chooseBranch(firstRestaurant.restaurantId, firstBranch.branchId);
      },
      error: (error: unknown) => {
        if (requestId !== this.branchLoadId) return;
        this.loadingBranches.set(false);
        this.branchError.set(this.describeError(error, 'No se pudieron cargar las sucursales.'));
      },
    });
  }

  selectRestaurant(restaurantId: string) {
    if (this.saving() || this.hasUnsavedDraft()) return;
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    if (!restaurant) return;
    const branch = restaurant.branches.find((item) => item.isActive) ?? restaurant.branches[0];
    this.selectedRestaurantId.set(restaurantId);
    this.selectedBranchId.set(branch?.branchId ?? '');
    this.routing.set(null);
    this.clearMessages();
    if (branch?.isActive && restaurant.isActive)
      this.loadRoutingContext();
  }

  selectBranch(branchId: string) {
    this.chooseBranch(this.selectedRestaurantId(), branchId);
  }

  private chooseBranch(restaurantId: string, branchId: string) {
    if (this.saving() || this.hasUnsavedDraft()) return;
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    const branch = restaurant?.branches.find((item) => item.branchId === branchId);
    if (!restaurant || !branch) return;
    this.selectedRestaurantId.set(restaurantId);
    this.selectedBranchId.set(branchId);
    this.routing.set(null);
    this.clearMessages();
    if (restaurant.isActive && branch.isActive) this.loadRoutingContext();
  }

  refreshRoutingContext() {
    this.loadRoutingContext();
  }

  createStation() {
    const body = this.newStation();
    if (!this.validStation(body)) return;
    const scope = this.scope();
    if (!scope) return;
    this.runWrite(
      this.api.createStation(scope.organizationId, scope.restaurantId, scope.branchId, {
        ...body,
        code: body.code.trim(),
        name: body.name.trim(),
      }),
      { kind: 'station', id: null },
      () => {
        this.newStation.set({ code: '', name: '', displayOrder: 0, isDefault: false });
        this.refreshRoutingContext();
      },
    );
  }

  clearNewStation() {
    this.newStation.set({ code: '', name: '', displayOrder: 0, isDefault: false });
    this.operationError.set('');
  }

  editStation(station: KitchenStation) {
    this.editingStationId.set(station.stationId);
    this.stationEdit.set({
      code: station.code,
      name: station.name,
      displayOrder: station.displayOrder,
      isActive: station.isActive,
      isDefault: station.isDefault,
      expectedVersion: station.version,
    });
    this.clearMessages();
  }

  cancelStationEdit() {
    this.editingStationId.set(null);
    this.stationEdit.set(null);
    this.clearMessages();
  }

  saveStation() {
    const stationId = this.editingStationId();
    const body = this.stationEdit();
    const scope = this.scope();
    if (!stationId || !body || !scope) return;
    if (!this.validStation(body) || (body.isDefault && !body.isActive)) {
      this.operationError.set('Revisa el código, nombre, orden y estado de la estación.');
      return;
    }
    this.runWrite(
      this.api.updateStation(scope.organizationId, scope.restaurantId, scope.branchId, stationId, {
        ...body,
        code: body.code.trim(),
        name: body.name.trim(),
      }),
      { kind: 'station', id: stationId },
      () => {
        this.editingStationId.set(null);
        this.stationEdit.set(null);
        this.refreshRoutingContext();
      },
    );
  }

  updateNewStation(field: 'code' | 'name', value: string): void;
  updateNewStation(field: 'displayOrder', value: number): void;
  updateNewStation(field: 'isDefault', value: boolean): void;
  updateNewStation(field: keyof CreateStation, value: string | number | boolean) {
    this.newStation.update((current) => ({ ...current, [field]: value }));
  }

  updateStationEdit(field: 'code' | 'name', value: string): void;
  updateStationEdit(field: 'displayOrder', value: number): void;
  updateStationEdit(field: 'isActive' | 'isDefault', value: boolean): void;
  updateStationEdit(field: keyof UpdateStation, value: string | number | boolean) {
    this.stationEdit.update((current) => {
      if (!current) return current;
      const next = { ...current, [field]: value };
      if (field === 'isActive' && value === false) next.isDefault = false;
      return next;
    });
  }

  setRouteKind(kind: RouteKind) {
    this.routeKind.set(kind);
    this.routeTargetId.set('');
  }

  setRouteTarget(targetId: string) {
    this.routeTargetId.set(targetId);
  }

  setRouteStation(stationId: string) {
    this.routeDraft.update((draft) => ({ ...draft, stationId }));
  }

  saveRoute() {
    const stationId = this.routeDraft().stationId;
    const targetId = this.routeTargetId();
    const scope = this.scope();
    if (!scope) return;
    if (!stationId || !this.activeStations().some((station) => station.stationId === stationId)
      || !targetId) {
      this.operationError.set('Selecciona una estación activa y exactamente un producto o categoría.');
      return;
    }
    const target: RouteTarget = {
      stationId,
      productId: this.routeKind() === 'Product' ? targetId : null,
      categoryId: this.routeKind() === 'Category' ? targetId : null,
    };
    const routeId = this.editingRouteId();
    if (!routeId) {
      this.runWrite(
        this.api.createRoute(scope.organizationId, scope.restaurantId, scope.branchId, target),
        { kind: 'route', id: null },
        () => {
          this.resetRouteEditor();
          this.refreshRoutingContext();
        },
      );
      return;
    }
    const body: UpdateRoute = { ...target, expectedVersion: this.routeExpectedVersion() };
    this.runWrite(
      this.api.updateRoute(scope.organizationId, scope.restaurantId, scope.branchId, routeId, body),
      { kind: 'route', id: routeId },
      () => {
        this.resetRouteEditor();
        this.refreshRoutingContext();
      },
    );
  }

  editRoute(route: KitchenRoute) {
    this.editingRouteId.set(route.routeId);
    this.routeExpectedVersion.set(route.version);
    this.routeKind.set(route.productId ? 'Product' : 'Category');
    this.routeTargetId.set(route.productId ?? route.categoryId ?? '');
    this.routeDraft.set({
      stationId: this.activeStations().some((station) => station.stationId === route.stationId)
        ? route.stationId : '',
      productId: null,
      categoryId: null,
    });
    this.clearMessages();
  }

  cancelRouteEdit() {
    this.resetRouteEditor();
    this.clearMessages();
  }

  clearRouteDraft() {
    this.resetRouteEditor();
    this.operationError.set('');
  }

  deleteRoute(route: KitchenRoute) {
    const target = this.routeTargetName(route);
    if (!globalThis.confirm(
      `¿Eliminar la ruta de ${target}? Esta acción no modifica tickets ni historial.`,
    ))
      return;
    const scope = this.scope();
    if (!scope) return;
    this.runWrite(
      this.api.deleteRoute(scope.organizationId, scope.restaurantId, scope.branchId, route.routeId),
      { kind: 'route', id: null },
      () => this.refreshRoutingContext(),
    );
  }

  reloadConflict() {
    const conflict = this.conflict();
    if (!conflict) return;
    if (conflict.id && !globalThis.confirm(
      'Recargar reemplazará los valores editados con la versión actual del servidor. ¿Continuar?',
    )) return;

    this.loadRoutingContext((context) => {
      if (conflict.id && conflict.kind === 'station') {
        const latest = context.stations.find((station) => station.stationId === conflict.id);
        if (latest) this.editStation(latest);
        else this.cancelStationEdit();
      } else if (conflict.id && conflict.kind === 'route') {
        const latest = context.routes.find((route) => route.routeId === conflict.id);
        if (latest) this.editRoute(latest);
        else this.cancelRouteEdit();
      }
      this.conflict.set(null);
      this.operationError.set('');
      this.notice.set(conflict.id
        ? 'Se cargó la versión actual del servidor.'
        : 'Se actualizó el contexto; los valores del formulario se conservaron.');
    });
  }

  stationName(stationId: string) {
    const station = this.stations().find((item) => item.stationId === stationId);
    return station
      ? `${station.name}${station.isActive ? '' : ' (inactiva)'}`
      : 'Estación no disponible';
  }

  routeTargetName(route: KitchenRoute) {
    if (route.productId) {
      const product = this.products().find((item) => item.productId === route.productId);
      return product
        ? `Producto: ${product.name}${product.status === 'Inactive' ? ' (inactivo)' : ''}`
        : 'Producto no disponible';
    }
    const category = this.categories().find((item) => item.categoryId === route.categoryId);
    return category
      ? `Categoría: ${category.name}${category.status === 'Inactive' ? ' (inactiva)' : ''}`
      : 'Categoría no disponible';
  }

  private loadRoutingContext(afterLoad?: (context: KitchenRoutingContext) => void) {
    const scope = this.scope();
    if (!scope || !this.canConfigureBranch()) return;
    const requestId = ++this.routingLoadId;
    this.loadingRouting.set(true);
    this.routingError.set('');
    this.api.routingContext(scope.organizationId, scope.restaurantId, scope.branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (context) => {
          if (requestId !== this.routingLoadId || !this.sameScope(scope)) return;
          this.loadingRouting.set(false);
          this.routing.set(context);
          afterLoad?.(context);
        },
        error: (error: unknown) => {
          if (requestId !== this.routingLoadId) return;
          this.loadingRouting.set(false);
          this.routingError.set(this.describeError(error, 'No se pudo cargar el enrutamiento.'));
        },
      });
  }

  private runWrite<T>(
    request: Observable<T>,
    conflict: Conflict,
    done: () => void,
  ) {
    if (this.saving()) return;
    this.saving.set(true);
    this.operationError.set('');
    this.notice.set('');
    this.conflict.set(null);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false);
        this.notice.set('Cambios guardados.');
        done();
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.operationError.set(this.describeError(error, 'No se pudo guardar el cambio.'));
        if (error instanceof HttpErrorResponse && error.status === 409)
          this.conflict.set(conflict);
      },
    });
  }

  private validStation(station: CreateStation | UpdateStation) {
    const valid = station.code.trim().length > 0 && station.code.trim().length <= 40
      && station.name.trim().length > 0 && station.name.trim().length <= 120
      && Number.isInteger(station.displayOrder) && station.displayOrder >= 0;
    if (!valid)
      this.operationError.set('Ingresa código y nombre válidos, y un orden entero igual o mayor que cero.');
    return valid;
  }

  private scope() {
    const organizationId = this.session.selectedOrganizationId();
    const restaurantId = this.selectedRestaurantId();
    const branchId = this.selectedBranchId();
    if (!organizationId || !restaurantId || !branchId || !this.canConfigureBranch()) return null;
    return { organizationId, restaurantId, branchId };
  }

  private sameScope(scope: { organizationId: string; restaurantId: string; branchId: string }) {
    return this.session.selectedOrganizationId() === scope.organizationId
      && this.selectedRestaurantId() === scope.restaurantId
      && this.selectedBranchId() === scope.branchId;
  }

  private resetRouteEditor() {
    this.editingRouteId.set(null);
    this.routeExpectedVersion.set('');
    this.routeKind.set('Product');
    this.routeTargetId.set('');
    this.routeDraft.set({ stationId: '', productId: null, categoryId: null });
  }

  private resetOrganizationState() {
    this.branchLoadId++;
    this.routingLoadId++;
    this.loadingBranches.set(false);
    this.loadingRouting.set(false);
    this.branchError.set('');
    this.routingError.set('');
    this.operationError.set('');
    this.notice.set('');
    this.restaurants.set([]);
    this.selectedRestaurantId.set('');
    this.selectedBranchId.set('');
    this.routing.set(null);
    this.conflict.set(null);
    this.editingStationId.set(null);
    this.stationEdit.set(null);
    this.newStation.set({ code: '', name: '', displayOrder: 0, isDefault: false });
    this.resetRouteEditor();
  }

  private clearMessages() {
    this.operationError.set('');
    this.notice.set('');
    this.conflict.set(null);
  }

  private describeError(error: unknown, fallback: string) {
    if (!(error instanceof HttpErrorResponse)) return fallback;
    if (error.status === 0) return 'No hay conexión con el servidor. Revisa la red e inténtalo nuevamente.';
    if (error.status === 401) return 'Tu sesión terminó. Inicia sesión nuevamente.';
    if (error.status === 403) return 'No tienes permiso para configurar cocina en este ámbito.';
    if (error.status === 404) return 'La sucursal o el recurso ya no está disponible. Actualiza el contexto.';
    const apiMessage = this.apiMessage(error);
    if (error.status === 400)
      return apiMessage || 'Revisa los campos obligatorios y el destino seleccionado.';
    if (error.status === 409)
      return apiMessage || 'La configuración cambió o entra en conflicto. Recarga los datos antes de continuar.';
    return fallback;
  }

  private apiMessage(error: HttpErrorResponse) {
    if (typeof error.error === 'object' && error.error !== null
      && 'error' in error.error && typeof error.error.error === 'string')
      return error.error.error;
    return '';
  }
}
