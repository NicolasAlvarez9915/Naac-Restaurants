import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from '../auth/api-credentials.interceptor';
import { PlatformApiService } from './platform-api.service';

const api = `${environment.apiBaseUrl}/api`;

describe('PlatformApiService', () => {
  let service: PlatformApiService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    service = TestBed.inject(PlatformApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('loads global permissions and cities without tenant identifiers', () => {
    service.effectivePermissions().subscribe();
    const permissions = http.expectOne(`${api}/auth/platform/effective-permissions`);
    expect(permissions.request.method).toBe('GET');
    permissions.flush(['cities.manage']);

    service.cities({ countryCode: 'CO', status: 'Active', search: 'Bogotá' }).subscribe();
    const cities = http.expectOne((request) =>
      request.url === `${api}/platform/cities`
      && request.params.get('countryCode') === 'CO'
      && request.params.get('status') === 'Active'
      && request.params.get('search') === 'Bogotá',
    );
    expect(cities.request.method).toBe('GET');
    expect(cities.request.withCredentials).toBe(true);
    cities.flush([]);
  });

  it('filters global audit events and preserves pagination parameters', () => {
    service.auditEvents({
      actionCode: 'CITY_UPDATED',
      subjectType: 'City',
      subjectId: 'city-1',
      fromUtc: '2026-01-01T00:00:00.000Z',
      toUtc: '2026-01-02T00:00:00.000Z',
      page: 2,
      pageSize: 25,
    }).subscribe();
    const request = http.expectOne((req) => req.url === `${api}/platform/audit-events`);

    expect(request.request.params.get('actionCode')).toBe('CITY_UPDATED');
    expect(request.request.params.get('subjectType')).toBe('City');
    expect(request.request.params.get('subjectId')).toBe('city-1');
    expect(request.request.params.get('fromUtc')).toBe('2026-01-01T00:00:00.000Z');
    expect(request.request.params.get('toUtc')).toBe('2026-01-02T00:00:00.000Z');
    expect(request.request.params.get('page')).toBe('2');
    expect(request.request.params.get('pageSize')).toBe('25');
    request.flush({ page: 2, pageSize: 25, totalCount: 30, items: [] });
  });

  it('refreshes antiforgery before creating, editing, and changing city status', () => {
    const payload = {
      countryCode: 'CO',
      departmentName: 'Cundinamarca',
      name: 'Bogotá',
      officialCode: null,
    };
    const write = (url: string, method: string) => {
      http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'platform-token' });
      const request = http.expectOne({ url, method });
      expect(request.request.withCredentials).toBe(true);
      expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('platform-token');
      return request;
    };

    service.createCity(payload).subscribe();
    const create = write(`${api}/platform/cities`, 'POST');
    expect(create.request.body).toEqual(payload);
    create.flush({});

    service.updateCity('city-1', payload).subscribe();
    const edit = write(`${api}/platform/cities/city-1`, 'PUT');
    expect(edit.request.body).toEqual(payload);
    edit.flush({});

    service.changeCityStatus('city-1', 'Inactive').subscribe();
    const status = write(`${api}/platform/cities/city-1/status`, 'PUT');
    expect(status.request.body).toEqual({ status: 'Inactive' });
    status.flush({});
  });

  it('loads organization summaries and editable organization details', () => {
    service.organizations().subscribe();
    const list = http.expectOne(`${api}/platform/organizations`);
    expect(list.request.method).toBe('GET');
    expect(list.request.withCredentials).toBe(true);
    list.flush([]);

    service.organization('organization-1').subscribe();
    const details = http.expectOne(`${api}/platform/organizations/organization-1`);
    expect(details.request.method).toBe('GET');
    details.flush({});
  });

  it('refreshes antiforgery before organization and owner-invitation mutations', () => {
    const write = (url: string, method: string, body?: unknown) => {
      http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'organizations-token' });
      const request = http.expectOne({ url, method });
      expect(request.request.withCredentials).toBe(true);
      expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('organizations-token');
      if (body !== undefined) expect(request.request.body).toEqual(body);
      return request;
    };
    const organizationPayload = {
      legalName: 'Naac Foods S.A.S.',
      commercialName: 'Naac Foods',
      taxIdentifier: '900123456',
      timeZoneId: 'America/Bogota',
    };

    service.createOrganization(organizationPayload).subscribe();
    write(`${api}/platform/organizations`, 'POST', organizationPayload).flush({});

    service.updateOrganizationSettings('organization-1', organizationPayload).subscribe();
    write(
      `${api}/platform/organizations/organization-1/settings`,
      'PUT',
      organizationPayload,
    ).flush({});

    service.changeOrganizationStatus('organization-1', 'Suspended').subscribe();
    write(
      `${api}/platform/organizations/organization-1/status`,
      'PUT',
      { status: 'Suspended' },
    ).flush({});

    const invitationPayload = { email: 'owner@example.test', displayName: 'Owner' };
    service.createOwnerInvitation('organization-1', invitationPayload).subscribe();
    write(
      `${api}/platform/organizations/organization-1/owner-invitations`,
      'POST',
      invitationPayload,
    ).flush({
      invitationId: 'owner-invitation-1',
      ...invitationPayload,
      createdAtUtc: '2026-01-01T00:00:00Z',
      expiresAtUtc: '2026-01-03T00:00:00Z',
      status: 'Created',
      acceptanceUrl: 'http://localhost:4200/platform/accept-organization-owner-invitation?token=one-time',
    });

    service.revokeOwnerInvitation('organization-1', 'owner-invitation-1').subscribe();
    write(
      `${api}/platform/organizations/organization-1/owner-invitations/owner-invitation-1`,
      'DELETE',
    ).flush(null);

    service.acceptOwnerInvitation('one-time', { password: 'secret' }).subscribe();
    write(
      `${api}/auth/organization-owner-invitations/one-time/accept`,
      'POST',
      { password: 'secret' },
    ).flush(null);
  });

  it('loads owner invitations and encodes the token in public requests', () => {
    service.ownerInvitations('organization-1').subscribe();
    const list = http.expectOne(
      `${api}/platform/organizations/organization-1/owner-invitations`,
    );
    expect(list.request.method).toBe('GET');
    list.flush([]);

    service.ownerInvitation('token with spaces').subscribe();
    const details = http.expectOne(
      `${api}/auth/organization-owner-invitations/token%20with%20spaces`,
    );
    expect(details.request.method).toBe('GET');
    details.flush({ email: 'owner@example.test', displayName: 'Owner', isValid: true });

    service.acceptOwnerInvitation('token with spaces', { password: null }).subscribe();
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'owner-accept-token' });
    const accept = http.expectOne({
      url: `${api}/auth/organization-owner-invitations/token%20with%20spaces/accept`,
      method: 'POST',
    });
    expect(accept.request.body).toEqual({ password: null });
    expect(accept.request.headers.get('X-XSRF-TOKEN')).toBe('owner-accept-token');
    accept.flush(null);
  });

  it('loads global administrators and invitations without exposing tokens', () => {
    service.administrators().subscribe();
    const administrators = http.expectOne(`${api}/platform/administrators`);
    expect(administrators.request.method).toBe('GET');
    expect(administrators.request.withCredentials).toBe(true);
    administrators.flush([]);

    service.adminInvitations().subscribe();
    const invitations = http.expectOne(`${api}/platform/admin-invitations`);
    expect(invitations.request.method).toBe('GET');
    expect(invitations.request.withCredentials).toBe(true);
    invitations.flush([]);
  });

  it('refreshes antiforgery before invitation creation, revocation, and acceptance', () => {
    const write = (url: string, method: string, body?: unknown) => {
      http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'platform-admin-token' });
      const request = http.expectOne({ url, method });
      expect(request.request.withCredentials).toBe(true);
      expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('platform-admin-token');
      if (body !== undefined) expect(request.request.body).toEqual(body);
      return request;
    };

    const createPayload = { email: 'admin@example.test', displayName: 'Admin' };
    service.createAdminInvitation(createPayload).subscribe();
    write(`${api}/platform/admin-invitations`, 'POST', createPayload).flush({
      invitationId: 'invitation-1',
      email: createPayload.email,
      displayName: createPayload.displayName,
      createdAtUtc: '2026-01-01T00:00:00Z',
      expiresAtUtc: '2026-01-03T00:00:00Z',
      status: 'Created',
      acceptanceUrl: 'http://localhost:4200/platform/accept-invitation?token=one-time',
    });

    service.revokeAdminInvitation('invitation-1').subscribe();
    write(`${api}/platform/admin-invitations/invitation-1`, 'DELETE').flush(null);

    service.revokeAdministrator('user-1').subscribe();
    write(`${api}/platform/administrators/user-1`, 'DELETE').flush(null);

    service.acceptAdminInvitation('one-time', { password: null }).subscribe();
    write(
      `${api}/auth/platform/admin-invitations/one-time/accept`,
      'POST',
      { password: null },
    ).flush(null);
  });

  it('loads a public invitation and posts the encoded token for acceptance', () => {
    service.adminInvitation('token with spaces').subscribe();
    const details = http.expectOne(
      `${api}/auth/platform/admin-invitations/token%20with%20spaces`,
    );
    expect(details.request.method).toBe('GET');
    details.flush({ email: 'admin@example.test', displayName: 'Admin', isValid: true });

    service.acceptAdminInvitation('token with spaces', { password: 'secret' }).subscribe();
    http.expectOne(`${api}/auth/antiforgery`).flush({ requestToken: 'accept-token' });
    const accept = http.expectOne({
      url: `${api}/auth/platform/admin-invitations/token%20with%20spaces/accept`,
      method: 'POST',
    });
    expect(accept.request.body).toEqual({ password: 'secret' });
    expect(accept.request.headers.get('X-XSRF-TOKEN')).toBe('accept-token');
    accept.flush(null);
  });
});
