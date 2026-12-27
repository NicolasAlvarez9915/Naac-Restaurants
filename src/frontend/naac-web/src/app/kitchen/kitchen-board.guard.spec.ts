import { describe, expect, it } from 'vitest';
import { EffectivePermissionGrant } from '../auth/auth-api.service';
import { hasKitchenTicketsAccess } from './kitchen-board.guard';

function grant(permissionKey: string, scopeType: EffectivePermissionGrant['scopeType']): EffectivePermissionGrant {
  return { permissionKey, scopeType, resourceId: 'scope' };
}

describe('hasKitchenTicketsAccess', () => {
  it.each(['Organization', 'Restaurant', 'Branch'] as const)(
    'accepts kitchen.tickets.read at %s scope',
    (scopeType) => {
      expect(hasKitchenTicketsAccess([grant('kitchen.tickets.read', scopeType)])).toBe(true);
    },
  );

  it('does not substitute routing or order permissions for ticket read', () => {
    expect(hasKitchenTicketsAccess([
      grant('kitchen.routing.manage', 'Branch'),
      grant('orders.read', 'Branch'),
    ])).toBe(false);
  });
});
