import {
  Component,
  ElementRef,
  OnInit,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import {
  AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ROLE_SCOPES, groupPermissions } from './role-presentation';
import { OrganizationRole, RoleAdminPermission, RoleDefinition } from './roles-api.service';

const NOT_BLANK = /\S/;

function atLeastOneScope(control: AbstractControl): ValidationErrors | null {
  return Object.values(control.value).some(Boolean) ? null : { scopeRequired: true };
}

@Component({
  imports: [
    MatButtonModule,
    MatCheckboxModule,
    MatFormFieldModule,
    MatInputModule,
    ReactiveFormsModule,
  ],
  selector: 'app-role-editor',
  styleUrl: './role-editor.component.scss',
  templateUrl: './role-editor.component.html',
})
export class RoleEditorComponent implements OnInit {
  readonly role = input<OrganizationRole | null>(null);
  readonly permissions = input.required<readonly RoleAdminPermission[]>();
  readonly saving = input(false);
  readonly errorMessage = input<string | null>(null);
  readonly saved = output<RoleDefinition>();
  readonly cancelled = output<void>();

  readonly scopes = ROLE_SCOPES;
  readonly permissionGroups = computed(() => groupPermissions(this.permissions()));
  readonly selectedKeys = signal<ReadonlySet<string>>(new Set());
  readonly form = new FormGroup({
    code: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(NOT_BLANK), Validators.maxLength(80)],
    }),
    name: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(NOT_BLANK), Validators.maxLength(120)],
    }),
    description: new FormControl('', {
      nonNullable: true,
      validators: [Validators.maxLength(300)],
    }),
    scopes: new FormGroup(
      {
        Organization: new FormControl(false, { nonNullable: true }),
        Restaurant: new FormControl(false, { nonNullable: true }),
        Branch: new FormControl(false, { nonNullable: true }),
      },
      { validators: atLeastOneScope },
    ),
  });

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  constructor() {
    afterNextRender(() => this.heading().nativeElement.focus());
  }

  ngOnInit(): void {
    const role = this.role();
    if (!role) {
      return;
    }

    this.form.patchValue({
      code: role.code,
      name: role.name,
      description: role.description ?? '',
      scopes: Object.fromEntries(
        ROLE_SCOPES.map((scope) => [scope.type, (role.allowedScopeMask & scope.mask) !== 0]),
      ),
    });
    this.selectedKeys.set(new Set(role.permissionKeys));
  }

  togglePermission(permissionKey: string, selected: boolean): void {
    this.selectedKeys.update((current) => {
      const keys = new Set(current);
      if (selected) {
        keys.add(permissionKey);
      } else {
        keys.delete(permissionKey);
      }
      return keys;
    });
  }

  submit(): void {
    if (this.form.invalid || this.saving()) {
      this.form.markAllAsTouched();
      // The submit button is far below the fields, so bring the first error into view.
      this.host.nativeElement
        .querySelector<HTMLElement>(
          'input.ng-invalid, textarea.ng-invalid, fieldset.ng-invalid input',
        )
        ?.focus();
      return;
    }

    const { code, name, description, scopes } = this.form.getRawValue();
    this.saved.emit({
      code: code.trim(),
      name: name.trim(),
      description: description.trim() || null,
      allowedScopeMask: ROLE_SCOPES.reduce(
        (mask, scope) => (scopes[scope.type] ? mask | scope.mask : mask),
        0,
      ),
      permissionKeys: [...this.selectedKeys()],
    });
  }
}
