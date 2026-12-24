import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { SessionService } from '../auth/session.service';
import { RoleAssignmentsComponent } from './role-assignments.component';
import { RoleEditorComponent } from './role-editor.component';
import { RolesPageComponent } from './roles-page.component';
import { OrganizationRole, RoleAdminContext, RoleAssignment } from './roles-api.service';

const BASE = `${environment.apiBaseUrl}/api/organizations/org-1`;
const ASSIGNMENTS = `${BASE}/memberships/member-1/role-assignments`;

const context: RoleAdminContext = {
  memberships: [
    { membershipId: 'member-1', displayName: 'Ana', email: 'ana@example.test' },
    { membershipId: 'member-2', displayName: 'Luis', email: 'luis@example.test' },
  ],
  restaurants: [{ restaurantId: 'rest-1', name: 'Centro' }],
  branches: [{ branchId: 'branch-1', restaurantId: 'rest-1', name: 'Norte' }],
  permissions: [
    { permissionKey: 'orders.create', moduleCode: 'orders', description: 'Crear', isP1: false },
    {
      permissionKey: 'delivery.orders.read',
      moduleCode: 'delivery',
      description: 'Consultar domicilios',
      isP1: true,
    },
  ],
};
const cashier: OrganizationRole = {
  roleId: 'role-1',
  code: 'cashier',
  name: 'Cajero',
  description: null,
  clonedFromTemplateId: null,
  allowedScopeMask: 12,
  permissionKeys: ['orders.create'],
};
const template = {
  roleTemplateId: 'template-1',
  code: 'kitchen',
  name: 'Cocina',
  description: null,
  allowedScopeMask: 8,
  permissionKeys: ['orders.create'],
};
const assignment: RoleAssignment = {
  assignmentId: 'assignment-1',
  membershipId: 'member-1',
  roleId: 'role-1',
  roleCode: 'cashier',
  scopeType: 'Branch',
  restaurantId: null,
  branchId: 'branch-1',
  assignedAtUtc: '2026-12-24T00:00:00',
};

