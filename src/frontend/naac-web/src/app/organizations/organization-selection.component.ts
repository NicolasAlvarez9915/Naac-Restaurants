import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { Router, RouterLink } from '@angular/router';
import { catchError, of, startWith, switchMap } from 'rxjs';
import { AuthApiService, EffectivePermissionGrant } from '../auth/auth-api.service';
import { SessionService } from '../auth/session.service';
import { hasCatalogAccess } from '../catalog/catalog.guard';
import { hasCashAccess } from '../cash/cash.guard';
import { hasInventoryAccess } from '../inventory/inventory.guard';
import { managementAccess } from '../organization-management/management.guard';
import { hasOrdersAccess } from '../orders/orders.guard';
import { ROLES_MANAGE_PERMISSION } from '../roles/role-admin.guard';
import { hasKitchenTicketsAccess } from '../kitchen/kitchen-board.guard';
import { hasKitchenRoutingAccess } from '../kitchen/kitchen-routing.guard';
import { hasTablesReadAccess } from '../tables/tables.guard';
import { PlatformApiService } from '../platform/platform-api.service';
import { CITIES_MANAGE_PERMISSION, PLATFORM_AUDIT_READ_PERMISSION } from '../platform/platform.guard';
import { ActivatedRoute } from '@angular/router';

@Component({
  imports: [MatButtonModule, RouterLink],
  selector: 'app-organization-selection',
  styleUrl: './organization-selection.component.scss',
  templateUrl: './organization-selection.component.html',
})
export class OrganizationSelectionComponent implements OnInit {
  readonly session = inject(SessionService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);
  private readonly api = inject(AuthApiService);
  private readonly platformApi = inject(PlatformApiService);
  readonly platformPermissions = signal<ReadonlySet<string>>(new Set());
  readonly platformPermissionsLoaded = signal(false);
  readonly platformAccessError = signal<string | null>(null);
  readonly canAccessPlatform = computed(() =>
    this.platformPermissions().has(CITIES_MANAGE_PERMISSION)
    || this.platformPermissions().has(PLATFORM_AUDIT_READ_PERMISSION),
  );
  readonly canRegisterAnotherOrganization = computed(() =>
    this.session.currentUser() !== null
    && this.platformPermissionsLoaded()
    && !this.canAccessPlatform(),
  );
  private readonly grants = toSignal(
    toObservable(this.session.selectedOrganizationId).pipe(
      switchMap((id) => {
        if (!id) return of([]);
        return this.api.getEffectivePermissions(id).pipe(
          catchError((error: unknown) => {
            if (!(error instanceof HttpErrorResponse && error.status === 403)) {
              this.errorMessage.set('No se pudieron consultar los permisos. Actualiza la página.');
            }
            return of([]);
          }),
          startWith([]),
        );
      }),
    ),
    { initialValue: [] as EffectivePermissionGrant[] },
  );
  readonly canManageRoles = computed(() =>
    this.grants().some(
      (grant) =>
        grant.permissionKey === ROLES_MANAGE_PERMISSION && grant.scopeType === 'Organization',
    ),
  );
  readonly canManageOrganization = computed(() => managementAccess(this.grants()).allowed);
  readonly canUseCatalog = computed(() => hasCatalogAccess(this.grants()));
  readonly canUseCash = computed(() => hasCashAccess(this.grants()));
  readonly canUseInventory = computed(() => hasInventoryAccess(this.grants()));
  readonly canUseOrders = computed(() => hasOrdersAccess(this.grants()));
  readonly canManageKitchenRouting = computed(() => hasKitchenRoutingAccess(this.grants()));
  readonly canReadKitchenTickets = computed(() => hasKitchenTicketsAccess(this.grants()));
  readonly canReadTables = computed(() => hasTablesReadAccess(this.grants()));

  ngOnInit(): void {
    this.route.queryParamMap.subscribe((params) => {
      const state = params.get('platformAccess');
      this.platformAccessError.set(
        state === 'denied'
          ? 'No tienes permisos vigentes para administrar la plataforma.'
          : state === 'unavailable'
            ? 'No se pudieron verificar los permisos de plataforma. Inténtalo nuevamente.'
            : null,
      );
    });
    this.platformApi.effectivePermissions().subscribe({
      next: (permissions) => {
        this.platformPermissions.set(new Set(permissions));
        this.platformPermissionsLoaded.set(true);
      },
      error: (error: unknown) => {
        this.platformPermissions.set(new Set());
        if (error instanceof HttpErrorResponse && error.status === 401) {
          void this.router.navigateByUrl('/login');
          return;
        }

        this.platformAccessError.set(
          error instanceof HttpErrorResponse && error.status === 403
            ? 'No se pudieron confirmar tus permisos de plataforma.'
            : 'No se pudieron cargar los permisos de plataforma.',
        );
      },
    });
    this.session.loadOrganizations().subscribe({
      next: () => this.loading.set(false),
      error: (error: unknown) => {
        this.loading.set(false);
        this.errorMessage.set(
          error instanceof HttpErrorResponse && error.status === 401
            ? 'Tu sesión terminó. Inicia sesión nuevamente.'
            : 'No se pudieron cargar tus organizaciones.',
        );
      },
    });
  }

  selectOrganization(organizationId: string): void {
    this.session.selectOrganization(organizationId);
  }

  logout(): void {
    this.session.logout().subscribe({
      next: () => void this.router.navigateByUrl('/login'),
      error: () => this.errorMessage.set('No se pudo cerrar la sesión. Inténtalo nuevamente.'),
    });
  }
}
