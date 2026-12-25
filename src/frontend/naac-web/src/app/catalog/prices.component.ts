import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { CatalogApiService, Price, PriceProduct, amountPattern, cop } from './catalog-api.service';
import { CatalogRequest } from './catalog-request';

interface Target {
  path: string;
  label: string;
  history: Price[];
  disabled: boolean;
}

@Component({
  selector: 'app-prices',
  imports: [FormsModule, MatButtonModule, DatePipe],
  styleUrl: './catalog.scss',
  templateUrl: './prices.component.html',
})
export class PricesComponent implements OnInit {
  readonly url = input.required<string>();
  private readonly api = inject(CatalogApiService);
  readonly request = new CatalogRequest();
  readonly products = signal<PriceProduct[]>([]);
  readonly selected = signal('');
  readonly targets = signal<Target[]>([]);
  readonly path = signal('');
  readonly target = computed(() => this.targets().find((t) => t.path === this.path()));
  readonly current = computed(() => this.target()?.history.find((p) => p.validToUtc === null));
  readonly stale = signal(false);
  readonly cop = cop;
  readonly pattern = amountPattern;
  amount = '';

  ngOnInit() {
    this.loadProducts();
  }
  loadProducts() {
    this.request.load(this.api.priceProducts(this.url()), (data) => this.products.set(data));
  }
  choose(id: string) {
    this.selected.set(id);
    this.targets.set([]);
    this.selectTarget('');
    if (id) this.reload();
  }
  selectTarget(path: string) {
    this.path.set(path);
    this.amount = '';
    this.stale.set(false);
    this.request.notice.set('');
    this.request.error.set('');
  }
  private productUrl() {
    return `${this.url()}/products/${this.selected()}`;
  }
  reload() {
    this.stale.set(true);
    this.request.load(this.api.prices(this.productUrl()), ({ prices, extras }) => {
      const targets: Target[] = [
        {
          path: 'prices/base',
          label: 'Precio base',
          disabled: prices.variants.some((v) => v.isActive),
          history: prices.history.filter((p) => p.productVariantId === null),
        },
      ];
      for (const v of prices.variants)
        targets.push({
          path: `prices/variants/${v.productVariantId}`,
          label: `Variante · ${v.name}${v.isActive ? '' : ' (inactiva)'}`,
          disabled: false,
          history: prices.history.filter((p) => p.productVariantId === v.productVariantId),
        });
      for (const o of extras.options)
        targets.push({
          path: `modifier-groups/${o.modifierGroupId}/options/${o.modifierOptionId}/price`,
          label: `Adicional · ${o.groupName} / ${o.name}${o.isActive && o.groupActive ? '' : ' (inactivo)'}`,
          disabled: false,
          history: extras.history.filter((p) => p.modifierOptionId === o.modifierOptionId),
        });
      this.targets.set(targets);
      if (!this.path()) this.path.set(targets.find((t) => !t.disabled)?.path ?? '');
      this.stale.set(false);
    });
  }
  save() {
    const target = this.target();
    if (!target || target.disabled || this.stale() || this.request.busy()) return;
    if (!amountPattern.test(this.amount)) {
      this.request.error.set(
        'Usa de 1 a 17 enteros y hasta dos decimales, sin separadores de miles.',
      );
      return;
    }
    this.request.save(
      this.api.changePrice(
        `${this.productUrl()}/${target.path}`,
        this.amount,
        this.current()?.priceId ?? null,
      ),
      () => {
        this.amount = '';
        this.reload();
      },
      () => {
        this.stale.set(true);
        return 'Recarga el precio vigente, compara tu importe y vuelve a guardar. Tu entrada se conservará.';
      },
    );
  }
}