describe('roles administration', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const session = TestBed.inject(SessionService);
    session.organizations.set([
      { organizationId: 'org-1', legalName: 'Legal', commercialName: 'Comercial' },
    ]);
    session.selectOrganization('org-1');
  });

  afterEach(() => http.verify());

  function flushAntiforgery(): void {
    http
      .expectOne(`${environment.apiBaseUrl}/api/auth/antiforgery`)
      .flush({ requestToken: 'fresh-token' });
  }

  function text(fixture: ComponentFixture<unknown>): string {
    return (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');
  }

  describe('RolesPageComponent', () => {
    async function createPage(roles: OrganizationRole[] = [cashier]) {
      const fixture = TestBed.createComponent(RolesPageComponent);
      fixture.detectChanges();
      http.expectOne(`${BASE}/role-admin-context`).flush(context);
      http.expectOne(`${BASE}/role-templates`).flush([template]);
      http.expectOne(`${BASE}/roles`).flush(roles);
      await fixture.whenStable();
      return fixture;
    }

    it('loads the selected organization and shows its roles', async () => {
      const fixture = await createPage();

      expect(text(fixture)).toContain('Comercial');
      expect(text(fixture)).toContain('Cajero');
      expect(text(fixture)).toContain('Restaurante, Sucursal');
    });

    it('shows an empty state when there are no roles', async () => {
      expect(text(await createPage([]))).toContain('La organización no tiene roles.');
    });

    it.each([
      [401, 'Tu sesión terminó. Inicia sesión nuevamente.'],
      [403, 'No tienes permiso para realizar esta acción en la organización.'],
      [404, 'ya no está disponible'],
      [500, 'No se pudo completar la operación. Inténtalo nuevamente.'],
    ])('explains a %i load failure and allows retrying', async (status, message) => {
      const fixture = TestBed.createComponent(RolesPageComponent);
      fixture.detectChanges();
      const requests = ['role-templates', 'roles', 'role-admin-context'].map((path) =>
        http.expectOne(`${BASE}/${path}`),
      );
      requests[2].flush({ detail: 'internal detail' }, { status, statusText: 'Error' });
      await fixture.whenStable();

      expect(text(fixture)).toContain(message);
      expect(text(fixture)).not.toContain('internal detail');

      fixture.componentInstance.load();
      for (const path of ['role-admin-context', 'role-templates', 'roles']) {
        http.expectOne(`${BASE}/${path}`).flush(path === 'role-admin-context' ? context : []);
      }
      await fixture.whenStable();
      expect(fixture.componentInstance.loadError()).toBeNull();
    });

    it('clones a template with a fresh antiforgery token and adds the returned role', async () => {
      const fixture = await createPage();
      fixture.componentInstance.cloneTemplate(template);
      flushAntiforgery();
      const request = http.expectOne(`${BASE}/roles/clone`);
      expect(request.request.body).toEqual({ roleTemplateId: 'template-1' });
      expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('fresh-token');
      expect(request.request.withCredentials).toBe(true);
      request.flush({ ...template, roleId: 'role-2', clonedFromTemplateId: 'template-1' });
      await fixture.whenStable();

      expect(fixture.componentInstance.roles().map((role) => role.roleId)).toEqual([
        'role-1',
        'role-2',
      ]);
      expect(text(fixture)).toContain('Plantilla clonada.');
    });

    it('keeps the edited form after a conflict and stores the API response on success', async () => {
      const fixture = await createPage();
      fixture.componentInstance.openEditor(cashier);
      await fixture.whenStable();
      const element = fixture.nativeElement as HTMLElement;
      const name = element.querySelector<HTMLInputElement>('input[formControlName="name"]')!;
      name.value = 'Cajero nocturno';
      name.dispatchEvent(new Event('input'));
      const submit = () => element.querySelector('form')!.dispatchEvent(new Event('submit'));

      submit();
      flushAntiforgery();
      const conflict = http.expectOne(`${BASE}/roles/role-1`);
      expect(conflict.request.method).toBe('PUT');
      expect(conflict.request.body).toEqual({
        code: 'cashier',
        name: 'Cajero nocturno',
        description: null,
        allowedScopeMask: 12,
        permissionKeys: ['orders.create'],
      });
      conflict.flush(
        { error: 'La organización ya tiene un rol con ese código.' },
        { status: 409, statusText: 'Conflict' },
      );
      await fixture.whenStable();

      expect(element.querySelector('[role="alert"]')!.textContent).toBe(
        'La organización ya tiene un rol con ese código.',
      );
      expect(element.querySelector<HTMLInputElement>('input[formControlName="name"]')!.value).toBe(
        'Cajero nocturno',
      );
      expect(fixture.componentInstance.roles()).toEqual([cashier]);

      submit();
      flushAntiforgery();
      const saved = { ...cashier, name: 'Nombre desde API', permissionKeys: [] };
      http.expectOne(`${BASE}/roles/role-1`).flush(saved);
      await fixture.whenStable();

      expect(fixture.componentInstance.editor()).toBeNull();
      expect(fixture.componentInstance.roles()).toEqual([saved]);
      expect(text(fixture)).toContain('Nombre desde API');
    });
  });

  describe('RoleEditorComponent', () => {
    it('requires name, code and scope, then emits the combined definition', async () => {
      const fixture = TestBed.createComponent(RoleEditorComponent);
      fixture.componentRef.setInput('permissions', context.permissions);
      const saved = vi.fn();
      fixture.componentInstance.saved.subscribe(saved);
      await fixture.whenStable();

      fixture.componentInstance.submit();
      await fixture.whenStable();
      expect(saved).not.toHaveBeenCalled();
      expect(text(fixture)).toContain('Selecciona al menos un ámbito.');
      const fields = [...(fixture.nativeElement as HTMLElement).querySelectorAll('input')];
      const focusedField = () => fields.indexOf(document.activeElement as HTMLInputElement);
      expect(focusedField()).toBe(0);

      fixture.componentInstance.form.patchValue({ code: 'waiter', name: 'Mesero' });
      await fixture.whenStable();
      fixture.componentInstance.submit();
      expect(focusedField()).toBe(2);

      fixture.componentInstance.form.setValue({
        code: ' waiter ',
        name: ' Mesero ',
        description: ' ',
        scopes: { Organization: true, Restaurant: false, Branch: true },
      });
      fixture.componentInstance.togglePermission('orders.create', true);
      fixture.componentInstance.togglePermission('delivery.orders.read', true);
      fixture.componentInstance.togglePermission('delivery.orders.read', false);
      fixture.componentInstance.submit();

      expect(saved).toHaveBeenCalledExactlyOnceWith({
        code: 'waiter',
        name: 'Mesero',
        description: null,
        allowedScopeMask: 10,
        permissionKeys: ['orders.create'],
      });
    });

    it('groups permissions by module and marks only the P1 ones', async () => {
      const fixture = TestBed.createComponent(RoleEditorComponent);
      fixture.componentRef.setInput('permissions', context.permissions);
      await fixture.whenStable();

      const groups = [
        ...(fixture.nativeElement as HTMLElement).querySelectorAll('.permission-groups fieldset'),
      ];
      expect(groups.map((group) => group.querySelector('legend')!.textContent)).toEqual([
        'Domicilios',
        'Pedidos',
      ]);
      expect(groups.map((group) => group.querySelector('.p1') !== null)).toEqual([true, false]);
    });
  });

  describe('RoleAssignmentsComponent', () => {
    async function createAssignments(current: RoleAssignment[] = []) {
      const fixture = TestBed.createComponent(RoleAssignmentsComponent);
      fixture.componentRef.setInput('organizationId', 'org-1');
      fixture.componentRef.setInput('context', context);
      fixture.componentRef.setInput('roles', [cashier]);
      await fixture.whenStable();
      fixture.componentInstance.selectMembership('member-1');
      http.expectOne(ASSIGNMENTS).flush(current);
      await fixture.whenStable();
      return fixture;
    }

    it('discards the response of a previously selected person', async () => {
      const fixture = await createAssignments();
      fixture.componentInstance.selectMembership('member-1');
      const stale = http.expectOne(ASSIGNMENTS);
      fixture.componentInstance.selectMembership('member-2');
      http.expectOne(`${BASE}/memberships/member-2/role-assignments`).flush([]);

      expect(stale.cancelled).toBe(true);
      expect(fixture.componentInstance.assignments()).toEqual([]);
    });

    it('offers only scopes in the role mask and sends one matching resource id', async () => {
      const fixture = await createAssignments();
      const component = fixture.componentInstance;
      component.form.controls.roleId.setValue('role-1');
      await fixture.whenStable();
      expect(component.allowedScopes().map((scope) => scope.type)).toEqual([
        'Restaurant',
        'Branch',
      ]);

      component.form.controls.scopeType.setValue('Restaurant');
      await fixture.whenStable();
      component.form.controls.resourceId.setValue('rest-1');
      component.form.controls.scopeType.setValue('Branch');
      await fixture.whenStable();
      expect(component.form.controls.resourceId.value).toBeNull();
      component.grant();
      http.expectNone(`${environment.apiBaseUrl}/api/auth/antiforgery`);

      component.form.controls.resourceId.setValue('branch-1');
      component.grant();
      flushAntiforgery();
      const request = http.expectOne({ method: 'POST', url: ASSIGNMENTS });
      expect(request.request.body).toEqual({
        roleId: 'role-1',
        scopeType: 'Branch',
        restaurantId: null,
        branchId: 'branch-1',
      });
      request.flush(assignment);
      http.expectOne({ method: 'GET', url: ASSIGNMENTS }).flush([assignment]);
      await fixture.whenStable();

      expect(text(fixture)).toContain('Rol asignado.');
      expect(text(fixture)).toContain('Sucursal: Norte (Centro)');
      expect(component.form.getRawValue()).toEqual({
        roleId: null,
        scopeType: null,
        resourceId: null,
      });
    });

    it('keeps the grant form after a conflict', async () => {
      const fixture = await createAssignments();
      const component = fixture.componentInstance;
      component.form.controls.roleId.setValue('role-1');
      component.form.controls.scopeType.setValue('Restaurant');
      await fixture.whenStable();
      component.form.controls.resourceId.setValue('rest-1');
      component.grant();
      flushAntiforgery();
      http
        .expectOne({ method: 'POST', url: ASSIGNMENTS })
        .flush(
          { error: 'La asignación idéntica ya existe.' },
          { status: 409, statusText: 'Conflict' },
        );
      await fixture.whenStable();

      expect(text(fixture)).toContain('La asignación idéntica ya existe.');
      expect(component.form.getRawValue()).toEqual({
        roleId: 'role-1',
        scopeType: 'Restaurant',
        resourceId: 'rest-1',
      });
    });

    it('revokes only after confirmation and reloads from the API', async () => {
      const fixture = await createAssignments([assignment]);
      const open = vi.spyOn(TestBed.inject(MatDialog), 'open');
      const clickRevoke = () =>
        (fixture.nativeElement as HTMLElement)
          .querySelector<HTMLButtonElement>('button[aria-label^="Revocar Cajero"]')!
          .click();

      open.mockReturnValue({ afterClosed: () => of(false) } as never);
      clickRevoke();
      http.expectNone(`${environment.apiBaseUrl}/api/auth/antiforgery`);

      open.mockReturnValue({ afterClosed: () => of(true) } as never);
      clickRevoke();
      flushAntiforgery();
      http
        .expectOne({ method: 'DELETE', url: `${ASSIGNMENTS}/assignment-1` })
        .flush(null, { status: 204, statusText: 'No Content' });
      http.expectOne({ method: 'GET', url: ASSIGNMENTS }).flush([]);
      await fixture.whenStable();

      expect(text(fixture)).toContain('Asignación revocada.');
      expect(text(fixture)).toContain('Esta persona no tiene roles asignados.');
    });

    it('flags assignments whose scope was removed from the role', async () => {
      const fixture = await createAssignments([assignment]);
      expect(text(fixture)).not.toContain('Sin efecto');

      fixture.componentRef.setInput('roles', [{ ...cashier, allowedScopeMask: 4 }]);
      await fixture.whenStable();
      expect(text(fixture)).toContain('Sin efecto: el rol ya no admite este ámbito.');
    });
  });
});
