import { Component, computed, input } from '@angular/core';
import { groupPermissions } from './role-presentation';
import { RoleAdminPermission } from './roles-api.service';

@Component({
  selector: 'app-permission-summary',
  styles: `
    dl {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(260px, 1fr));
      gap: 16px 24px;
      margin: 12px 0;
    }

    dt {
      margin-bottom: 4px;
      font-weight: 600;
    }

    dd {
      margin: 0 0 4px;
      color: #475467;
    }

    .p1 {
      margin-left: 4px;
      padding: 1px 6px;
      border-radius: 6px;
      background: #fef0c7;
      color: #7a2e0e;
      font-size: 11px;
      font-weight: 700;
    }
  `,
  template: `
    @if (groups().length === 0) {
      <p>Este rol no tiene permisos.</p>
    } @else {
      <dl>
        @for (group of groups(); track group.moduleCode) {
          <div>
            <dt>{{ group.label }}</dt>
            @for (permission of group.permissions; track permission.permissionKey) {
              <dd>
                {{ permission.description }}
                @if (permission.isP1) {
                  <span class="p1">P1</span>
                }
              </dd>
            }
          </div>
        }
      </dl>
    }
  `,
})
export class PermissionSummaryComponent {
  readonly permissionKeys = input.required<readonly string[]>();
  readonly catalog = input.required<readonly RoleAdminPermission[]>();

  readonly groups = computed(() => {
    const keys = new Set(this.permissionKeys());
    return groupPermissions(
      this.catalog().filter((permission) => keys.has(permission.permissionKey)),
    );
  });
}
