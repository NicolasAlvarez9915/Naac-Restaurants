import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthApiService } from '../auth/auth-api.service';
import { OrganizationSelectionComponent } from './organization-selection.component';

describe('OrganizationSelectionComponent', () => {
  beforeEach(() => sessionStorage.clear());

  it('offers role administration only for organizations the user can manage', async () => {
    const api = {
      getOrganizations: vi.fn(() =>
        of([
          { organizationId: 'org-1', legalName: 'Managed', commercialName: null },
          { organizationId: 'org-2', legalName: 'Member only', commercialName: null },
          { organizationId: 'org-3', legalName: 'Branch', commercialName: null },
        ]),
      ),
      getEffectivePermissions: vi.fn((organizationId: string) =>
        of(
          organizationId === 'org-1'
            ? [
                {
                  permissionKey: 'roles.manage',
                  scopeType: 'Organization',
                  resourceId: organizationId,
                },
              ]
            : organizationId === 'org-3'
              ? [{ permissionKey: 'branches.manage', scopeType: 'Branch', resourceId: 'branch-1' }]
              : [],
        ),
      ),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthApiService, useValue: api }],
    });
    const fixture = TestBed.createComponent(OrganizationSelectionComponent);
    const link = () =>
      (fixture.nativeElement as HTMLElement).querySelector('a[href="/organizations/roles"]');
    await fixture.whenStable();
    expect(link()).toBeNull();

    fixture.componentInstance.selectOrganization('org-1');
    await fixture.whenStable();
    expect(link()?.textContent).toContain('Administrar roles');

    fixture.componentInstance.selectOrganization('org-2');
    await fixture.whenStable();
    expect(link()).toBeNull();
    const management = () =>
      (fixture.nativeElement as HTMLElement).querySelector('a[href="/organizations/management"]');
    expect(management()).toBeNull();
    fixture.componentInstance.selectOrganization('org-3');
    await fixture.whenStable();
    expect(management()?.textContent).toContain('Administrar organización');
    expect(link()).toBeNull();
  });
});
