import { EffectivePermissionGrant } from '../auth/auth-api.service';
import { hasKitchenRoutingAccess } from './kitchen-routing.guard';
import { describe, expect, it } from 'vitest';

const grant = (
  permissionKey: string,
  scopeType: EffectivePermissionGrant['scopeType'],
): EffectivePermissionGrant => ({ permissionKey, scopeType, resourceId: 'resource' });

describe('kitchen routing access', () => {
  it.each(['Organization', 'Restaurant', 'Branch'] as const)(
    'accepts kitchen.routing.manage at %s scope',
    (scopeType) => {
      expect(hasKitchenRoutingAccess([grant('kitchen.routing.manage', scopeType)])).toBe(true);
    },
  );

  it('does not infer access from unrelated grants', () => {
    expect(hasKitchenRoutingAccess([grant('inventory.read', 'Organization')])).toBe(false);
    expect(hasKitchenRoutingAccess([])).toBe(false);
  });
});
