import { Component, OnChanges, inject, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { tap } from 'rxjs';
import { CatalogRequest } from '../catalog/catalog-request';
import {
  InventoryBranch,
  InventoryContext,
  InventoryTransfer,
  InventoryTransferDetail,
  InventoryTransferLine,
  InventoryTransferStatus,
  InventoryApiService,
  positive,
} from './inventory-api.service';

interface TransferDraftLine {
  inventoryItemId: string;
  quantity: string;
}

interface ReceiptDraftLine {
  inventoryTransferLineId: string;
  inventoryItemId: string;
  dispatchedBaseQuantity: string | null;
  receivedBaseQuantity: string;
  discrepancyCode: string;
  discrepancyText: string;
}

type TransferReasonCode = 'RESTOCK' | 'REBALANCE' | 'PREPARATION' | 'OTHER';
type DiscrepancyCode = 'SHORTAGE' | 'DAMAGE' | 'EXCESS' | 'OTHER';

const transferReasons: TransferReasonCode[] = ['RESTOCK', 'REBALANCE', 'PREPARATION', 'OTHER'];
const discrepancyCodes: DiscrepancyCode[] = ['SHORTAGE', 'DAMAGE', 'EXCESS', 'OTHER'];
const statusLabels: Record<InventoryTransferStatus, string> = {
  Draft: 'Borrador',
  InTransit: 'En tránsito',
  Received: 'Recibida',
  Cancelled: 'Cancelada',
};

function normalized(value: string) {
  return value.replace(',', '.');
}

function nonNegative(value: string) {
  return /^(0|[1-9]\d{0,12})([.,]\d{1,6})?$/.test(value);
}

function micros(value: string): bigint | undefined {
  if (!nonNegative(value)) return undefined;
  const [whole, fraction = ''] = normalized(value).split('.');
  return BigInt(whole) * 1_000_000n + BigInt((fraction + '000000').slice(0, 6));
}

@Component({
  selector: 'app-inventory-transfers',
  imports: [FormsModule, MatButtonModule],
  styleUrl: '../catalog/catalog.scss',
  templateUrl: './inventory-transfers.component.html',
})
export class InventoryTransfersComponent implements OnChanges {
  readonly branch = input.required<InventoryBranch>();
  readonly context = input.required<InventoryContext>();
  readonly url = input.required<string>();
  readonly listRequest = new CatalogRequest();
  readonly detailRequest = new CatalogRequest();
  readonly request = new CatalogRequest();
  private readonly api = inject(InventoryApiService);

  readonly transferReasons = transferReasons;
  readonly discrepancyCodes = discrepancyCodes;
  transfers: InventoryTransfer[] = [];
  nextCursor: string | null = null;
  selectedTransferId = '';
  detail?: InventoryTransferDetail;
  creating = false;
  editingLines = false;
  receiving = false;
  destinationBranchId = '';
  reasonCode: TransferReasonCode = 'RESTOCK';
  reasonText = '';
  draftLines: TransferDraftLine[] = [];
  receiptLines: ReceiptDraftLine[] = [];
  conflictAwaitingReview = false;
  conflictDetailReady = false;
  private scope = '';

  ngOnChanges() {
    const branch = this.branch();
    const scope = [
      this.url(),
      branch.branchId,
      branch.canReadInventory,
      branch.canRecordMovements,
    ].join(':');
    if (scope === this.scope) return;
    this.scope = scope;
    this.transfers = [];
    this.nextCursor = null;
    this.selectedTransferId = '';
    this.detail = undefined;
    this.resetForms();
    this.conflictAwaitingReview = false;
    this.conflictDetailReady = false;
    for (const request of [this.listRequest, this.detailRequest, this.request]) {
      request.error.set('');
      request.notice.set('');
    }
    if (this.canReadTransfers) this.loadTransfers();
  }

  get canReadTransfers() {
    return this.branch().canReadInventory || this.branch().canRecordMovements;
  }
  get destinationOptions() {
    return this.context().branches.filter(
      (branch) => branch.canRecordMovements && branch.branchId !== this.branch().branchId,
    );
  }
  get canCreate() {
    return this.branch().canRecordMovements && this.destinationOptions.length > 0;
  }
  get currentTransfer() {
    return this.detail?.transfer;
  }
  get sourceBranch() {
    const id = this.currentTransfer?.sourceBranchId;
    return this.context().branches.find((branch) => branch.branchId === id);
  }
  get destinationBranch() {
    const id = this.currentTransfer?.destinationBranchId;
    return this.context().branches.find((branch) => branch.branchId === id);
  }
  get bothEndsCanRecord() {
    return !!this.sourceBranch?.canRecordMovements && !!this.destinationBranch?.canRecordMovements;
  }
  get canEditDraft() {
    return (
      this.currentTransfer?.status === 'Draft' &&
      this.currentTransfer.sourceBranchId === this.branch().branchId &&
      this.branch().canRecordMovements &&
      this.bothEndsCanRecord
    );
  }
  get canReceiveTransfer() {
    return (
      this.currentTransfer?.status === 'InTransit' &&
      this.currentTransfer.destinationBranchId === this.branch().branchId &&
      this.branch().canRecordMovements &&
      this.bothEndsCanRecord
    );
  }
  get hasUnsavedForm() {
    const createDirty =
      this.creating &&
      (!!this.destinationBranchId ||
        this.reasonCode !== 'RESTOCK' ||
        !!this.reasonText ||
        this.draftLines.some((line) => !!line.inventoryItemId || !!line.quantity));
    return createDirty || this.editingLines || this.receiving;
  }

  canLeave() {
    if (this.request.busy()) return false;
    return (
      !this.hasUnsavedForm ||
      confirm('¿Cambiar de sucursal y descartar los cambios de la transferencia?')
    );
  }

  loadTransfers(cursor?: string) {
    if (!this.canReadTransfers) return;
    this.listRequest.load(this.api.transfers(this.url(), cursor), (page) => {
      this.transfers = cursor ? [...this.transfers, ...page.items] : page.items;
      this.nextCursor = page.nextCursor;
    });
  }
  nextPage() {
    if (this.nextCursor && !this.listRequest.busy()) this.loadTransfers(this.nextCursor);
  }
  openTransfer(id: string) {
    if (!this.canReadTransfers || !this.canLeave()) return;
    this.resetForms();
    this.conflictAwaitingReview = false;
    this.conflictDetailReady = false;
    this.request.error.set('');
    this.request.notice.set('');
    this.selectedTransferId = id;
    this.detail = undefined;
    this.loadDetail();
  }
  private loadDetail() {
    if (!this.canReadTransfers || !this.selectedTransferId) return;
    this.detailRequest.load(this.api.transfer(this.url(), this.selectedTransferId), (detail) => {
      this.detail = detail;
      if (this.conflictAwaitingReview) this.conflictDetailReady = true;
    });
  }
  beginCreate() {
    if (!this.canCreate || this.request.busy()) return;
    this.resetForms();
    this.creating = true;
    this.reasonCode = 'RESTOCK';
    this.draftLines = [{ inventoryItemId: '', quantity: '' }];
    this.request.error.set('');
  }
  cancelCreate() {
    if (this.hasUnsavedForm && !confirm('¿Descartar el borrador de transferencia sin guardar?'))
      return;
    this.resetForms();
  }
  addDraftLine() {
    this.draftLines.push({ inventoryItemId: '', quantity: '' });
  }
  removeDraftLine(index: number) {
    this.draftLines.splice(index, 1);
  }
  chooseDraftItem(line: TransferDraftLine, id: string) {
    line.inventoryItemId = id;
  }
  private validDraftLines() {
    return (
      this.draftLines.length > 0 &&
      this.draftLines.every(
        (line) =>
          this.branch().recordableItems.some(
            (item) => item.inventoryItemId === line.inventoryItemId,
          ) && positive(line.quantity),
      ) &&
      new Set(this.draftLines.map((line) => line.inventoryItemId)).size === this.draftLines.length
    );
  }
  private validReason() {
    return (
      transferReasons.includes(this.reasonCode) &&
      this.reasonText.length <= 500 &&
      (this.reasonCode !== 'OTHER' || !!this.reasonText.trim())
    );
  }
  validCreate() {
    return (
      this.creating &&
      this.canCreate &&
      this.destinationOptions.some((branch) => branch.branchId === this.destinationBranchId) &&
      this.validReason() &&
      this.validDraftLines()
    );
  }
  createTransfer() {
    if (!this.validCreate() || this.request.busy()) return;
    const rows = this.draftLines
      .map(
        (line) =>
          `{"inventoryItemId":${JSON.stringify(line.inventoryItemId)},"requestedBaseQuantity":${normalized(line.quantity)}}`,
      )
      .join(',');
    const body =
      `{"destinationBranchId":${JSON.stringify(this.destinationBranchId)},` +
      `"reasonCode":${JSON.stringify(this.reasonCode)},` +
      `"reasonText":${JSON.stringify(this.reasonText.trim() || null)},` +
      `"lines":[${rows}]}`;
    this.request.save(
      this.api
        .createTransfer(this.url(), body)
        .pipe(tap((transfer) => (this.selectedTransferId = transfer.inventoryTransferId))),
      () => {
        this.resetForms();
        this.loadTransfers();
        this.loadDetail();
      },
    );
  }

  startEditLines() {
    if (!this.canEditDraft || !this.detail || this.request.busy()) return;
    this.request.error.set('');
    this.draftLines = this.detail.lines.map((line) => ({
      inventoryItemId: line.inventoryItemId,
      quantity: line.requestedBaseQuantity,
    }));
    this.editingLines = true;
  }
  discardLineEdit() {
    if (!this.editingLines || confirm('¿Descartar los cambios de líneas?')) {
      this.editingLines = false;
      this.draftLines = [];
    }
  }
  editLines() {
    const transfer = this.currentTransfer;
    if (
      !transfer ||
      !this.canEditDraft ||
      !this.editingLines ||
      !this.validDraftLines() ||
      this.request.busy() ||
      this.conflictAwaitingReview
    )
      return;
    const rows = this.draftLines
      .map(
        (line) =>
          `{"inventoryItemId":${JSON.stringify(line.inventoryItemId)},"requestedBaseQuantity":${normalized(line.quantity)}}`,
      )
      .join(',');
    const body = `{"expectedVersion":${JSON.stringify(transfer.version)},"lines":[${rows}]}`;
    this.saveVersioned(
      this.api.editTransferLines(this.url(), transfer.inventoryTransferId, body),
      () => {
        this.editingLines = false;
        this.draftLines = [];
        this.reloadSelected();
      },
    );
  }
  cancelTransfer() {
    this.runDraftAction('cancel');
  }
  dispatchTransfer() {
    this.runDraftAction('dispatch');
  }
  private runDraftAction(action: 'cancel' | 'dispatch') {
    const transfer = this.currentTransfer;
    if (!transfer || !this.canEditDraft || this.request.busy() || this.conflictAwaitingReview)
      return;
    const body = `{"expectedVersion":${JSON.stringify(transfer.version)}}`;
    this.saveVersioned(
      this.api.transitionTransfer(this.url(), transfer.inventoryTransferId, action, body),
      () => this.reloadSelected(),
    );
  }

  startReceiving() {
    if (!this.canReceiveTransfer || !this.detail || this.request.busy()) return;
    this.request.error.set('');
    this.receiptLines = this.detail.lines.map((line) => ({
      inventoryTransferLineId: line.inventoryTransferLineId,
      inventoryItemId: line.inventoryItemId,
      dispatchedBaseQuantity: line.dispatchedBaseQuantity,
      receivedBaseQuantity: line.dispatchedBaseQuantity ?? '',
      discrepancyCode: '',
      discrepancyText: '',
    }));
    this.receiving = true;
  }
  receivedDiffers(line: ReceiptDraftLine) {
    const entered = micros(line.receivedBaseQuantity);
    const dispatched =
      line.dispatchedBaseQuantity === null ? undefined : micros(line.dispatchedBaseQuantity);
    return entered !== undefined && dispatched !== undefined && entered !== dispatched;
  }
  validReceiptLine(line: ReceiptDraftLine) {
    if (
      line.dispatchedBaseQuantity === null ||
      !nonNegative(line.receivedBaseQuantity) ||
      line.discrepancyText.length > 500
    )
      return false;
    if (!this.receivedDiffers(line)) return true;
    return (
      discrepancyCodes.includes(line.discrepancyCode as DiscrepancyCode) &&
      (line.discrepancyCode !== 'OTHER' || !!line.discrepancyText.trim())
    );
  }
  validReceipt() {
    return (
      this.receiving &&
      this.canReceiveTransfer &&
      !!this.detail &&
      this.receiptLines.length === this.detail.lines.length &&
      this.receiptLines.every((line) => this.validReceiptLine(line)) &&
      new Set(this.receiptLines.map((line) => line.inventoryTransferLineId)).size ===
        this.detail.lines.length
    );
  }
  cancelReceiving() {
    if (!this.receiving || confirm('¿Descartar los datos de recepción?')) {
      this.receiving = false;
      this.receiptLines = [];
    }
  }
  receiveTransfer() {
    const transfer = this.currentTransfer;
    if (!transfer || !this.validReceipt() || this.request.busy() || this.conflictAwaitingReview)
      return;
    const rows = this.receiptLines
      .map((line) => {
        const differs = this.receivedDiffers(line);
        const code = differs ? line.discrepancyCode || null : null;
        const text = differs ? line.discrepancyText.trim() || null : null;
        return (
          `{"inventoryTransferLineId":${JSON.stringify(line.inventoryTransferLineId)},` +
          `"receivedBaseQuantity":${normalized(line.receivedBaseQuantity)},` +
          `"discrepancyCode":${JSON.stringify(code)},` +
          `"discrepancyText":${JSON.stringify(text)}}`
        );
      })
      .join(',');
    const body = `{"expectedVersion":${JSON.stringify(transfer.version)},"lines":[${rows}]}`;
    this.saveVersioned(
      this.api.transitionTransfer(this.url(), transfer.inventoryTransferId, 'receive', body),
      () => {
        this.receiving = false;
        this.receiptLines = [];
        this.reloadSelected();
      },
    );
  }

  reviewConflict() {
    if (this.detail && this.conflictDetailReady) {
      this.conflictAwaitingReview = false;
      this.conflictDetailReady = false;
    }
  }
  private saveVersioned(
    request: ReturnType<InventoryApiService['editTransferLines']>,
    done: () => void,
  ) {
    this.request.save(
      request,
      () => {
        this.conflictAwaitingReview = false;
        this.conflictDetailReady = false;
        done();
      },
      () => {
        this.conflictAwaitingReview = true;
        this.conflictDetailReady = false;
        this.loadDetail();
        return 'Se recargó el estado actual. Revísalo antes de volver a intentar.';
      },
    );
  }
  private reloadSelected() {
    this.loadTransfers();
    this.loadDetail();
  }
  private resetForms() {
    this.creating = false;
    this.editingLines = false;
    this.receiving = false;
    this.destinationBranchId = '';
    this.reasonCode = 'RESTOCK';
    this.reasonText = '';
    this.draftLines = [];
    this.receiptLines = [];
  }

  branchName(id: string) {
    const branch = this.context().branches.find((item) => item.branchId === id);
    return branch ? `${branch.restaurantName} · ${branch.branchName}` : id;
  }
  itemName(id: string) {
    const item = this.context().items.find((entry) => entry.inventoryItemId === id);
    if (item) return item.name;
    for (const branch of this.context().branches) {
      const option = branch.recordableItems.find((entry) => entry.inventoryItemId === id);
      if (option) return option.name;
    }
    return id;
  }
  baseUnitLabel(id: string) {
    const option = this.branch().recordableItems.find((item) => item.inventoryItemId === id);
    const unit =
      option?.baseUnit ??
      this.context().items.find((item) => item.inventoryItemId === id)?.baseUnit;
    return unit ? `${unit.name} (${unit.symbol})` : '';
  }
  statusLabel(status: InventoryTransferStatus) {
    return statusLabels[status] ?? status;
  }
  localDate(value: string) {
    return new Date(value).toLocaleString();
  }
  transferLineName(line: InventoryTransferLine) {
    return this.itemName(line.inventoryItemId);
  }
}
