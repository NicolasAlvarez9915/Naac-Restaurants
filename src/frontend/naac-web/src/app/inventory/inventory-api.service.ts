import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { forkJoin, map, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export interface Unit {
  unitOfMeasureId: string;
  code: string;
  name: string;
  symbol: string;
  dimension: string;
}
interface LineUnit extends Unit {
  baseQuantityPerUnit: string;
}
export interface Conversion extends LineUnit {
  isActive: boolean;
}
export type ItemKind = 'Ingredient' | 'FinishedGood' | 'Supply';
interface ItemOption {
  inventoryItemId: string;
  name: string;
  itemKind: ItemKind;
}
export interface Item extends ItemOption {
  description: string | null;
  baseUnitOfMeasureId: string;
  baseUnit: Conversion;
  units: Conversion[];
  isActive: boolean;
}
export interface RecipeItem extends ItemOption {
  baseUnit: Unit;
  units: LineUnit[];
  canUseForDirectStock: boolean;
}
export interface Restaurant {
  restaurantId: string;
  name: string;
  canManageRecipes: boolean;
  products: { productId: string; name: string; isActive: boolean }[];
  recipeItems: RecipeItem[];
}
export interface InventoryContext {
  canReadItems: boolean;
  canManageItems: boolean;
  items: Item[];
  units: Unit[];
  restaurants: Restaurant[];
  branches: InventoryBranch[];
}
export interface InventoryBranch {
  branchId: string;
  branchName: string;
  restaurantId: string;
  restaurantName: string;
  canReadInventory: boolean;
  canRecordMovements: boolean;
  canCorrectCounts: boolean;
  recordableItems: RecordableItem[];
}
export interface RecordableItem extends ItemOption {
  baseUnit: Unit;
  units: LineUnit[];
}
export interface Balance {
  inventoryItemId: string;
  name: string;
  baseUnit: Omit<Unit, 'dimension'>;
  onHandBaseQuantity: string;
  availableBaseQuantity: string;
}
export interface Movement {
  inventoryMovementId: string;
  branchId: string;
  inventoryItemId: string;
  movementType: string;
  direction: 'Inbound' | 'Outbound';
  enteredQuantity: string;
  enteredUnitOfMeasureId: string;
  baseQuantity: string;
  reasonCode: string;
  reasonText: string | null;
  inventoryTransferLineId: string | null;
  occurredAtUtc: string;
  actorUserId: string;
}
export interface MovementPage {
  items: Movement[];
  nextCursor: string | null;
}
export type InventoryTransferStatus = 'Draft' | 'InTransit' | 'Received' | 'Cancelled';
export interface InventoryTransfer {
  inventoryTransferId: string;
  sourceBranchId: string;
  destinationBranchId: string;
  status: InventoryTransferStatus;
  reasonCode: string;
  reasonText: string | null;
  version: string;
  createdAtUtc: string;
  createdByUserId: string;
  dispatchedAtUtc: string | null;
  dispatchedByUserId: string | null;
  receivedAtUtc: string | null;
  receivedByUserId: string | null;
  cancelledAtUtc: string | null;
  cancelledByUserId: string | null;
}
export interface InventoryTransferLine {
  inventoryTransferLineId: string;
  inventoryItemId: string;
  requestedBaseQuantity: string;
  dispatchedBaseQuantity: string | null;
  receivedBaseQuantity: string | null;
  discrepancyCode: string | null;
  discrepancyText: string | null;
}
export interface InventoryTransferHistory {
  fromStatus: InventoryTransferStatus | null;
  toStatus: InventoryTransferStatus;
  changedAtUtc: string;
  changedByUserId: string;
  reasonCode: string;
  reasonText: string | null;
}
export interface InventoryTransferPage {
  items: InventoryTransfer[];
  nextCursor: string | null;
}
export interface InventoryTransferDetail {
  transfer: InventoryTransfer;
  lines: InventoryTransferLine[];
  history: InventoryTransferHistory[];
}
export interface Tracking {
  trackingMode: 'NotTracked' | 'DirectStock' | 'RecipeTracked';
  directInventoryItemId: string | null;
  version: string | null;
}
export interface Recipe {
  inventoryRecipeId: string;
  versionNumber: number;
  version: string;
  name: string;
  status: 'Draft' | 'Active' | 'Inactive';
}
export interface Line {
  inventoryItemId: string;
  unitOfMeasureId: string;
  quantity: string;
  displayOrder: number | null;
}

export function positive(value: string, factor = false, existing = false) {
  const pattern = factor
    ? existing
      ? /^(0|[1-9]\d{0,9})([.,]\d{1,9})?$/
      : /^(0|[1-9]\d{0,9})([.,]\d{1,6})?$/
    : /^(0|[1-9]\d{0,12})([.,]\d{1,6})?$/;
  return pattern.test(value) && /[1-9]/.test(value);
}

@Injectable({ providedIn: 'root' })
export class InventoryApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  root(org: string) {
    return `${environment.apiBaseUrl}/api/organizations/${org}`;
  }

  // Keep SQL decimal tokens as text, including historical conversion factors with scale 9.
  private read<T>(url: string, options?: { params: HttpParams }) {
    return this.http.get(url, { ...options, responseType: 'text' }).pipe(
      map(
        (text) =>
          JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
            if (
              (key === 'quantity' ||
                key === 'baseQuantityPerUnit' ||
                key === 'onHandBaseQuantity' ||
                key === 'availableBaseQuantity' ||
                key === 'enteredQuantity' ||
                key === 'baseQuantity' ||
                key === 'requestedBaseQuantity' ||
                key === 'dispatchedBaseQuantity' ||
                key === 'receivedBaseQuantity') &&
              typeof value === 'number'
            ) {
              const scale = key === 'baseQuantityPerUnit' ? 9 : 6;
              if (!context?.source && value >= 2 ** (scale === 6 ? 33 : 23))
                throw new Error('El navegador no admite esta precisión decimal.');
              const [whole, fraction] = (context?.source ?? value.toFixed(scale)).split('.');
              const digits = fraction?.replace(/0+$/, '');
              return digits ? `${whole}.${digits}` : whole;
            }
            return value;
          }) as T,
      ),
    );
  }
  context(org: string) {
    return this.read<InventoryContext>(`${this.root(org)}/inventory/context`);
  }
  balances(url: string) {
    return this.read<Balance[]>(`${url}/balances`);
  }
  movements(url: string, itemId: string, cursor?: string) {
    let params = new HttpParams().set('limit', 50);
    if (cursor) params = params.set('cursor', cursor);
    return this.read<MovementPage>(`${url}/items/${itemId}/movements`, { params });
  }
  recordMovement(url: string, body: string) {
    return this.save(`${url}/movements`, body, true);
  }
  transfers(url: string, cursor?: string) {
    let params = new HttpParams().set('limit', 50);
    if (cursor) params = params.set('cursor', cursor);
    return this.read<InventoryTransferPage>(`${url}/transfers`, { params });
  }
  transfer(url: string, id: string) {
    return this.read<InventoryTransferDetail>(`${url}/transfers/${id}`);
  }
  createTransfer(url: string, body: string) {
    return this.save<InventoryTransfer>(`${url}/transfers`, body, true);
  }
  editTransferLines(url: string, id: string, body: string) {
    return this.save<InventoryTransfer>(`${url}/transfers/${id}/lines`, body);
  }
  transitionTransfer(
    url: string,
    id: string,
    action: 'cancel' | 'dispatch' | 'receive',
    body: string,
  ) {
    return this.save<InventoryTransfer>(`${url}/transfers/${id}/${action}`, body, true);
  }
  product(url: string) {
    return forkJoin({
      tracking: this.http.get<Tracking>(`${url}/tracking`),
      recipes: this.http.get<Recipe[]>(`${url}/recipes`),
    });
  }
  detail(url: string) {
    return this.read<{ recipe: Recipe; lines: Line[] }>(url);
  }

  save<T = unknown>(url: string, body: object | string, create = false) {
    const options = { headers: { 'Content-Type': 'application/json' } };
    return this.auth
      .refreshAntiforgeryToken()
      .pipe(
        switchMap(() =>
          create ? this.http.post<T>(url, body, options) : this.http.put<T>(url, body, options),
        ),
      );
  }
  conversion(url: string, id: string, factor: string, active: boolean, edit: boolean) {
    if (!positive(factor, true, edit)) throw new Error('Factor inválido.');
    const field = edit ? `"isActive":${active}` : `"unitOfMeasureId":${JSON.stringify(id)}`;
    return this.save(
      edit ? `${url}/${id}` : url,
      `{${field},"baseQuantityPerUnit":${factor.replace(',', '.')}}`,
      !edit,
    );
  }
  lines(url: string, version: string, lines: Line[]) {
    const rows = lines.map(({ inventoryItemId, unitOfMeasureId, quantity, displayOrder }) => {
      if (!positive(quantity)) throw new Error('Cantidad inválida.');
      return `{"inventoryItemId":${JSON.stringify(inventoryItemId)},"unitOfMeasureId":${JSON.stringify(unitOfMeasureId)},"quantity":${quantity.replace(',', '.')},"displayOrder":${JSON.stringify(displayOrder)}}`;
    });
    return this.save<Recipe>(
      `${url}/lines`,
      `{"expectedVersion":${JSON.stringify(version)},"lines":[${rows.join(',')}]}`,
    );
  }
}
