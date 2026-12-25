import { Component, inject, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { CatalogRequest } from '../catalog/catalog-request';
import {
  Conversion,
  InventoryApiService,
  InventoryContext,
  Item,
  ItemKind,
  positive,
} from './inventory-api.service';

@Component({
  selector: 'app-inventory-items',
  imports: [FormsModule, MatButtonModule],
  styleUrl: '../catalog/catalog.scss',
  templateUrl: './inventory-items.component.html',
})
export class InventoryItemsComponent {
  readonly context = input.required<InventoryContext>();
  readonly url = input.required<string>();
  readonly saved = output<void>();
  readonly request = new CatalogRequest();
  private readonly api = inject(InventoryApiService);
  readonly kinds = {
    Ingredient: 'Ingrediente',
    FinishedGood: 'Producto terminado',
    Supply: 'Suministro',
  };
  editing?: 'item' | 'unit';
  item?: Item;
  conversion?: Conversion;
  name = '';
  description = '';
  kind: ItemKind = 'Ingredient';
  unitId = '';
  active = true;
  factor = '';

  edit(item?: Item) {
    this.request.error.set('');
    this.editing = 'item';
    this.item = item;
    this.name = item?.name ?? '';
    this.description = item?.description ?? '';
    this.kind = item?.itemKind ?? 'Ingredient';
    this.active = item?.isActive ?? true;
    this.unitId = item?.baseUnitOfMeasureId ?? '';
  }
  alternatives(item: Item) {
    return this.context().units.filter(
      (u) =>
        u.dimension === item.baseUnit.dimension &&
        u.unitOfMeasureId !== item.baseUnitOfMeasureId &&
        !item.units.some((c) => c.unitOfMeasureId === u.unitOfMeasureId),
    );
  }
  configure(item: Item, conversion?: Conversion) {
    this.request.error.set('');
    this.editing = 'unit';
    this.item = item;
    this.conversion = conversion;
    this.unitId = conversion?.unitOfMeasureId ?? '';
    this.factor = conversion?.baseQuantityPerUnit ?? '';
    this.active = conversion?.isActive ?? true;
  }
  available(id: string) {
    return this.context().units.some((u) => u.unitOfMeasureId === id);
  }
  get keepsInactiveBase() {
    return this.item?.baseUnit.isActive === false && this.unitId === this.item.baseUnitOfMeasureId;
  }
  valid() {
    if (this.editing === 'item' && this.keepsInactiveBase) return !this.active && !!this.name.trim();
    if (!this.available(this.unitId)) return false;
    if (this.editing === 'item') return !!this.name.trim();
    return positive(this.factor, true, this.factor === this.conversion?.baseQuantityPerUnit);
  }
  save() {
    if (!this.context().canManageItems || !this.valid() || this.request.busy()) return;
    const item = this.item;
    const original = this.editing === 'item' ? item : this.conversion;
    if (
      original &&
      this.active !== original.isActive &&
      !confirm(`¿Confirmas que deseas ${this.active ? 'activar' : 'inactivar'} ${original.name}?`)
    )
      return;
    const data = {
      name: this.name.trim(),
      description: this.description.trim() || null,
      itemKind: this.kind,
      baseUnitOfMeasureId: this.unitId,
    };
    const url = item ? `${this.url()}/${item.inventoryItemId}` : this.url();
    const operation =
      this.editing === 'unit'
        ? this.api.conversion(
            `${url}/units`,
            this.unitId,
            this.factor,
            this.active,
            !!this.conversion,
          )
        : this.api.save(url, item ? { ...data, isActive: this.active } : data, !item);
    this.request.save(operation, () => {
      this.editing = undefined;
      this.saved.emit();
    });
  }
}
