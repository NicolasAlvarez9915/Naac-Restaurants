import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import { SessionService } from '../auth/session.service';
import { CashApiService, CashRestaurant, CashSession } from './cash-api.service';

const AMOUNT_PATTERN = /^(0|[1-9]\d{0,16})([.,]\d{1,2})?$/;
const MOVEMENT_REASONS = [
  'PETTY_CASH_EXPENSE',
  'CASH_IN',
  'CASH_OUT',
  'CHANGE_FUND',
  'CORRECTION',
  'OTHER',
] as const;
const DIFFERENCE_REASONS = [
  'COUNTING_ERROR',
  'CHANGE_GIVEN',
  'UNRECORDED_CASH_IN',
  'UNRECORDED_CASH_OUT',
  'CASH_DAMAGE_OR_COUNTERFEIT',
  'OTHER',
] as const;

function validAmount(value: string, allowZero: boolean): boolean {
  if (!AMOUNT_PATTERN.test(value.trim())) return false;
  return allowZero || cents(value) > 0n;
}

function cents(value: string): bigint {
  const [whole, fraction = ''] = value.trim().replace(',', '.').split('.');
  return BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'));
}

function amountFromCents(value: bigint): string {
  const absolute = value < 0n ? -value : value;
  return `${absolute / 100n}.${(absolute % 100n).toString().padStart(2, '0')}`;
}

interface PendingCashMovement {
  restaurantId: string;
  branchId: string;
  cashSessionId: string;
  payload: {
    direction: 'In' | 'Out';
    reasonCode: string;
    amount: string;
    reasonText: string | null;
    idempotencyKey: string;
  };
}

@Component({
  imports: [
    MatButtonModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    ReactiveFormsModule,
    RouterLink,
  ],
  selector: 'app-cash-page',
  styleUrl: './cash-page.component.scss',
  templateUrl: './cash-page.component.html',
})
export class CashPageComponent {
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly api = inject(CashApiService);
  private readonly destroyRef = inject(DestroyRef);
  private contextRequestId = 0;
  private sessionRequestId = 0;
  private movementIdempotencyKey = crypto.randomUUID();
  private pendingMovement: PendingCashMovement | null = null;

  readonly session = inject(SessionService);
  readonly loadingContext = signal(true);
  readonly loadingSession = signal(false);
  readonly saving = signal(false);
  readonly movementOutcomeUnknown = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly restaurants = signal<CashRestaurant[]>([]);
  readonly selectedRestaurantId = signal('');
  readonly selectedBranchId = signal('');
  readonly currentSession = signal<CashSession | null>(null);
  readonly countedAmount = signal('');

  readonly openingForm = this.formBuilder.group({
    openingAmount: ['', [Validators.required, Validators.pattern(AMOUNT_PATTERN)]],
  });
  readonly movementForm = this.formBuilder.group({
    direction: ['Out' as 'In' | 'Out', Validators.required],
    reasonCode: ['PETTY_CASH_EXPENSE', Validators.required],
    amount: ['', [Validators.required, Validators.pattern(AMOUNT_PATTERN)]],
    reasonText: [''],
  });
  readonly closingForm = this.formBuilder.group({
    countedAmount: ['', [Validators.required, Validators.pattern(AMOUNT_PATTERN)]],
    differenceReasonCode: [''],
    differenceReasonText: [''],
  });

  readonly movementReasons = MOVEMENT_REASONS;
  readonly differenceReasons = DIFFERENCE_REASONS;
  readonly organizationId = this.session.selectedOrganizationId() ?? '';
  readonly selectedRestaurant = computed(() =>
    this.restaurants().find((item) => item.restaurantId === this.selectedRestaurantId()) ?? null,
  );
  readonly selectedBranch = computed(() =>
    this.selectedRestaurant()?.branches.find((item) => item.branchId === this.selectedBranchId()) ?? null,
  );
  readonly organizationName = computed(() => {
    const organization = this.session.organizations().find(
      (item) => item.organizationId === this.session.selectedOrganizationId(),
    );
    return organization?.commercialName || organization?.legalName || '';
  });
  readonly closeHasDifference = computed(() => {
    const summary = this.currentSession();
    const counted = this.countedAmount();
    if (!summary || !validAmount(counted, true)) return null;
    return cents(counted) !== cents(summary.expectedAmount);
  });
  readonly absoluteDifference = computed(() => {
    const summary = this.currentSession();
    const counted = this.countedAmount();
    if (!summary || !validAmount(counted, true)) return '';
    return amountFromCents(cents(counted) - cents(summary.expectedAmount));
  });

  constructor() {
    this.loadOrganizationContext();
  }

