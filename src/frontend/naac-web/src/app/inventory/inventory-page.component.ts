import { Component, computed, effect, inject, signal, viewChild } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { SessionService } from '../auth/session.service';
import { CatalogRequest } from '../catalog/catalog-request';
import {
  InventoryApiService,
  InventoryBranch,
  InventoryContext,
  Restaurant,
} from './inventory-api.service';
import { InventoryItemsComponent } from './inventory-items.component';
import { InventoryOperationsComponent } from './inventory-operations.component';
import { InventoryTransfersComponent } from './inventory-transfers.component';
import { RecipesComponent } from './recipes.component';

@Component({
  selector: 'app-inventory-page',
  imports: [
    RouterLink,
    MatButtonModule,
    InventoryItemsComponent,
    InventoryOperationsComponent,
    InventoryTransfersComponent,
    RecipesComponent,
  ],
  styleUrl: '../catalog/catalog.scss',
  template: ` <main>
    <header>
      <div>
        <p class="eyebrow">NAAC RESTAURANTS · {{ organizationName() }}</p>
        <h1>Configuración de inventario</h1>
      </div>
      <a mat-button [disabled]="saving()" [routerLink]="saving() ? null : '/organizations'"
        >Cambiar organización</a
      >
    </header>
    @if (request.notice()) {
      <p role="status">{{ request.notice() }}</p>
    }
    @if (request.busy()) {
      <p role="status">Cargando inventario…</p>
    }
    @if (request.error()) {
      <p role="alert">{{ request.error() }}</p>
      <button mat-button (click)="load(!!context())">Reintentar</button>
    }
    @if (context(); as data) {
      <fieldset [disabled]="saving() || request.busy() || !!request.error()">
        @if (data.canReadItems || data.canManageItems) {
          <app-inventory-items
            [context]="data"
            [url]="root() + '/inventory/items'"
            (saved)="load(true)"
          />
        }
        <h2>Saldos y movimientos</h2>
        @if (branches().length) {
          <label
            >Sucursal de inventario
            <select #branchSelect (change)="changeBranch(branchSelect)">
              @for (branch of branches(); track branch.branchId) {
                <option [selected]="selectedBranch() === branch">
                  {{ branch.restaurantName }} · {{ branch.branchName }}
                  {{ branch.canReadInventory ? '· Lectura' : '' }}
                  {{ branch.canRecordMovements ? '· Registrar' : '' }}
                </option>
              }
            </select>
          </label>
          @if (selectedBranch(); as selected) {
            <p>
              Restaurante: {{ selected.restaurantName }} · Sucursal: {{ selected.branchName }}
              @if (selected.canReadInventory) {
                · Puede consultar saldo y ledger
              }
              @if (selected.canRecordMovements) {
                · Puede registrar movimientos
              }
              @if (selected.canCorrectCounts) {
                · Puede corregir conteos
              }
            </p>
            <app-inventory-operations
              [branch]="selected"
              [url]="
                root() +
                '/restaurants/' +
                selected.restaurantId +
                '/branches/' +
                selected.branchId +
                '/inventory'
              "
            />
            <app-inventory-transfers
              [branch]="selected"
              [context]="data"
              [url]="
                root() +
                '/restaurants/' +
                selected.restaurantId +
                '/branches/' +
                selected.branchId +
                '/inventory'
              "
            />
          }
        } @else {
          <p>No tienes sucursales activas con permisos de inventario.</p>
        }
        @if (restaurant(); as r) {
          <h2>Seguimiento y recetas</h2>
          <div class="fields">
            <label
              >Restaurante
              <select #rs [disabled]="saving()" (change)="changeRestaurant(rs)">
                @for (option of restaurants(); track option.restaurantId) {
                  <option [selected]="option === r">{{ option.name }}</option>
                }
              </select>
            </label>
            @if (r.products.length) {
              <label
                >Producto
                <select #ps [disabled]="saving()" (change)="changeProduct(ps, r)">
                  @for (p of r.products; track p.productId) {
                    <option [selected]="productId() === p.productId">
                      {{ p.name }}{{ p.isActive ? '' : ' (inactivo)' }}
                    </option>
                  }
                </select>
              </label>
            } @else {
              <p>Este restaurante no tiene productos.</p>
            }
          </div>
          @if (productId()) {
            @for (
              url of [
                root() + '/restaurants/' + r.restaurantId + '/inventory/products/' + productId(),
              ];
              track url
            ) {
              <app-recipes [url]="url" [items]="r.recipeItems" />
            }
          }
        } @else if (!data.canReadItems && !data.canManageItems) {
          <p>No hay restaurantes autorizados disponibles.</p>
        }
      </fieldset>
    }
  </main>`,
})
export class InventoryPageComponent {
  private readonly session = inject(SessionService);
  private readonly api = inject(InventoryApiService);
  readonly request = new CatalogRequest();
  readonly context = signal<InventoryContext | undefined>(undefined);
  readonly restaurants = computed(
    () => this.context()?.restaurants.filter((r) => r.canManageRecipes) ?? [],
  );
  readonly branches = computed(() => this.context()?.branches ?? []);
  readonly restaurant = signal<Restaurant | undefined>(undefined);
  readonly selectedBranch = signal<InventoryBranch | undefined>(undefined);
  readonly productId = signal('');
  readonly root = computed(() => this.api.root(this.session.selectedOrganizationId()!));
  readonly organizationName = computed(() => {
    const org = this.session
      .organizations()
      .find((o) => o.organizationId === this.session.selectedOrganizationId());
    return org?.commercialName || org?.legalName;
  });
  private readonly editor = viewChild(InventoryItemsComponent);
  private readonly recipes = viewChild(RecipesComponent);
  readonly saving = computed(
    () =>
      this.editor()?.request.saving() ||
      this.recipes()?.request.saving() ||
      this.operations()?.request.saving() ||
      this.transfers()?.request.saving(),
  );

