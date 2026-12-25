import { Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import {
  CatalogApiService,
  Category,
  Group,
  Item,
  Option,
  Product,
  Rule,
  Variant,
} from './catalog-api.service';
import { CatalogRequest } from './catalog-request';

type Kind = 'Categoría' | 'Producto' | 'Grupo' | 'Variante' | 'Opción';
interface Editor extends Item {
  id?: string;
  kind: Kind;
  description: string;
  categoryId: string;
  previous?: boolean;
}

@Component({
  selector: 'app-definitions',
  imports: [FormsModule, MatButtonModule],
  styleUrl: './catalog.scss',
  templateUrl: './definitions.component.html',
})
export class DefinitionsComponent implements OnInit {
  readonly url = input.required<string>();
  private readonly api = inject(CatalogApiService);
  readonly request = new CatalogRequest();
  readonly tabs = ['Categoría', 'Producto', 'Grupo'] as const;
  readonly tab = signal<(typeof this.tabs)[number]>('Categoría');
  readonly categories = signal<Category[]>([]);
  readonly products = signal<Product[]>([]);
  readonly groups = signal<Group[]>([]);
  readonly product = signal<Product | null>(null);
  readonly group = signal<Group | null>(null);
  readonly variants = signal<Variant[]>([]);
  readonly options = signal<Option[]>([]);
  readonly rules = signal<Rule[]>([]);
  readonly editor = signal<Editor | null>(null);
  readonly rule = signal<Rule | null>(null);
  categoryFilter = '';
  statusFilter = '';

  ngOnInit() {
    this.load();
  }
  load() {
    const product = this.product();
    const group = this.group();
    if (product) {
      this.request.load(this.api.productDetails(this.url(), product.productId), (data) => {
        this.variants.set(data.variants);
        this.rules.set(data.rules);
      });
    } else if (group) {
      this.request.load(this.api.options(this.url(), group.modifierGroupId), (items) =>
        this.options.set(items),
      );
    } else {
      this.request.load(
        this.api.definitions(this.url(), this.categoryFilter, this.statusFilter),
        (data) => {
          this.categories.set(data.categories);
          this.products.set(data.products);
          this.groups.set(data.groups);
        },
      );
    }
  }
  reset() {
    this.editor.set(null);
    this.rule.set(null);
    this.request.error.set('');
    this.request.notice.set('');
  }
  back() {
    this.reset();
    this.product.set(null);
    this.group.set(null);
    this.variants.set([]);
    this.rules.set([]);
    this.options.set([]);
  }
  categoryName(id: string) {
    return this.categories().find((c) => c.categoryId === id)?.name;
  }
  groupName(id: string) {
    return this.groups().find((g) => g.modifierGroupId === id)?.name;
  }
  edit(
    kind: Kind,
    item?: Item & { description?: string | null; categoryId?: string },
    id?: string,
  ) {
    this.reset();
    this.editor.set({
      kind,
      id,
      name: item?.name ?? '',
      description: item?.description ?? '',
      categoryId: item?.categoryId ?? '',
      displayOrder: item?.displayOrder ?? 0,
      isActive: item?.isActive ?? true,
      previous: item?.isActive,
    });
  }
  save(e: Editor) {
    if (!e.name.trim() || !Number.isInteger(e.displayOrder) || e.displayOrder < 0) {
      this.request.error.set('Escribe un nombre y un orden entero no negativo.');
      return;
    }
    if (
      e.previous !== undefined &&
      e.isActive !== e.previous &&
      !confirm(`¿Quieres ${e.isActive ? 'activar' : 'inactivar'} ${e.name}?`)
    )
      return;
    const data = { name: e.name.trim(), displayOrder: e.displayOrder, isActive: e.isActive };
    const definition = { ...data, description: e.description.trim() || null };
    let path: string;
    let body: object;
    switch (e.kind) {
      case 'Categoría':
        path = 'categories';
        body = definition;
        break;
      case 'Producto':
        path = 'products';
        body = { ...definition, categoryId: e.categoryId };
        break;
      case 'Grupo':
        path = 'modifier-groups';
        body = definition;
        break;
      case 'Variante':
        path = `products/${this.product()!.productId}/variants`;
        body = data;
        break;
      case 'Opción':
        path = `modifier-groups/${this.group()!.modifierGroupId}/options`;
        body = data;
        break;
    }
    const url = `${this.url()}/${path}${e.id ? '/' + e.id : ''}`;
    this.request.save(
      this.api.save(url, body, !e.id),
      () => {
        this.editor.set(null);
        this.load();
      },
      () =>
        e.kind === 'Variante'
          ? 'Prepara precios para cada variante activa en todas las sucursales habilitadas.'
          : '',
    );
  }
  selectRule(id: string) {
    const existing = this.rules().find((r) => r.modifierGroupId === id);
    this.rule.set(
      existing
        ? { ...existing }
        : { modifierGroupId: id, minimumSelections: 0, maximumSelections: 1, displayOrder: 0 },
    );
  }
  saveRule(r: Rule) {
    const { minimumSelections, maximumSelections, displayOrder } = r;
    if (
      ![minimumSelections, maximumSelections, displayOrder].every(Number.isInteger) ||
      minimumSelections > maximumSelections
    ) {
      this.request.error.set('Usa valores enteros y un mínimo no superior al máximo.');
      return;
    }
    const url = `${this.url()}/products/${this.product()!.productId}/modifier-groups/${r.modifierGroupId}`;
    this.request.save(
      this.api.save(url, { minimumSelections, maximumSelections, displayOrder }),
      () => {
        this.rule.set(null);
        this.load();
      },
    );
  }
}
