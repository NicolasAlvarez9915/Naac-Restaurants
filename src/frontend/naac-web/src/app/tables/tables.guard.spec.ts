import { describe, expect, it } from 'vitest';
import { EffectivePermissionGrant } from '../auth/auth-api.service';
import { hasTablesReadAccess } from './tables.guard';

function grant(
  permissionKey: string,
  scopeType: EffectivePermissionGrant['scopeType'],
): EffectivePermissionGrant {
  return { permissionKey, scopeType, resourceId: 'scope' };
}

describe('hasTablesReadAccess', () => {
  it.each(['Organization', 'Restaurant', 'Branch'] as const)(
    'accepts tables.read at %s scope',
    (scopeType) => {
      expect(hasTablesReadAccess([grant('tables.read', scopeType)])).toBe(true);
    },
  );

  it('does not substitute table management or order permissions for read access', () => {
    expect(
      hasTablesReadAccess([
        grant('tables.manage', 'Branch'),
        grant('orders.read', 'Organization'),
      ]),
    ).toBe(false);
  });
});
