import {
  Component,
  ElementRef,
  Injector,
  OnInit,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatTabsModule } from '@angular/material/tabs';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { PermissionSummaryComponent } from './permission-summary.component';
import { RoleAssignmentsComponent } from './role-assignments.component';
import { RoleEditorComponent } from './role-editor.component';
import { describeScopes, roleErrorMessage } from './role-presentation';
import {
  OrganizationRole,
  RoleAdminContext,
  RoleDefinition,
  RoleTemplate,
  RolesApiService,
} from './roles-api.service';

@Component({
  imports: [
    MatButtonModule,
    MatExpansionModule,
    MatTabsModule,
    PermissionSummaryComponent,
    RoleAssignmentsComponent,
    RoleEditorComponent,
    RouterLink,
  ],
  selector: 'app-roles-page',
  styleUrl: './roles-page.component.scss',
  templateUrl: './roles-page.component.html',
})
export class RolesPageComponent implements OnInit {
  private readonly api = inject(RolesApiService);
  private readonly session = inject(SessionService);
  private readonly injector = inject(Injector);
  private readonly createButton = viewChild('createButton', { read: ElementRef });

  // roleAdminGuard only activates this page with an organization validated by the API.
  readonly organizationId = this.session.selectedOrganizationId()!;
  readonly organizationName = computed(() => {
    const organization = this.session
      .organizations()
      .find((item) => item.organizationId === this.organizationId);
    return organization?.commercialName || organization?.legalName;
  });

  readonly loading = signal(true);
  readonly loadError = signal<string | null>(null);
  readonly context = signal<RoleAdminContext | null>(null);
  readonly templates = signal<RoleTemplate[]>([]);
  readonly roles = signal<OrganizationRole[]>([]);
  readonly selectedTab = signal(0);
  readonly editor = signal<{ role: OrganizationRole | null } | null>(null);
  readonly saving = signal(false);
  readonly editorError = signal<string | null>(null);
  readonly cloneError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly usedCodes = computed(() => new Set(this.roles().map((role) => role.code)));
  readonly describeScopes = describeScopes;

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadError.set(null);
    forkJoin({
      context: this.api.getContext(this.organizationId),
      templates: this.api.getTemplates(this.organizationId),
      roles: this.api.getRoles(this.organizationId),
    }).subscribe({
      next: ({ context, templates, roles }) => {
        this.context.set(context);
        this.templates.set(templates);
        this.roles.set(roles);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.loadError.set(roleErrorMessage(error));
      },
    });
  }

  changeTab(index: number): void {
    this.selectedTab.set(index);
    this.clearMessages();
  }

  openEditor(role: OrganizationRole | null): void {
    this.clearMessages();
    this.editor.set({ role });
  }

  closeEditor(): void {
    this.editorError.set(null);
    this.editor.set(null);
    afterNextRender(() => this.createButton()?.nativeElement.focus(), { injector: this.injector });
  }

  saveRole(definition: RoleDefinition): void {
    const role = this.editor()?.role;
    this.startAction();
    const request = role
      ? this.api.updateRole(this.organizationId, role.roleId, definition)
      : this.api.createRole(this.organizationId, definition);
    request.subscribe({
      next: (saved) => {
        this.storeRole(saved);
        this.closeEditor();
        this.notice.set(`Rol «${saved.name}» guardado.`);
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.editorError.set(roleErrorMessage(error));
      },
    });
  }

  cloneTemplate(template: RoleTemplate): void {
    this.startAction();
    this.api.cloneTemplate(this.organizationId, template.roleTemplateId).subscribe({
      next: (role) => {
        this.storeRole(role);
        this.notice.set(`Plantilla clonada. Ya puedes editar el rol «${role.name}».`);
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.cloneError.set(roleErrorMessage(error));
      },
    });
  }

  private storeRole(saved: OrganizationRole): void {
    this.saving.set(false);
    this.roles.update((roles) =>
      [...roles.filter((role) => role.roleId !== saved.roleId), saved].sort((a, b) =>
        a.name.localeCompare(b.name, 'es'),
      ),
    );
  }

  private startAction(): void {
    this.saving.set(true);
    this.clearMessages();
  }

  private clearMessages(): void {
    this.editorError.set(null);
    this.cloneError.set(null);
    this.notice.set(null);
  }
}
