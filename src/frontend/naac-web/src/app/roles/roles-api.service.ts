import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export type RoleScopeType = 'Organization' | 'Restaurant' | 'Branch';

export interface RoleAdminMembership {
  membershipId: string;
  displayName: string;
  email: string;
}

export interface RoleAdminRestaurant {
  restaurantId: string;
  name: string;
}

export interface RoleAdminBranch {
  branchId: string;
  restaurantId: string;
  name: string;
}

export interface RoleAdminPermission {
  permissionKey: string;
  moduleCode: string;
  description: string;
  isP1: boolean;
}

export interface RoleAdminContext {
  memberships: RoleAdminMembership[];
  restaurants: RoleAdminRestaurant[];
  branches: RoleAdminBranch[];
  permissions: RoleAdminPermission[];
}

export interface RoleDefinition {
  code: string;
  name: string;
  description: string | null;
  allowedScopeMask: number;
  permissionKeys: string[];
}

export interface RoleTemplate extends RoleDefinition {
  roleTemplateId: string;
}

export interface OrganizationRole extends RoleDefinition {
  roleId: string;
  clonedFromTemplateId: string | null;
}

export interface RoleGrant {
  roleId: string;
  scopeType: RoleScopeType;
  restaurantId: string | null;
  branchId: string | null;
}

export interface RoleAssignment extends RoleGrant {
  assignmentId: string;
  membershipId: string;
  roleCode: string;
  assignedAtUtc: string;
}

@Injectable({ providedIn: 'root' })
export class RolesApiService {
  private readonly http = inject(HttpClient);
  private readonly authApi = inject(AuthApiService);

  getContext(organizationId: string) {
    return this.http.get<RoleAdminContext>(`${this.url(organizationId)}/role-admin-context`);
  }

  getTemplates(organizationId: string) {
    return this.http.get<RoleTemplate[]>(`${this.url(organizationId)}/role-templates`);
  }

  getRoles(organizationId: string) {
    return this.http.get<OrganizationRole[]>(`${this.url(organizationId)}/roles`);
  }

  cloneTemplate(organizationId: string, roleTemplateId: string) {
    return this.withAntiforgery(() =>
      this.http.post<OrganizationRole>(`${this.url(organizationId)}/roles/clone`, {
        roleTemplateId,
      }),
    );
  }

  createRole(organizationId: string, definition: RoleDefinition) {
    return this.withAntiforgery(() =>
      this.http.post<OrganizationRole>(`${this.url(organizationId)}/roles`, definition),
    );
  }

  updateRole(organizationId: string, roleId: string, definition: RoleDefinition) {
    return this.withAntiforgery(() =>
      this.http.put<OrganizationRole>(`${this.url(organizationId)}/roles/${roleId}`, definition),
    );
  }

  getAssignments(organizationId: string, membershipId: string) {
    return this.http.get<RoleAssignment[]>(this.assignmentsUrl(organizationId, membershipId));
  }

  grantRole(organizationId: string, membershipId: string, grant: RoleGrant) {
    return this.withAntiforgery(() =>
      this.http.post<RoleAssignment>(this.assignmentsUrl(organizationId, membershipId), grant),
    );
  }

  revokeRole(organizationId: string, membershipId: string, assignmentId: string) {
    return this.withAntiforgery(() =>
      this.http.delete<void>(
        `${this.assignmentsUrl(organizationId, membershipId)}/${assignmentId}`,
      ),
    );
  }

  // The token only lives in memory, so it is missing after a page reload.
  private withAntiforgery<T>(request: () => Observable<T>): Observable<T> {
    return this.authApi.refreshAntiforgeryToken().pipe(switchMap(request));
  }

  private url(organizationId: string): string {
    return `${environment.apiBaseUrl}/api/organizations/${organizationId}`;
  }

  private assignmentsUrl(organizationId: string, membershipId: string): string {
    return `${this.url(organizationId)}/memberships/${membershipId}/role-assignments`;
  }
}
