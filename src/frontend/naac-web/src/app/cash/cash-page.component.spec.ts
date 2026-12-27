import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionService } from '../auth/session.service';
import { CashApiService, CashRestaurant, CashSession } from './cash-api.service';
import { CashPageComponent } from './cash-page.component';

const cashSession: CashSession = {
  cashRegisterId: 'register',
  registerCode: 'MAIN',
  registerName: 'Caja principal',
  cashSessionId: 'session',
  status: 'Open',
  openingAmount: '80.00',
  totalIn: '25.00',
  totalOut: '5.00',
  expectedAmount: '100.00',
  version: 'AAECAwQFBgc=',
};

const cashContext: CashRestaurant[] = [{
  restaurantId: 'restaurant',
  name: 'Centro',
  branches: [{
    branchId: 'branch',
    name: 'Norte',
    canOpen: true,
    canRecordMovement: true,
    canClose: true,
    canCloseWithDifference: true,
  }],
}];

describe('CashPageComponent', () => {
  let fixture: ComponentFixture<CashPageComponent>;
  let api: {
    context: ReturnType<typeof vi.fn>;
    session: ReturnType<typeof vi.fn>;
    openSession: ReturnType<typeof vi.fn>;
    recordMovement: ReturnType<typeof vi.fn>;
    closeSession: ReturnType<typeof vi.fn>;
  };
  let randomUUID: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    let key = 0;
    randomUUID = vi.fn(() => `key-${++key}`);
    vi.stubGlobal('crypto', { randomUUID });
    api = {
      context: vi.fn(() => of(cashContext)),
      session: vi.fn(() => of(cashSession)),
      openSession: vi.fn(() => of({})),
      recordMovement: vi.fn(() => of({})),
      closeSession: vi.fn(() => of({})),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: CashApiService, useValue: api }],
    });
    const session = TestBed.inject(SessionService);
    session.selectedOrganizationId.set('org');
    session.organizations.set([{
      organizationId: 'org',
      legalName: 'Organización',
      commercialName: null,
    }]);
    fixture = TestBed.createComponent(CashPageComponent);
    fixture.detectChanges();
  });

  afterEach(() => vi.unstubAllGlobals());

  it('uses the authorized cash context and treats an empty session response as closed', () => {
    api.session.mockReturnValue(of(null));
    fixture.componentInstance.refreshSession();
    fixture.detectChanges();

    expect(api.context).toHaveBeenCalledWith('org');
    expect(api.session).toHaveBeenLastCalledWith('org', 'restaurant', 'branch');
    expect(fixture.nativeElement.textContent).toContain('No hay una sesión abierta');
    expect(fixture.nativeElement.textContent).toContain('Abrir caja MAIN');
  });

  it('validates opening amount and reports success only after the API accepts it', () => {
    const component = fixture.componentInstance;
    component.currentSession.set(null);
    component.openingForm.controls.openingAmount.setValue('10.001');
    component.openCashSession();
    expect(api.openSession).not.toHaveBeenCalled();

    component.openingForm.controls.openingAmount.setValue('1234,50');
    component.openCashSession();
    expect(api.openSession).toHaveBeenCalledWith('org', 'restaurant', 'branch', '1234.50');
    expect(component.notice()).toBe('Caja abierta.');

    component.currentSession.set(null);
    api.openSession.mockReturnValueOnce(throwError(() =>
      new HttpErrorResponse({ status: 403, statusText: 'Forbidden' }),
    ));
    component.openingForm.controls.openingAmount.setValue('0');
    component.openCashSession();
    expect(component.notice()).toBe('');
    expect(component.error()).toContain('No tienes permiso');
  });

  it('requires OTHER text and preserves a movement idempotency key after a network failure', () => {
    const component = fixture.componentInstance;
    component.movementForm.setValue({
      direction: 'Out',
      reasonCode: 'OTHER',
      amount: '15,25',
      reasonText: '',
    });
    component.recordMovement();
    expect(api.recordMovement).not.toHaveBeenCalled();
    expect(component.error()).toContain('OTHER requiere');

    api.recordMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of({}));
    component.movementForm.controls.reasonText.setValue('Compra menor');
    component.recordMovement();
    const firstKey = api.recordMovement.mock.calls[0][4].idempotencyKey;
    expect(api.recordMovement.mock.calls[0][4]).toMatchObject({
      amount: '15.25',
      reasonCode: 'OTHER',
      reasonText: 'Compra menor',
      idempotencyKey: firstKey,
    });
    expect(component.error()).toContain('No se confirmó el resultado');

    component.movementForm.controls.amount.setValue('50');
    component.recordMovement();
    const secondKey = api.recordMovement.mock.calls[1][4].idempotencyKey;
    expect(secondKey).toBe(firstKey);
    expect(api.recordMovement.mock.calls[1][4].amount).toBe('15.25');
    expect(component.notice()).toBe('Movimiento registrado.');
    expect(randomUUID).toHaveBeenCalledTimes(2);
  });

  it('submits exact closes without a reason and differential closes with OTHER text and current version', () => {
    const component = fixture.componentInstance;
    component.closingForm.controls.countedAmount.setValue('100');
    component.countedAmount.set('100');
    component.closeCashSession();
    expect(api.closeSession.mock.calls[0][4]).toEqual({
      countedAmount: '100',
      differenceReasonCode: null,
      differenceReasonText: null,
      expectedVersion: 'AAECAwQFBgc=',
    });
    expect(component.notice()).toBe('Caja cerrada.');

    component.currentSession.set(cashSession);
    component.closingForm.setValue({
      countedAmount: '110',
      differenceReasonCode: 'OTHER',
      differenceReasonText: '',
    });
    component.countedAmount.set('110');
    component.closeCashSession();
    expect(api.closeSession).toHaveBeenCalledOnce();
    expect(component.error()).toContain('OTHER requiere');

    component.closingForm.controls.differenceReasonText.setValue('Faltante revisado');
    component.closeCashSession();
    expect(api.closeSession.mock.calls[1][4]).toEqual({
      countedAmount: '110',
      differenceReasonCode: 'OTHER',
      differenceReasonText: 'Faltante revisado',
      expectedVersion: 'AAECAwQFBgc=',
    });
  });

  it('blocks a difference without permission and refreshes the version after a 409 close', () => {
    const component = fixture.componentInstance;
    const noDifferencePermission = structuredClone(cashContext);
    noDifferencePermission[0].branches[0].canCloseWithDifference = false;
    component.restaurants.set(noDifferencePermission);
    component.closingForm.controls.countedAmount.setValue('99');
    component.countedAmount.set('99');
    component.closeCashSession();
    expect(api.closeSession).not.toHaveBeenCalled();
    expect(component.error()).toContain('No tienes permiso');

    component.restaurants.set(cashContext);
    component.currentSession.set(cashSession);
    const updatedSession = { ...cashSession, expectedAmount: '101.00', version: 'updated-version' };
    api.closeSession.mockReturnValueOnce(throwError(() =>
      new HttpErrorResponse({ status: 409, statusText: 'Conflict' }),
    ));
    api.session.mockReturnValueOnce(of(updatedSession));
    component.closingForm.controls.countedAmount.setValue('100');
    component.countedAmount.set('100');
    component.closeCashSession();

    expect(component.currentSession()?.version).toBe('updated-version');
    expect(component.notice()).toContain('actividad concurrente');
    expect(api.closeSession).toHaveBeenCalledOnce();
  });
});
