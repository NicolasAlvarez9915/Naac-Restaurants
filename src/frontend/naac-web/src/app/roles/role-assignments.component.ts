import {
  Component,
  ElementRef,
  OnDestroy,
  computed,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  FormControl,
  FormGroup,
  FormGroupDirective,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { Subscription } from 'rxjs';
import { PermissionSummaryComponent } from './permission-summary.component';
import { RevokeConfirmation, RevokeDialogComponent } from './revoke-dialog.component';
import { roleErrorMessage, scopesFromMask } from './role-presentation';
import {
  OrganizationRole,
  RoleAdminContext,
  RoleAssignment,
  RoleScopeType,
  RolesApiService,
} from './roles-api.service';

@Component({
  imports: [
    MatButtonModule,
    MatFormFieldModule,
    MatSelectModule,
    PermissionSummaryComponent,
    ReactiveFormsModule,
  ],
  selector: 'app-role-assignments',
  styleUrl: './role-assignments.component.scss',
  templateUrl: './role-assignments.component.html',
})
export class RoleAssignmentsComponent implements OnDestroy {
  private readonly api = inject(RolesApiService);
  private readonly dialog = inject(MatDialog);
  private assignmentsRequest: Subscription | null = null;

  readonly organizationId = input.required<string>();
  readonly context = input.required<RoleAdminContext>();
  readonly roles = input.required<readonly OrganizationRole[]>();

  readonly membershipId = signal<string | null>(null);
  readonly assignments = signal<RoleAssignment[]>([]);
  readonly loading = signal(false);
  readonly loadError = signal<string | null>(null);
  readonly saving = signal(false);
  readonly actionError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);

  readonly form = new FormGroup({
    roleId: new FormControl<string | null>(null, Validators.required),
    scopeType: new FormControl<RoleScopeType | null>(null, Validators.required),
    resourceId: new FormControl<string | null>(null),
  });
  private readonly formDirective = viewChild(FormGroupDirective);
  private readonly currentHeading = viewChild<ElementRef<HTMLElement>>('currentHeading');
  private readonly selectedRoleId = toSignal(this.form.controls.roleId.valueChanges);
  readonly scopeType = toSignal(this.form.controls.scopeType.valueChanges, { initialValue: null });

  readonly membership = computed(() =>
    this.context().memberships.find((item) => item.membershipId === this.membershipId()),
  );
  readonly allowedScopes = computed(() => {
    const role = this.roles().find((item) => item.roleId === this.selectedRoleId());
    return role ? scopesFromMask(role.allowedScopeMask) : [];
  });
  readonly branchGroups = computed(() =>
    this.context()
      .restaurants.map((restaurant) => ({
        restaurant,
        branches: this.context().branches.filter(
          (branch) => branch.restaurantId === restaurant.restaurantId,
        ),
      }))
      .filter((group) => group.branches.length > 0),
  );
  readonly assignmentViews = computed(() =>
    this.assignments().map((assignment) => {
      const role = this.roles().find((item) => item.roleId === assignment.roleId);
      return {
        assignment,
        roleName: role?.name ?? assignment.roleCode,
        permissionKeys: role?.permissionKeys ?? [],
        scope: this.describeScope(assignment),
        // The API ignores assignments whose scope was later removed from the role.
        inactive:
          !!role &&
          !scopesFromMask(role.allowedScopeMask).some(
            (scope) => scope.type === assignment.scopeType,
          ),
      };
    }),
  );

  constructor() {
    effect(() => {
      const allowed = this.allowedScopes();
      const { scopeType } = this.form.controls;
      if (!allowed.some((scope) => scope.type === scopeType.value)) {
        scopeType.setValue(allowed.length === 1 ? allowed[0].type : null);
      }
    });
    effect(() => {
      const scope = this.scopeType();
      const { resourceId } = this.form.controls;
      resourceId.setValidators(
        scope === 'Restaurant' || scope === 'Branch' ? Validators.required : null,
      );
      resourceId.reset();
    });
  }

  ngOnDestroy(): void {
    this.assignmentsRequest?.unsubscribe();
  }

  selectMembership(membershipId: string): void {
    this.membershipId.set(membershipId);
    this.assignments.set([]);
    this.actionError.set(null);
    this.notice.set(null);
    this.loadAssignments();
  }

  loadAssignments(): void {
    const membershipId = this.membershipId();
    if (!membershipId) {
      return;
    }

    this.assignmentsRequest?.unsubscribe();
    this.loading.set(true);
    this.loadError.set(null);
    this.assignmentsRequest = this.api
      .getAssignments(this.organizationId(), membershipId)
      .subscribe({
        next: (assignments) => {
          this.assignments.set(assignments);
          this.loading.set(false);
        },
        error: (error: unknown) => {
          this.assignments.set([]);
          this.loading.set(false);
          this.loadError.set(roleErrorMessage(error));
        },
      });
  }

  grant(): void {
    const membershipId = this.membershipId();
    const { roleId, scopeType, resourceId } = this.form.getRawValue();
    if (this.form.invalid || !membershipId || !roleId || !scopeType || this.saving()) {
      this.form.markAllAsTouched();
      return;
    }

    this.startAction();
    this.api
      .grantRole(this.organizationId(), membershipId, {
        roleId,
        scopeType,
        restaurantId: scopeType === 'Restaurant' ? resourceId : null,
        branchId: scopeType === 'Branch' ? resourceId : null,
      })
      .subscribe({
        next: () => {
          this.formDirective()?.resetForm();
          this.finishAction(membershipId, 'Rol asignado.');
        },
        error: (error: unknown) => this.failAction(membershipId, error),
      });
  }

  confirmRevoke(assignment: RoleAssignment, roleName: string, scope: string): void {
    const membership = this.membership();
    if (!membership) {
      return;
    }

    this.dialog
      .open<RevokeDialogComponent, RevokeConfirmation, boolean>(RevokeDialogComponent, {
        data: { roleName, personName: membership.displayName, scope },
      })
      .afterClosed()
      .subscribe((confirmed) => {
        if (confirmed) {
          this.revoke(assignment);
        }
      });
  }

  private revoke({ membershipId, assignmentId }: RoleAssignment): void {
    this.startAction();
    this.api.revokeRole(this.organizationId(), membershipId, assignmentId).subscribe({
      next: () => {
        this.finishAction(membershipId, 'Asignación revocada.');
        // The button that opened the dialog disappears with the assignment.
        this.currentHeading()?.nativeElement.focus();
      },
      error: (error: unknown) => this.failAction(membershipId, error),
    });
  }

  private startAction(): void {
    this.saving.set(true);
    this.actionError.set(null);
    this.notice.set(null);
  }

  private finishAction(membershipId: string, notice: string): void {
    this.saving.set(false);
    if (this.membershipId() === membershipId) {
      this.notice.set(notice);
      this.loadAssignments();
    }
  }

  private failAction(membershipId: string, error: unknown): void {
    this.saving.set(false);
    if (this.membershipId() === membershipId) {
      this.actionError.set(roleErrorMessage(error));
    }
  }

  private describeScope({ scopeType, restaurantId, branchId }: RoleAssignment): string {
    const { restaurants, branches } = this.context();
    if (scopeType === 'Organization') {
      return 'Toda la organización';
    }

    const branch = branches.find((item) => item.branchId === branchId);
    const restaurant = restaurants.find(
      (item) => item.restaurantId === (branch?.restaurantId ?? restaurantId),
    );
    if (scopeType === 'Restaurant') {
      return restaurant ? `Restaurante: ${restaurant.name}` : 'Restaurante no disponible';
    }
    return branch && restaurant
      ? `Sucursal: ${branch.name} (${restaurant.name})`
      : 'Sucursal no disponible';
  }
}
