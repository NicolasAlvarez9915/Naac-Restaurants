import { Component, OnInit, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { CatalogApiService, Publication, Sale, cop } from './catalog-api.service';
import { CatalogRequest } from './catalog-request';

@Component({
  selector: 'app-branch-catalog',
  imports: [MatButtonModule],
  styleUrl: './catalog.scss',
  template: ` <h2>
      {{ saleOnly() ? 'Catálogo de venta · Solo consulta' : 'Publicación y disponibilidad' }}
    </h2>
    @if (request.busy()) {
      <p role="status">Procesando…</p>
    }
    @if (request.notice()) {
      <p role="status">{{ request.notice() }}</p>
    }
    @if (request.error()) {
      <p role="alert">{{ request.error() }}</p>
    }
    <button mat-button [disabled]="request.busy()" (click)="load()">Actualizar</button>
    @if (saleOnly()) {
      @for (c of categories(); track c.categoryId) {
        <h2>{{ c.name }}</h2>
        <p>{{ c.description }}</p>
        @for (p of c.products; track p.productId) {
          <article>
            <h3>{{ p.name }}</h3>
            <p>{{ p.description }}</p>
            @if (p.baseAmount !== null) {
              <strong>{{ cop(p.baseAmount) }}</strong>
            }
            @for (v of p.variants; track v.productVariantId) {
              <p>
                {{ v.name }} · <strong>{{ cop(v.amount) }}</strong>
              </p>
            }
            @for (g of p.modifierGroups; track g.modifierGroupId) {
              <h4>{{ g.name }} · Elige de {{ g.minimumSelections }} a {{ g.maximumSelections }}</h4>
              <p>{{ g.description }}</p>
              @for (o of g.options; track o.modifierOptionId) {
                <p>{{ o.name }} · + {{ cop(o.amount) }}</p>
              }
            }
          </article>
        }
      } @empty {
        @if (!request.busy() && !request.error()) {
          <p>No hay productos disponibles para venta.</p>
        }
      }
    } @else {
      @for (p of items(); track p.productId) {
        <article>
          <h3>{{ p.name }} · {{ p.categoryName }}</h3>
          <small>{{ p.productId }}</small>
          @if (!p.isActive || !p.categoryActive) {
            <p>Producto o categoría inactivos.</p>
          }
          @if (!p.branchProductId) {
            <p>Sin configurar</p>
            <button mat-flat-button [disabled]="request.busy()" (click)="change(p, 'configure')">
              Configurar sin publicar
            </button>
          } @else {
            <p>
              {{ p.isEnabled ? 'Publicado' : 'Sin publicar' }} ·
              {{ p.availabilityStatus === 'Available' ? 'Disponible' : 'No disponible' }}
            </p>
            <div class="actions">
              <button
                mat-flat-button
                [disabled]="request.busy() || (!p.isEnabled && (!p.isActive || !p.categoryActive))"
                (click)="change(p, 'publication')"
              >
                {{ p.isEnabled ? 'Despublicar' : 'Publicar' }}
              </button>
              <button mat-button [disabled]="request.busy()" (click)="change(p, 'availability')">
                {{
                  p.availabilityStatus === 'Available'
                    ? 'Marcar no disponible'
                    : 'Marcar disponible'
                }}
              </button>
            </div>
          }
        </article>
      } @empty {
        @if (!request.busy() && !request.error()) {
          <p>No hay productos en este restaurante.</p>
        }
      }
    }`,
})
export class BranchCatalogComponent implements OnInit {
  readonly url = input.required<string>();
  readonly saleOnly = input.required<boolean>();
  readonly request = new CatalogRequest();
  private readonly api = inject(CatalogApiService);
  readonly categories = signal<Sale['categories']>([]);
  readonly items = signal<Publication[]>([]);
  readonly cop = cop;
  ngOnInit() {
    this.load();
  }
  load() {
    this.categories.set([]);
    this.items.set([]);
    if (this.saleOnly())
      this.request.load(this.api.sale(this.url()), (data) => this.categories.set(data.categories));
    else this.request.load(this.api.publications(this.url()), (data) => this.items.set(data));
  }
  change(p: Publication, action: 'configure' | 'publication' | 'availability') {
    const create = action === 'configure';
    const isEnabled = action === 'publication' ? !p.isEnabled : p.isEnabled;
    const availabilityStatus =
      action === 'availability'
        ? p.availabilityStatus === 'Available'
          ? 'Unavailable'
          : 'Available'
        : p.availabilityStatus;
    const label = create
      ? 'configurar sin publicar'
      : action === 'publication'
        ? isEnabled
          ? 'publicar'
          : 'despublicar'
        : availabilityStatus === 'Available'
          ? 'marcar disponible'
          : 'marcar no disponible';
    if (this.saleOnly() || this.request.busy() || !confirm(`¿Quieres ${label} ${p.name}?`)) return;
    this.request.save(
      this.api.save(
        `${this.url()}/products/${p.productId}`,
        create ? {} : { isEnabled, availabilityStatus },
        create,
      ),
      () => this.load(),
      () =>
        `No se cambió ${p.name}. Comprueba los precios base o de variantes y los adicionales de las opciones activas.`,
    );
  }
}