  constructor() {
    effect(() => this.load());
  }
  load(refresh = false) {
    const org = this.session.selectedOrganizationId();
    if (!refresh) {
      this.context.set(undefined);
      this.select(undefined);
      this.selectedBranch.set(undefined);
    }
    this.request.notice.set(refresh ? 'Cambios guardados.' : '');
    if (org)
      this.request.load(this.api.context(org), (data) => {
        if (this.session.selectedOrganizationId() !== org) return;
        this.context.set(data);
        const currentBranch = this.branches().find(
          (branch) => branch.branchId === this.selectedBranch()?.branchId,
        );
        this.selectedBranch.set(currentBranch ?? this.branches()[0]);
        const current = this.restaurants().find(
          (r) => r.restaurantId === this.restaurant()?.restaurantId,
        );
        if (current?.products.some((p) => p.productId === this.productId()))
          this.restaurant.set(current);
        else this.select(current ?? this.restaurants()[0]);
      });
  }
  select(r?: Restaurant) {
    this.restaurant.set(r);
    this.productId.set(r?.products[0]?.productId ?? '');
  }
  changeRestaurant(select: HTMLSelectElement) {
    if (this.recipes()?.canLeave() === false) {
      select.selectedIndex = this.restaurants().findIndex((r) => r === this.restaurant());
      return;
    }
    this.select(this.restaurants()[select.selectedIndex]);
  }
  changeProduct(select: HTMLSelectElement, restaurant: Restaurant) {
    if (this.recipes()?.canLeave() === false) {
      select.selectedIndex = restaurant.products.findIndex((p) => p.productId === this.productId());
      return;
    }
    this.productId.set(restaurant.products[select.selectedIndex].productId);
  }
  changeBranch(select: HTMLSelectElement) {
    const operation = this.operations();
    const transfers = this.transfers();
    if ((operation && !operation.canLeave()) || (transfers && !transfers.canLeave())) {
      select.selectedIndex = this.branches().findIndex(
        (branch) => branch.branchId === this.selectedBranch()?.branchId,
      );
      return;
    }
    this.selectedBranch.set(this.branches()[select.selectedIndex]);
  }
  private readonly operations = viewChild(InventoryOperationsComponent);
  private readonly transfers = viewChild(InventoryTransfersComponent);
}
