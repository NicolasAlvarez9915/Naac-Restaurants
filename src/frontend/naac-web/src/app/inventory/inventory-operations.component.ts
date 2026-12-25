import { Component, OnChanges, inject, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { CatalogRequest } from '../catalog/catalog-request';
import {
  Balance,
  InventoryApiService,
  InventoryBranch,
  Movement,
  RecordableItem,
  positive,
} from './inventory-api.service';

type MovementType =
  | 'InitialStock'
  | 'PurchaseReceipt'
  | 'ProductionConsumption'
  | 'WasteSpoilage'
  | 'Damage'
  | 'SupplierReturn'
  | 'Other'
  | 'CountCorrection';
type Direction = 'Inbound' | 'Outbound';

const reasons: Record<MovementType, string> = {
  InitialStock: 'INITIAL_STOCK',
  PurchaseReceipt: 'PURCHASE_RECEIPT',
  ProductionConsumption: 'PRODUCTION_CONSUMPTION',
  WasteSpoilage: 'WASTE_SPOILAGE',
  Damage: 'DAMAGE',
  SupplierReturn: 'SUPPLIER_RETURN',
  Other: 'OTHER',
  CountCorrection: 'COUNT_CORRECTION',
};
const labels: Record<MovementType, string> = {
  InitialStock: 'Existencia inicial',
  PurchaseReceipt: 'Recepción de compra',
  ProductionConsumption: 'Consumo de producción',
  WasteSpoilage: 'Merma o vencimiento',
  Damage: 'Daño',
  SupplierReturn: 'Devolución a proveedor',
  Other: 'Otro',
  CountCorrection: 'Corrección de conteo',
};

@Component({
  selector: 'app-inventory-operations',
  imports: [FormsModule, MatButtonModule],
  styleUrl: '../catalog/catalog.scss',
  templateUrl: './inventory-operations.component.html',
})
export class InventoryOperationsComponent implements OnChanges {
  readonly branch = input.required<InventoryBranch>();
  readonly url = input.required<string>();
  readonly balancesRequest = new CatalogRequest();
  readonly ledgerRequest = new CatalogRequest();
  readonly request = new CatalogRequest();
  private readonly api = inject(InventoryApiService);

  readonly allTypes: MovementType[] = [
    'InitialStock',
    'PurchaseReceipt',
    'ProductionConsumption',
    'WasteSpoilage',
    'Damage',
    'SupplierReturn',
    'Other',
    'CountCorrection',
  ];
  balances: Balance[] = [];
  ledger: Movement[] = [];
  nextCursor: string | null = null;
  selectedLedgerItemId = '';
  itemId = '';
  unitId = '';
  movementType: MovementType = 'InitialStock';
  direction: Direction = 'Inbound';
  quantity = '';
  reasonText = '';
  private scope = '';
  private attemptPayload = '';
  private attemptKey = '';

  ngOnChanges() {
    const branch = this.branch();
    const scope = [
      this.url(),
      branch.branchId,
      branch.canReadInventory,
      branch.canRecordMovements,
      branch.canCorrectCounts,
    ].join(':');
    if (scope === this.scope) return;
    this.scope = scope;
    this.balances = [];
    this.ledger = [];
    this.nextCursor = null;
    this.selectedLedgerItemId = '';
    this.itemId = '';
    this.unitId = '';
    this.movementType = 'InitialStock';
    this.direction = 'Inbound';
    this.quantity = '';
    this.reasonText = '';
    this.attemptPayload = '';
    this.attemptKey = '';
    for (const request of [this.balancesRequest, this.ledgerRequest, this.request]) {
      request.error.set('');
      request.notice.set('');
    }
    if (branch.canReadInventory) this.loadBalances();
  }

  get typeOptions() {
    return this.allTypes.filter(
      (type) => type !== 'CountCorrection' || this.branch().canCorrectCounts,
    );
  }
  get selectedItem(): RecordableItem | undefined {
    return this.branch().recordableItems.find((item) => item.inventoryItemId === this.itemId);
  }
  get selectedUnit() {
    return this.selectedItem?.units.find((unit) => unit.unitOfMeasureId === this.unitId);
  }
  get selectedLedgerItemName() {
    return this.balances.find((row) => row.inventoryItemId === this.selectedLedgerItemId)?.name;
  }
  get needsReasonText() {
    return ['CountCorrection', 'Other', 'WasteSpoilage', 'Damage', 'SupplierReturn'].includes(
      this.movementType,
    );
  }
  get flexibleDirection() {
    return this.movementType === 'Other' || this.movementType === 'CountCorrection';
  }
  get hasDraft() {
    return !!(this.itemId || this.quantity || this.reasonText || this.attemptKey);
  }
  canLeave() {
    if (this.request.busy()) return false;
    return !this.hasDraft || confirm('¿Cambiar de sucursal y descartar el movimiento sin guardar?');
  }

  loadBalances() {
    if (!this.branch().canReadInventory) return;
    this.balancesRequest.load(this.api.balances(this.url()), (rows) => (this.balances = rows));
  }
  openLedger(itemId: string) {
    if (!this.branch().canReadInventory) return;
    this.selectedLedgerItemId = itemId;
    this.ledger = [];
    this.nextCursor = null;
    this.loadLedger();
  }
  private loadLedger(cursor?: string) {
    if (!this.branch().canReadInventory || !this.selectedLedgerItemId) return;
    this.ledgerRequest.load(
      this.api.movements(this.url(), this.selectedLedgerItemId, cursor),
      (page) => {
        this.ledger = cursor ? [...this.ledger, ...page.items] : page.items;
        this.nextCursor = page.nextCursor;
      },
    );
  }
  nextPage() {
    if (this.nextCursor && !this.ledgerRequest.busy()) this.loadLedger(this.nextCursor);
  }
  chooseItem(id: string) {
    this.itemId = id;
    this.unitId = this.selectedItem?.baseUnit.unitOfMeasureId ?? '';
  }
  chooseType(type: MovementType) {
    this.movementType = type;
    this.direction =
      type === 'ProductionConsumption' ||
      type === 'WasteSpoilage' ||
      type === 'Damage' ||
      type === 'SupplierReturn'
        ? 'Outbound'
        : 'Inbound';
  }
  valid() {
    return (
      this.branch().canRecordMovements &&
      this.typeOptions.includes(this.movementType) &&
      !!this.selectedItem &&
      !!this.selectedUnit &&
      positive(this.quantity) &&
      this.reasonText.length <= 500 &&
      (!this.needsReasonText || !!this.reasonText.trim())
    );
  }
  submit() {
    if (!this.valid() || this.request.busy()) return;
    const normalizedQuantity = this.quantity.replace(',', '.');
    const reasonText = this.reasonText.trim() || null;
    const data = {
      inventoryItemId: this.itemId,
      movementType: this.movementType,
      direction: this.direction,
      quantity: normalizedQuantity,
      unitOfMeasureId: this.unitId,
      reasonCode: reasons[this.movementType],
      reasonText,
    };
    const payload = JSON.stringify(data);
    if (payload !== this.attemptPayload) {
      this.attemptPayload = payload;
      this.attemptKey = crypto.randomUUID();
    }
    const body =
      `{"inventoryItemId":${JSON.stringify(this.itemId)},` +
      `"movementType":${JSON.stringify(this.movementType)},` +
      `"direction":${JSON.stringify(this.direction)},` +
      `"quantity":${normalizedQuantity},` +
      `"unitOfMeasureId":${JSON.stringify(this.unitId)},` +
      `"reasonCode":${JSON.stringify(reasons[this.movementType])},` +
      `"reasonText":${JSON.stringify(reasonText)},` +
      `"idempotencyKey":${JSON.stringify(this.attemptKey)}}`;
    this.request.save(this.api.recordMovement(this.url(), body), () => {
      const savedItemId = this.itemId;
      this.quantity = '';
      this.reasonText = '';
      this.itemId = '';
      this.unitId = '';
      this.movementType = 'InitialStock';
      this.direction = 'Inbound';
      this.attemptPayload = '';
      this.attemptKey = '';
      if (this.branch().canReadInventory) {
        this.loadBalances();
        if (this.selectedLedgerItemId === savedItemId) {
          this.ledger = [];
          this.nextCursor = null;
          this.loadLedger();
        }
      }
    });
  }
  label(type: string) {
    return labels[type as MovementType] ?? type;
  }
  unitLabel(id: string) {
    for (const item of this.branch().recordableItems) {
      const unit = item.units.find((option) => option.unitOfMeasureId === id);
      if (unit) return `${unit.code} (${unit.symbol})`;
      if (item.baseUnit.unitOfMeasureId === id)
        return `${item.baseUnit.code} (${item.baseUnit.symbol})`;
    }
    return id;
  }
  localDate(value: string) {
    return new Date(value).toLocaleString();
  }
  transferReference(movement: Movement) {
    return movement.inventoryTransferLineId;
  }
}
