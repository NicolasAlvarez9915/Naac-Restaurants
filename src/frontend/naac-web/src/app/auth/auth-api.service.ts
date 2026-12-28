import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { map, switchMap, tap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AntiforgeryTokenStore } from './antiforgery-token.store';

export interface AuthenticatedSession {
  userId: string;
  email: string;
  displayName: string;
}

export interface OrganizationSummary {
  organizationId: string;
  legalName: string;
  commercialName: string | null;
}

export interface EffectivePermissionGrant {
  permissionKey: string;
  scopeType: 'Organization' | 'Restaurant' | 'Branch';
  resourceId: string;
}

export interface InitialSetupStatus {
  required: boolean;
}

export interface InitialSetupPayload {
  email: string;
  displayName: string;
  password: string;
}

export interface OrganizationRegistrationPayload {
  email: string | null;
  displayName: string | null;
  password: string | null;
  legalName: string;
  commercialName: string | null;
  taxIdentifier: string | null;
  timeZoneId: string;
}

export interface OrganizationRegistrationCreated {
  organizationId: string;
  legalName: string;
  commercialName: string | null;
  timeZoneId: string;
}

interface AntiforgeryTokenResponse {
  requestToken: string;
}

@Injectable({ providedIn: 'root' })
export class AuthApiService {
  private readonly http = inject(HttpClient);
  private readonly tokenStore = inject(AntiforgeryTokenStore);
  private readonly authUrl = `${environment.apiBaseUrl}/api/auth`;

  refreshAntiforgeryToken() {
    return this.http.get<AntiforgeryTokenResponse>(`${this.authUrl}/antiforgery`).pipe(
      tap(({ requestToken }) => {
        if (!requestToken) {
          throw new Error('La API no devolvió el token antiforgery.');
        }
        this.tokenStore.set(requestToken);
      }),
      map(() => undefined),
    );
  }

  login(credentials: { email: string; password: string }) {
    return this.http.post<void>(`${this.authUrl}/login`, credentials);
  }

  logout() {
    return this.http.post<void>(`${this.authUrl}/logout`, {});
  }

  getSession() {
    return this.http.get<AuthenticatedSession>(`${this.authUrl}/session`);
  }

  getOrganizations() {
    return this.http.get<OrganizationSummary[]>(`${this.authUrl}/organizations`);
  }

  getEffectivePermissions(organizationId: string) {
    return this.http.get<EffectivePermissionGrant[]>(
      `${this.authUrl}/organizations/${organizationId}/effective-permissions`,
    );
  }

  initialSetupStatus() {
    return this.http.get<InitialSetupStatus>(`${this.authUrl}/initial-setup`);
  }

  createInitialPlatformAdmin(payload: InitialSetupPayload) {
    return this.http.post<void>(
      `${this.authUrl}/initial-setup`,
      payload,
    );
  }

  createOrganizationRegistration(payload: OrganizationRegistrationPayload) {
    return this.refreshAntiforgeryToken().pipe(
      switchMap(() => this.http.post<OrganizationRegistrationCreated>(
        `${this.authUrl}/organization-registrations`,
        payload,
      )),
    );
  }

  clearAntiforgeryToken(): void {
    this.tokenStore.clear();
  }
}
