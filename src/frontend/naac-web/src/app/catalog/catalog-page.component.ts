import { Component, computed, effect, inject, signal, viewChild } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { SessionService } from '../auth/session.service';
import { Branch, CatalogApiService, Restaurant } from './catalog-api.service';
import { CatalogRequest } from './catalog-request';
import { DefinitionsComponent } from './definitions.component';
import { PricesComponent } from './prices.component';
import { BranchCatalogComponent } from './branch-catalog.component';

type Mode = 'Definiciones' | 'Disponibilidad' | 'Precios' | 'Venta';

@Component({
  selector: 'app-catalog-page',
  imports: [
    RouterLink,
    MatButtonModule,
    DefinitionsComponent,
    PricesComponent,
    BranchCatalogComponent,
  ],
  styleUrl: './catalog.scss',
  template: ` <main>
    <header>
      <div>
        <p class="eyebrow">NAAC RESTAURANTS · {{ organizationName() }}</p>
        <h1>Catálogo</h1>
      </div>
      <a mat-button [routerLink]="saving() ? null : '/organizations'">Cambiar organización</a>
    </header>
    @if (request.busy()) {
      <p role="status">Cargando contexto…</p>
    } @else if (request.error()) {
      <p role="alert">{{ request.error() }}</p>
      <button mat-button (click)="load()">Reintentar</button>
    } @else if (restaurant(); as r) {
      <div class="fields">
        <label
          >Restaurante
          <select
            #restaurants
            [disabled]="saving()"
            (change)="selectRestaurant(restaurants.selectedIndex)"
          >
            @for (item of items(); track item.restaurantId) {
              <option [selected]="item === r">{{ item.name }}</option>
            }
          </select>
        </label>
        @if (r.branches.length) {
          <label
            >Sucursal
            <select
              #branches
              [disabled]="saving()"
              (change)="selectBranch(r.branches[branches.selectedIndex])"
            >
              @for (b of r.branches; track b.branchId) {
                <option [selected]="branch() === b">{{ b.name }}</option>
              }
            </select>
          </label>
        }
      </div>
      <nav aria-label="Secciones del catálogo">
        @for (tab of modes(); track tab) {
          <button
            mat-button
            [disabled]="saving()"
            [attr.aria-pressed]="mode() === tab"
            (click)="mode.set(tab)"
          >
            {{ tab }}
          </button>
        }
      </nav>
      @for (url of [root()]; track url) {
        @switch (mode()) {
          @case ('Definiciones') {
            <app-definitions [url]="url" />
          }
          @case ('Precios') {
            <app-prices [url]="url" />
          }
          @case ('Disponibilidad') {
            <app-branch-catalog [url]="url" [saleOnly]="false" />
          }
          @case ('Venta') {
            <app-branch-catalog [url]="url" [saleOnly]="true" />
          }
        }
      }
    } @else {
      <p>No hay recursos de catálogo disponibles.</p>
    }
  </main>`,
})
export class CatalogPageComponent {
  private readonly session = inject(SessionService);
  private readonly api = inject(CatalogApiService);
  readonly request = new CatalogRequest();
  private readonly definitions = viewChild(DefinitionsComponent);
  private readonly pricing = viewChild(PricesComponent);
  private readonly publication = viewChild(BranchCatalogComponent);
  readonly saving = computed(
    () => (this.definitions() ?? this.pricing() ?? this.publication())?.request.saving() ?? false,
  );
  readonly items = signal<Restaurant[]>([]);
  readonly restaurant = signal<Restaurant | undefined>(undefined);
  readonly branch = signal<Branch | undefined>(undefined);
  readonly mode = signal<Mode | undefined>(undefined);
  readonly organizationName = computed(() => {
    const org = this.session
      .organizations()
      .find((o) => o.organizationId === this.session.selectedOrganizationId());
    return org?.commercialName || org?.legalName;
  });
  readonly root = computed(() =>
    this.api.root(
      this.session.selectedOrganizationId()!,
      this.restaurant()!.restaurantId,
      this.mode() === 'Definiciones' ? undefined : this.branch()?.branchId,
    ),
  );
  readonly modes = computed(() => {
    const tabs: Mode[] = [];
    if (this.restaurant()?.canManageProducts) tabs.push('Definiciones');
    if (this.branch()?.canManageAvailability) tabs.push('Disponibilidad');
    if (this.branch()?.canManagePrices) tabs.push('Precios');
    if (this.branch()?.canRead) tabs.push('Venta');
    return tabs;
  });
  constructor() {
    effect(() => this.load());
  }
  load() {
    const org = this.session.selectedOrganizationId();
    this.restaurant.set(undefined);
    this.items.set([]);
    if (org)
      this.request.load(this.api.context(org), (items) => {
        if (this.session.selectedOrganizationId() !== org) return;
        this.items.set(items);
        if (items.length) this.selectRestaurant(0);
      });
  }
  selectRestaurant(index: number) {
    const r = this.items()[index];
    this.restaurant.set(r);
    this.selectBranch(r.branches[0]);
  }
  selectBranch(branch?: Branch) {
    this.branch.set(branch);
    const current = this.mode();
    if (!current || !this.modes().includes(current)) this.mode.set(this.modes()[0]);
  }
}
