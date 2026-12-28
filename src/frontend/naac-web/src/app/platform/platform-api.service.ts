import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export type PlatformCityStatus = 'Active' | 'Inactive';

export interface PlatformCity {
  cityId: string;
  countryCode: string;
  departmentName: string;
  name: string;
  officialCode: string | null;
  status: PlatformCityStatus;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface PlatformCityPayload {
  countryCode: string;
  departmentName: string;
  name: string;
  officialCode: string | null;
}

export interface PlatformCityFilters {
  countryCode?: string;
  status?: PlatformCityStatus;
  search?: string;
}

export interface PlatformAuditFilters {
  actionCode?: string;
  subjectType?: string;
  subjectId?: string;
  fromUtc?: string;
  toUtc?: string;
  page?: number;
  pageSize?: number;
}

export interface PlatformAuditEvent {
  auditEventId: string;
  actorUserId: string | null;
  actionCode: string;
  subjectType: string;
  subjectId: string;
  occurredAtUtc: string;
  detailsJson: string | null;
}

export interface PlatformAuditPage {
  page: number;
  pageSize: number;
  totalCount: number;
  items: PlatformAuditEvent[];
}

export interface PlatformAdministrator {
  userId: string;
  email: string;
  displayName: string;
  status: string;
  assignedAtUtc: string;
}

export type PlatformAdminInvitationStatus = 'Pending' | 'Expired' | 'Accepted' | 'Revoked';

export interface PlatformAdminInvitation {
  invitationId: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  acceptedAtUtc: string | null;
  revokedAtUtc: string | null;
  status: PlatformAdminInvitationStatus;
}

export interface PlatformAdminInvitationPayload {
  email: string;
  displayName: string;
}

export interface PlatformAdminInvitationCreated {
  invitationId: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  status: 'Created' | 'Renewed';
  acceptanceUrl: string;
}

export interface PlatformAdminInvitationDetails {
  email: string;
  displayName: string;
  isValid: boolean;
}

export interface PlatformAdminInvitationAcceptancePayload {
  password: string | null;
}

export type PlatformOrganizationStatus = 'PendingSetup' | 'Active' | 'Suspended' | 'Closed';

export interface PlatformOrganization {
  organizationId: string;
  legalName: string;
  commercialName: string | null;
  taxIdentifier?: string | null;
  timeZoneId: string;
  status: PlatformOrganizationStatus;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface PlatformOrganizationPayload {
  legalName: string;
  commercialName: string | null;
  taxIdentifier: string | null;
  timeZoneId: string;
}

export type PlatformOwnerInvitationStatus = 'Pending' | 'Expired' | 'Accepted' | 'Revoked';

export interface PlatformOwnerInvitation {
  invitationId: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  acceptedAtUtc: string | null;
  revokedAtUtc: string | null;
  status: PlatformOwnerInvitationStatus;
}

export interface PlatformOwnerInvitationPayload {
  email: string;
  displayName: string;
}

export interface PlatformOwnerInvitationCreated {
  invitationId: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  status: 'Created' | 'Renewed';
  acceptanceUrl: string;
}

export interface PlatformOwnerInvitationDetails {
  email: string;
  displayName: string;
  isValid: boolean;
}

export interface PlatformOwnerInvitationAcceptancePayload {
  password: string | null;
}

@Injectable({ providedIn: 'root' })
export class PlatformApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly authRoot = `${environment.apiBaseUrl}/api/auth/platform`;
  private readonly platformRoot = `${environment.apiBaseUrl}/api/platform`;
  private readonly adminInvitationsRoot = `${this.platformRoot}/admin-invitations`;
  private readonly acceptanceRoot = `${this.authRoot}/admin-invitations`;
  private readonly organizationsRoot = `${this.platformRoot}/organizations`;
  private readonly ownerInvitationAcceptanceRoot =
    `${environment.apiBaseUrl}/api/auth/organization-owner-invitations`;

  effectivePermissions(): Observable<string[]> {
    return this.http.get<string[]>(`${this.authRoot}/effective-permissions`);
  }

  cities(filters: PlatformCityFilters = {}): Observable<PlatformCity[]> {
    return this.http.get<PlatformCity[]>(`${this.platformRoot}/cities`, {
      params: this.toParams(filters),
    });
  }

  createCity(payload: PlatformCityPayload): Observable<PlatformCity> {
    return this.write(() =>
      this.http.post<PlatformCity>(`${this.platformRoot}/cities`, payload),
    );
  }

  updateCity(cityId: string, payload: PlatformCityPayload): Observable<PlatformCity> {
    return this.write(() =>
      this.http.put<PlatformCity>(`${this.platformRoot}/cities/${cityId}`, payload),
    );
  }

  changeCityStatus(cityId: string, status: PlatformCityStatus): Observable<PlatformCity> {
    return this.write(() =>
      this.http.put<PlatformCity>(
        `${this.platformRoot}/cities/${cityId}/status`,
        { status },
      ),
    );
  }

