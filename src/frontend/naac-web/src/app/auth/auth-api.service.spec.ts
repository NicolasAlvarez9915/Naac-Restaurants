import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../environments/environment';
import { apiCredentialsInterceptor } from './api-credentials.interceptor';
import { AuthApiService, OrganizationRegistrationPayload } from './auth-api.service';

describe('AuthApiService organization registration', () => {
  let service: AuthApiService;
  let http: HttpTestingController;
  const authRoot = `${environment.apiBaseUrl}/api/auth`;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiCredentialsInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    service = TestBed.inject(AuthApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('creates an organization directly with the C3 payload and a fresh antiforgery token', () => {
    const payload: OrganizationRegistrationPayload = {
      email: null,
      displayName: null,
      password: null,
      legalName: 'Owner Foods',
      commercialName: null,
      taxIdentifier: null,
      timeZoneId: 'America/Bogota',
    };

    service.createOrganizationRegistration(payload).subscribe();
    http.expectOne(`${authRoot}/antiforgery`).flush({ requestToken: 'registration-token' });
    const request = http.expectOne(`${authRoot}/organization-registrations`);

    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual(payload);
    expect(request.request.headers.get('X-XSRF-TOKEN')).toBe('registration-token');
    expect(request.request.withCredentials).toBe(true);
    request.flush({
      organizationId: 'org-1',
      legalName: 'Owner Foods',
      commercialName: null,
      timeZoneId: 'America/Bogota',
    });
  });
});
