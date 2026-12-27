import { describe, expect, it } from 'vitest';
import { EffectivePermissionGrant } from '../auth/auth-api.service';
import { CASH_PERMISSIONS, hasCashAccess } from './cash.guard';

function grant(permissionKey: string): EffectivePermissionGrant {
  return { permissionKey, scopeType: 'Branch', resourceId: 'branch' };
}

describe('hasCashAccess', () => {
  it.each(CASH_PERMISSIONS)('accepts effective %s permission', (permission) => {
    expect(hasCashAccess([grant(permission)])).toBe(true);
  });

  it('does not substitute unrelated permissions', () => {
    expect(hasCashAccess([grant('tables.read'), grant('payments.record')])).toBe(false);
  });
});