  organizations(): Observable<PlatformOrganization[]> {
    return this.http.get<PlatformOrganization[]>(this.organizationsRoot);
  }

  organization(organizationId: string): Observable<PlatformOrganization> {
    return this.http.get<PlatformOrganization>(
      `${this.organizationsRoot}/${encodeURIComponent(organizationId)}`,
    );
  }

  createOrganization(payload: PlatformOrganizationPayload): Observable<PlatformOrganization> {
    return this.write(() =>
      this.http.post<PlatformOrganization>(this.organizationsRoot, payload),
    );
  }

  updateOrganizationSettings(
    organizationId: string,
    payload: PlatformOrganizationPayload,
  ): Observable<PlatformOrganization> {
    return this.write(() =>
      this.http.put<PlatformOrganization>(
        `${this.organizationsRoot}/${encodeURIComponent(organizationId)}/settings`,
        payload,
      ),
    );
  }

  changeOrganizationStatus(
    organizationId: string,
    status: PlatformOrganizationStatus,
  ): Observable<PlatformOrganization> {
    return this.write(() =>
      this.http.put<PlatformOrganization>(
        `${this.organizationsRoot}/${encodeURIComponent(organizationId)}/status`,
        { status },
      ),
    );
  }

  ownerInvitations(organizationId: string): Observable<PlatformOwnerInvitation[]> {
    return this.http.get<PlatformOwnerInvitation[]>(
      `${this.organizationsRoot}/${encodeURIComponent(organizationId)}/owner-invitations`,
    );
  }

  createOwnerInvitation(
    organizationId: string,
    payload: PlatformOwnerInvitationPayload,
  ): Observable<PlatformOwnerInvitationCreated> {
    return this.write(() =>
      this.http.post<PlatformOwnerInvitationCreated>(
        `${this.organizationsRoot}/${encodeURIComponent(organizationId)}/owner-invitations`,
        payload,
      ),
    );
  }

  revokeOwnerInvitation(organizationId: string, invitationId: string): Observable<void> {
    return this.write(() =>
      this.http.delete<void>(
        `${this.organizationsRoot}/${encodeURIComponent(organizationId)}`
          + `/owner-invitations/${encodeURIComponent(invitationId)}`,
      ),
    );
  }

  auditEvents(filters: PlatformAuditFilters = {}): Observable<PlatformAuditPage> {
    return this.http.get<PlatformAuditPage>(`${this.platformRoot}/audit-events`, {
      params: this.toParams(filters),
    });
  }

  administrators(): Observable<PlatformAdministrator[]> {
    return this.http.get<PlatformAdministrator[]>(`${this.platformRoot}/administrators`);
  }

  adminInvitations(): Observable<PlatformAdminInvitation[]> {
    return this.http.get<PlatformAdminInvitation[]>(this.adminInvitationsRoot);
  }

  createAdminInvitation(
    payload: PlatformAdminInvitationPayload,
  ): Observable<PlatformAdminInvitationCreated> {
    return this.write(() =>
      this.http.post<PlatformAdminInvitationCreated>(this.adminInvitationsRoot, payload),
    );
  }

  revokeAdminInvitation(invitationId: string): Observable<void> {
    return this.write(() =>
      this.http.delete<void>(`${this.adminInvitationsRoot}/${encodeURIComponent(invitationId)}`),
    );
  }

  revokeAdministrator(userId: string): Observable<void> {
    return this.write(() =>
      this.http.delete<void>(`${this.platformRoot}/administrators/${encodeURIComponent(userId)}`),
    );
  }

  adminInvitation(token: string): Observable<PlatformAdminInvitationDetails> {
    return this.http.get<PlatformAdminInvitationDetails>(
      `${this.acceptanceRoot}/${encodeURIComponent(token)}`,
    );
  }

  acceptAdminInvitation(
    token: string,
    payload: PlatformAdminInvitationAcceptancePayload,
  ): Observable<void> {
    return this.write(() =>
      this.http.post<void>(
        `${this.acceptanceRoot}/${encodeURIComponent(token)}/accept`,
        payload,
      ),
    );
  }

  ownerInvitation(token: string): Observable<PlatformOwnerInvitationDetails> {
    return this.http.get<PlatformOwnerInvitationDetails>(
      `${this.ownerInvitationAcceptanceRoot}/${encodeURIComponent(token)}`,
    );
  }

  acceptOwnerInvitation(
    token: string,
    payload: PlatformOwnerInvitationAcceptancePayload,
  ): Observable<void> {
    return this.write(() =>
      this.http.post<void>(
        `${this.ownerInvitationAcceptanceRoot}/${encodeURIComponent(token)}/accept`,
        payload,
      ),
    );
  }

  private write<T>(request: () => Observable<T>): Observable<T> {
    return this.auth.refreshAntiforgeryToken().pipe(switchMap(request));
  }

  private toParams(values: object): HttpParams {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(values)) {
      if (value !== undefined && value !== null && value !== '') {
        params = params.set(key, String(value));
      }
    }
    return params;
  }
}