  loadOrganizationContext(): void {
    const requestId = ++this.contextRequestId;
    this.loadingContext.set(true);
    this.error.set('');
    this.api.context(this.organizationId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (restaurants) => {
        if (requestId !== this.contextRequestId) return;
        this.restaurants.set(restaurants);
        const firstRestaurant = restaurants.find((item) => item.branches.length > 0);
        const firstBranch = firstRestaurant?.branches[0];
        this.loadingContext.set(false);
        if (!firstRestaurant || !firstBranch) {
          this.selectedRestaurantId.set('');
          this.selectedBranchId.set('');
          this.currentSession.set(null);
          return;
        }
        this.chooseBranch(firstRestaurant.restaurantId, firstBranch.branchId);
      },
      error: (error: unknown) => {
        if (requestId !== this.contextRequestId) return;
        this.loadingContext.set(false);
        this.error.set(this.readError(error));
      },
    });
  }

  selectRestaurant(restaurantId: string): void {
    if (this.saving()) return;
    const restaurant = this.restaurants().find((item) => item.restaurantId === restaurantId);
    const branch = restaurant?.branches[0];
    if (restaurant && branch) this.chooseBranch(restaurantId, branch.branchId);
  }

  selectBranch(branchId: string): void {
    const restaurant = this.selectedRestaurant();
    if (!restaurant?.branches.some((item) => item.branchId === branchId) || this.saving()) return;
    this.chooseBranch(restaurant.restaurantId, branchId);
  }

  refreshSession(): void {
    this.loadSession();
  }

  openCashSession(): void {
    const branch = this.selectedBranch();
    const amount = this.normalizeAmount(this.openingForm.controls.openingAmount.value);
    if (!branch?.canOpen || this.currentSession() || this.saving()) return;
    if (!validAmount(amount, true)) {
      this.error.set('Ingresa una base inicial en COP, no negativa y con máximo dos decimales.');
      return;
    }

    this.beginMutation();
    this.api.openSession(this.organizationId, this.selectedRestaurantId(), branch.branchId, amount)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.saving.set(false);
          this.openingForm.reset({ openingAmount: '' });
          this.notice.set('Caja abierta.');
          this.loadSession(false);
        },
        error: (error: unknown) => this.finishWithError(error),
      });
  }

  recordMovement(): void {
    if (this.pendingMovement) {
      this.submitMovement(this.pendingMovement);
      return;
    }

    const branch = this.selectedBranch();
    const summary = this.currentSession();
    const form = this.movementForm.getRawValue();
    const amount = this.normalizeAmount(form.amount);
    const reasonText = form.reasonText.trim();
    if (!branch?.canRecordMovement || !summary || this.saving()) return;
    if (!validAmount(amount, false)) {
      this.error.set('Ingresa un importe positivo en COP con máximo dos decimales.');
      return;
    }
    if (form.reasonCode === 'OTHER' && !reasonText) {
      this.error.set('OTHER requiere una descripción.');
      return;
    }
    if (reasonText.length > 500) {
      this.error.set('La descripción admite hasta 500 caracteres.');
      return;
    }

    const operation = {
      restaurantId: this.selectedRestaurantId(),
      branchId: branch.branchId,
      cashSessionId: summary.cashSessionId,
      payload: {
        direction: form.direction,
        reasonCode: form.reasonCode,
        amount,
        reasonText: reasonText || null,
        idempotencyKey: this.movementIdempotencyKey,
      },
    };
    this.submitMovement(operation);
  }

  private submitMovement(operation: PendingCashMovement): void {
    this.beginMutation();
    this.api.recordMovement(
      this.organizationId,
      operation.restaurantId,
      operation.branchId,
      operation.cashSessionId,
      operation.payload,
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false);
        this.pendingMovement = null;
        this.movementOutcomeUnknown.set(false);
        this.movementForm.reset({
          direction: 'Out',
          reasonCode: 'PETTY_CASH_EXPENSE',
          amount: '',
          reasonText: '',
        });
        this.movementIdempotencyKey = crypto.randomUUID();
        this.notice.set('Movimiento registrado.');
        this.loadSession(false);
      },
      error: (error: unknown) => {
        this.saving.set(false);
        if (error instanceof HttpErrorResponse && error.status === 0) {
          this.pendingMovement = operation;
          this.movementOutcomeUnknown.set(true);
          this.error.set('No se confirmó el resultado del movimiento. Reintenta sin cambiar sucursal ni datos.');
          return;
        }
        this.pendingMovement = null;
        this.movementOutcomeUnknown.set(false);
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.notice.set('La caja cambió o la clave ya tuvo resultado. Se actualizó el saldo; revisa antes de reintentar.');
          this.loadSession(false);
        }
        this.error.set(this.readError(error));
      },
    });
  }

  closeCashSession(): void {
    const branch = this.selectedBranch();
    const summary = this.currentSession();
    const form = this.closingForm.getRawValue();
    const countedAmount = this.normalizeAmount(form.countedAmount);
    const reasonText = form.differenceReasonText.trim();
    if (!branch || !summary || this.saving()) return;
    if (!validAmount(countedAmount, true)) {
      this.error.set('Ingresa un efectivo contado en COP, no negativo y con máximo dos decimales.');
      return;
    }

    const hasDifference = cents(countedAmount) !== cents(summary.expectedAmount);
    if (hasDifference && !branch.canCloseWithDifference) {
      this.error.set('No tienes permiso para cerrar caja con diferencia.');
      return;
    }
    if (!hasDifference && !branch.canClose) {
      this.error.set('No tienes permiso para cerrar caja con el valor exacto.');
      return;
    }
    if (hasDifference && !form.differenceReasonCode) {
      this.error.set('Selecciona el motivo de la diferencia.');
      return;
    }
    if (hasDifference && form.differenceReasonCode === 'OTHER' && !reasonText) {
      this.error.set('OTHER requiere una descripción.');
      return;
    }
    if (reasonText.length > 500) {
      this.error.set('La descripción admite hasta 500 caracteres.');
      return;
    }

    this.beginMutation();
    this.api.closeSession(
      this.organizationId,
      this.selectedRestaurantId(),
      branch.branchId,
      summary.cashSessionId,
      {
        countedAmount,
        differenceReasonCode: hasDifference ? form.differenceReasonCode : null,
        differenceReasonText: hasDifference ? reasonText || null : null,
        expectedVersion: summary.version,
      },
    ).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false);
        this.currentSession.set(null);
        this.closingForm.reset({
          countedAmount: '',
          differenceReasonCode: '',
          differenceReasonText: '',
        });
        this.countedAmount.set('');
        this.notice.set('Caja cerrada.');
      },
      error: (error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.notice.set('Hubo actividad concurrente. Se recargó el saldo y la versión; revisa los datos antes de volver a cerrar.');
          this.loadSession(false);
        }
        this.finishWithError(error);
      },
    });
  }

  formatCop(value: string): string {
    if (!validAmount(value, true)) return '$ 0,00';
    const total = cents(value);
    const whole = (total / 100n).toString().replace(/\B(?=(\d{3})+(?!\d))/g, '.');
    const fraction = (total % 100n).toString().padStart(2, '0');
    return `$ ${whole},${fraction}`;
  }

  reasonLabel(code: string): string {
    return code.replaceAll('_', ' ').toLowerCase();
  }

  private chooseBranch(restaurantId: string, branchId: string): void {
    this.selectedRestaurantId.set(restaurantId);
    this.selectedBranchId.set(branchId);
    this.currentSession.set(null);
    this.countedAmount.set('');
    this.error.set('');
    this.notice.set('');
    this.loadSession();
  }

  private loadSession(clearMessages = true): void {
    const requestId = ++this.sessionRequestId;
    const branch = this.selectedBranch();
    if (clearMessages) {
      this.error.set('');
      this.notice.set('');
    }
    this.currentSession.set(null);
    if (!branch) {
      this.loadingSession.set(false);
      return;
    }
    this.loadingSession.set(true);
    this.api.session(this.organizationId, this.selectedRestaurantId(), branch.branchId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (session) => {
          if (requestId !== this.sessionRequestId) return;
          this.currentSession.set(session);
          this.loadingSession.set(false);
        },
        error: (error: unknown) => {
          if (requestId !== this.sessionRequestId) return;
          this.loadingSession.set(false);
          this.error.set(this.readError(error));
        },
      });
  }

  private beginMutation(): void {
    this.saving.set(true);
    this.error.set('');
    this.notice.set('');
  }

  private finishWithError(error: unknown): void {
    this.saving.set(false);
    this.error.set(this.readError(error));
  }

  private normalizeAmount(value: string): string {
    return value.trim().replace(',', '.');
  }

  private readError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 0) return 'No se pudo conectar con el servidor. Inténtalo nuevamente.';
      if (error.status === 403) return 'No tienes permiso para esta operación.';
      if (error.status === 404) return 'La sucursal o sesión de caja ya no está disponible.';
      if (error.status === 409) return 'La caja cambió. Se actualizaron los datos; revisa antes de reintentar.';
      if (error.status === 400) return 'La solicitud no es válida. Revisa los datos e inténtalo nuevamente.';
      return 'No se pudo completar la operación. Inténtalo nuevamente.';
    }
    return 'No se pudo completar la operación. Inténtalo nuevamente.';
  }
}
