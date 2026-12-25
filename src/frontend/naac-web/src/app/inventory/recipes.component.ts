import { Component, OnInit, inject, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { tap } from 'rxjs';
import { CatalogRequest } from '../catalog/catalog-request';
import {
  InventoryApiService,
  Line,
  Recipe,
  RecipeItem,
  Tracking,
  positive,
} from './inventory-api.service';

@Component({
  selector: 'app-recipes',
  imports: [FormsModule, MatButtonModule],
  styleUrl: '../catalog/catalog.scss',
  templateUrl: './recipes.component.html',
})
export class RecipesComponent implements OnInit {
  readonly url = input.required<string>();
  readonly items = input.required<RecipeItem[]>();
  readonly request = new CatalogRequest();
  private readonly api = inject(InventoryApiService);
  readonly modes = {
    NotTracked: 'Sin seguimiento',
    DirectStock: 'Existencia directa',
    RecipeTracked: 'Por receta',
  };
  readonly statuses = { Draft: 'Borrador', Active: 'Activa', Inactive: 'Inactiva' };
  tracking?: Tracking;
  mode: Tracking['trackingMode'] = 'NotTracked';
  directId = '';
  recipes: Recipe[] = [];
  name = '';
  selected?: Recipe;
  lines: Line[] = [];
  dirty = false;

  ngOnInit() {
    this.load();
  }
  get active() {
    return this.recipes.find((r) => r.status === 'Active');
  }
  get directOptions() {
    return this.items().filter((i) => i.canUseForDirectStock);
  }
  get root() {
    return `${this.url()}/recipes`;
  }
  load(reload = false) {
    const id = reload ? this.selected?.inventoryRecipeId : undefined;
    this.request.load(this.api.product(this.url()), ({ tracking, recipes }) => {
      this.tracking = tracking;
      this.mode = tracking.trackingMode;
      this.directId = tracking.directInventoryItemId ?? '';
      this.recipes = recipes;
      if (reload) {
        this.selected = undefined;
        this.dirty = false;
        if (id && recipes.some((r) => r.inventoryRecipeId === id)) this.open(id);
      }
    });
  }
  reload() {
    if (this.tracking && !confirm('¿Recargar el producto y descartar los cambios sin guardar?'))
      return;
    this.request.notice.set('');
    this.load(true);
  }
  validTracking() {
    if (this.mode === 'RecipeTracked') return !!this.active;
    return (
      this.mode !== 'DirectStock' ||
      this.directOptions.some((i) => i.inventoryItemId === this.directId)
    );
  }
  saveTracking() {
    if (!this.tracking || !this.validTracking() || this.request.busy()) return;
    const retire = this.active && this.mode !== 'RecipeTracked';
    if (
      !confirm(
        retire
          ? '¿Cambiar seguimiento e inactivar la receta actual?'
          : '¿Guardar el seguimiento del producto?',
      )
    )
      return;
    const data = {
      trackingMode: this.mode,
      directInventoryItemId: this.mode === 'DirectStock' ? this.directId : null,
      expectedVersion: this.tracking.version,
    };
    this.request.save(
      this.api.save<Tracking>(`${this.url()}/tracking`, data).pipe(tap((t) => (this.tracking = t))),
      () => {
        if (retire && this.selected?.status === 'Active') this.selected = undefined;
        this.load();
      },
    );
  }
  discard() {
    return !this.dirty || confirm('¿Descartar los cambios de líneas sin guardar?');
  }
  canLeave() {
    const changed =
      this.tracking &&
      (this.mode !== this.tracking.trackingMode ||
        (this.mode === 'DirectStock' && this.directId !== this.tracking.directInventoryItemId));
    return (
      !(this.dirty || this.name.trim() || changed) ||
      confirm('¿Cambiar de producto y descartar los cambios sin guardar?')
    );
  }
  create() {
    if (!this.name.trim() || this.request.busy() || !this.discard()) return;
    this.request.save(
      this.api.save<Recipe>(this.root, { name: this.name.trim() }, true).pipe(
        tap((r) => {
          this.recipes = [r, ...this.recipes];
          this.selected = r;
          this.lines = [];
          this.dirty = false;
          this.name = '';
        }),
      ),
      () => {},
    );
  }
  open(id: string) {
    if (!this.discard()) return;
    this.request.notice.set('');
    this.request.load(this.api.detail(`${this.root}/${id}`), ({ recipe, lines }) => {
      this.selected = recipe;
      this.lines = lines;
      this.dirty = false;
    });
  }
  add() {
    this.lines.push({
      inventoryItemId: '',
      unitOfMeasureId: '',
      quantity: '',
      displayOrder: this.lines.length,
    });
    this.dirty = true;
  }
  item(id: string) {
    return this.items().find((i) => i.inventoryItemId === id);
  }
  unit(line: Line) {
    return this.item(line.inventoryItemId)?.units.find(
      (u) => u.unitOfMeasureId === line.unitOfMeasureId,
    );
  }
  choose(line: Line, id: string) {
    line.inventoryItemId = id;
    line.unitOfMeasureId = this.item(id)?.baseUnit.unitOfMeasureId ?? '';
    this.dirty = true;
  }
  readonly positive = positive;
  validOrder(order: number | null) {
    return order !== null && Number.isInteger(order) && order >= 0 && order <= 2147483647;
  }
  duplicate(line: Line) {
    return this.lines.some(
      (l) =>
        l !== line &&
        l.inventoryItemId === line.inventoryItemId &&
        l.unitOfMeasureId === line.unitOfMeasureId,
    );
  }
  validLines() {
    return this.lines.every(
      (l) =>
        this.unit(l) &&
        positive(l.quantity) &&
        this.validOrder(l.displayOrder) &&
        !this.duplicate(l),
    );
  }
  saveLines() {
    const draft = this.selected;
    if (draft?.status !== 'Draft' || !this.dirty || !this.validLines()) return;
    this.request.save(
      this.api.lines(`${this.root}/${draft.inventoryRecipeId}`, draft.version, this.lines).pipe(
        tap((r) => {
          this.selected = r;
          this.recipes = this.recipes.map((old) =>
            old.inventoryRecipeId === r.inventoryRecipeId ? r : old,
          );
          this.dirty = false;
        }),
      ),
      () => {},
    );
  }
  activate() {
    const draft = this.selected;
    if (
      draft?.status !== 'Draft' ||
      this.dirty ||
      !this.lines.length ||
      !this.validLines() ||
      this.request.busy()
    )
      return;
    if (
      !confirm(
        '¿Activar esta versión y cambiar el seguimiento a receta? La versión activa anterior quedará inactiva.',
      )
    )
      return;
    this.request.save(
      this.api
        .save<Recipe>(
          `${this.root}/${draft.inventoryRecipeId}/activate`,
          { expectedVersion: draft.version },
          true,
        )
        .pipe(tap((r) => (this.selected = r))),
      () => this.load(),
    );
  }
}
