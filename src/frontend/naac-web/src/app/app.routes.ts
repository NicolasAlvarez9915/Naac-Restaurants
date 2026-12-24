import { Routes } from '@angular/router';
import { anonymousGuard, authenticatedGuard } from './auth/auth.guards';
import { managementGuard } from './organization-management/management.guard';
import { roleAdminGuard } from './roles/role-admin.guard';

export const routes: Routes = [
  {
    path: 'login',
    canActivate: [anonymousGuard],
    loadComponent: () =>
      import('./auth/login-page.component').then((module) => module.LoginPageComponent),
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
