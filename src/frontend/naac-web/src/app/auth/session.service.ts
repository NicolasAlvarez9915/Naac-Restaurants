import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, catchError, map, of, switchMap, tap, throwError } from 'rxjs';
import {
  AuthApiService,
  AuthenticatedSession,
  InitialSetupPayload,
  InitialSetupResponse,
  OrganizationSummary,
} from './auth-api.service';

const SELECTED_ORGANIZATION_KEY = 'naac.selectedOrganizationId';

@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly api = inject(AuthApiService);

  readonly currentUser = signal<AuthenticatedSession | null>(null);
  readonly organizations = signal<OrganizationSummary[]>([]);
  readonly selectedOrganizationId = signal<string | null>(null);

  loadSession(): Observable<AuthenticatedSession | null> {
    return this.api.getSession().pipe(
      tap((user) => this.currentUser.set(user)),
      catchError((error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401) {
          this.currentUser.set(null);
          this.organizations.set([]);
          return of(null);
        }
        return throwError(() => error);
      }),
    );
  }

  login(credentials: { email: string; password: string }): Observable<AuthenticatedSession> {
    return this.api.refreshAntiforgeryToken().pipe(
      switchMap(() => this.api.login(credentials)),
      switchMap(() => this.api.refreshAntiforgeryToken()),
      switchMap(() => this.api.getSession()),
      tap((user) => this.currentUser.set(user)),
    );
  }

  createInitialOrganization(payload: InitialSetupPayload): Observable<InitialSetupResponse> {
    return this.api.refreshAntiforgeryToken().pipe(
      switchMap(() => this.api.createInitialOrganization(payload)),
      switchMap((result) => this.api.refreshAntiforgeryToken().pipe(
        switchMap(() => this.api.getSession()),
        tap((user) => this.currentUser.set(user)),
        map(() => result),
      )),
    );
  }

  logout(): Observable<void> {
    return this.api.refreshAntiforgeryToken().pipe(
      switchMap(() => this.api.logout()),
      tap(() => {
        this.currentUser.set(null);
        this.organizations.set([]);
        this.selectedOrganizationId.set(null);
        sessionStorage.removeItem(SELECTED_ORGANIZATION_KEY);
        this.api.clearAntiforgeryToken();
      }),
    );
  }

  loadOrganizations(): Observable<OrganizationSummary[]> {
    return this.api.getOrganizations().pipe(
      tap((organizations) => {
        this.organizations.set(organizations);
        const savedId = sessionStorage.getItem(SELECTED_ORGANIZATION_KEY);
        const selected = organizations.length === 1
          ? organizations[0].organizationId
          : organizations.some((organization) => organization.organizationId === savedId)
            ? savedId
            : null;
        this.storeSelectedOrganization(selected);
      }),
    );
  }

  selectOrganization(organizationId: string): boolean {
    if (!this.organizations().some((organization) => organization.organizationId === organizationId)) {
      return false;
    }

    this.storeSelectedOrganization(organizationId);
    return true;
  }

  hasOrganizationPermission(permissionKey: string): Observable<boolean> {
    const organizationId = this.selectedOrganizationId();
    if (!organizationId) {
      return of(false);
    }

    return this.api.getEffectivePermissions(organizationId).pipe(
      map((grants) =>
        grants.some(
          (grant) => grant.permissionKey === permissionKey && grant.scopeType === 'Organization',
        ),
      ),
      catchError((error: unknown) =>
        error instanceof HttpErrorResponse && error.status === 403
          ? of(false)
          : throwError(() => error),
      ),
    );
  }

  private storeSelectedOrganization(organizationId: string | null): void {
    this.selectedOrganizationId.set(organizationId);
    if (organizationId) {
      sessionStorage.setItem(SELECTED_ORGANIZATION_KEY, organizationId);
    } else {
      sessionStorage.removeItem(SELECTED_ORGANIZATION_KEY);
    }
  }
}
