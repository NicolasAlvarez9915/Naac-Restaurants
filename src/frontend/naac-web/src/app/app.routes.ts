import { Routes } from '@angular/router';
import { anonymousGuard, authenticatedGuard } from './auth/auth.guards';
import { catalogGuard } from './catalog/catalog.guard';
import { cashGuard } from './cash/cash.guard';
import { inventoryGuard } from './inventory/inventory.guard';
import { kitchenBoardGuard } from './kitchen/kitchen-board.guard';
import { kitchenRoutingGuard } from './kitchen/kitchen-routing.guard';
import { managementGuard } from './organization-management/management.guard';
import { ordersGuard } from './orders/orders.guard';
import { platformGuard } from './platform/platform.guard';
import { roleAdminGuard } from './roles/role-admin.guard';
import { tablesGuard } from './tables/tables.guard';

export const routes: Routes = [
  {
    path: 'initial-setup',
    loadComponent: () =>
      import('./auth/initial-setup-page.component').then(
        (module) => module.InitialSetupPageComponent,
      ),
  },
  {
    path: 'login',
    canActivate: [anonymousGuard],
    loadComponent: () =>
      import('./auth/login-page.component').then((module) => module.LoginPageComponent),
  },
  {
    path: 'organization-registration',
    loadComponent: () =>
      import('./auth/organization-registration.component').then(
        (module) => module.OrganizationRegistrationComponent,
      ),
  },
  {
    path: 'organizations/cash',
    canActivate: [authenticatedGuard, cashGuard],
    loadComponent: () =>
      import('./cash/cash-page.component').then((m) => m.CashPageComponent),
  },
  {
    path: 'organizations/tables',
    canActivate: [authenticatedGuard, tablesGuard],
    loadComponent: () =>
      import('./tables/tables-page.component').then((m) => m.TablesPageComponent),
  },
  {
    path: 'organizations/kitchen-board',
    canActivate: [authenticatedGuard, kitchenBoardGuard],
    loadComponent: () =>
      import('./kitchen/kitchen-board.component').then((m) => m.KitchenBoardComponent),
  },
  {
    path: 'organizations/kitchen',
    canActivate: [authenticatedGuard, kitchenRoutingGuard],
    loadComponent: () =>
      import('./kitchen/kitchen-routing-page.component').then((m) => m.KitchenRoutingPageComponent),
  },
  {
    path: 'organizations',
    canActivate: [authenticatedGuard],
    loadComponent: () =>
      import('./organizations/organization-selection.component').then(
        (module) => module.OrganizationSelectionComponent,
      ),
  },
  {
    path: 'platform/accept-invitation',
    loadComponent: () =>
      import('./platform/platform-invitation-acceptance.component').then(
        (module) => module.PlatformInvitationAcceptanceComponent,
      ),
  },
  {
    path: 'platform/accept-organization-owner-invitation',
    loadComponent: () =>
      import('./platform/organization-owner-invitation-acceptance.component').then(
        (module) => module.OrganizationOwnerInvitationAcceptanceComponent,
      ),
  },
  {
      path: 'platform',
      canActivate: [platformGuard],
      loadComponent: () =>
        import('./platform/platform-page.component').then((module) => module.PlatformPageComponent),
  },
  {
    path: 'organizations/inventory',
    canActivate: [authenticatedGuard, inventoryGuard],
    loadComponent: () =>
      import('./inventory/inventory-page.component').then((m) => m.InventoryPageComponent),
  },
  {
    path: 'organizations/catalog',
    canActivate: [authenticatedGuard, catalogGuard],
    loadComponent: () =>
      import('./catalog/catalog-page.component').then((m) => m.CatalogPageComponent),
  },
  {
    path: 'organizations/orders',
    canActivate: [authenticatedGuard, ordersGuard],
    loadComponent: () =>
      import('./orders/orders-page.component').then((m) => m.OrdersPageComponent),
  },
  {
    path: 'organizations/management',
    canActivate: [managementGuard],
    loadComponent: () =>
      import('./organization-management/management-page.component').then(
        (module) => module.ManagementPageComponent,
      ),
  },
  {
    path: 'organizations/roles',
    canActivate: [roleAdminGuard],
    loadComponent: () =>
      import('./roles/roles-page.component').then((module) => module.RolesPageComponent),
  },
  { path: '', pathMatch: 'full', redirectTo: 'organizations' },
  { path: '**', redirectTo: 'organizations' },
];
