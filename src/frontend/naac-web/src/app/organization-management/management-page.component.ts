import { DatePipe } from '@angular/common';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatTabsModule } from '@angular/material/tabs';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { BranchEditorComponent, BranchSubmission } from './branch-editor.component';
import {
  Branch,
  ManagementApiService,
  ManagementContext,
  Restaurant,
  managementError,
} from './management-api.service';

@Component({
  selector: 'app-management-page',
  imports: [
    BranchEditorComponent,
    DatePipe,
    MatButtonModule,
    MatCheckboxModule,
    MatFormFieldModule,
    MatInputModule,
    MatTabsModule,
    ReactiveFormsModule,
    RouterLink,
  ],
  templateUrl: './management-page.component.html',
  styleUrl: './management-page.component.scss',
})
export class ManagementPageComponent implements OnInit {
  private readonly session = inject(SessionService);
  private readonly api = inject(ManagementApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly organizationId = this.session.selectedOrganizationId()!;
  readonly context = signal<ManagementContext | null>(null);
  readonly organizationName = computed(() => {
    const org =
      this.context()?.settings ??
      this.session.organizations().find((o) => o.organizationId === this.organizationId);
    return org?.commercialName || org?.legalName;
  });
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly tab = signal(0);
  readonly restaurantEditor = signal<{ item: Restaurant | null } | null>(null);
  readonly branchEditor = signal<{ item: Branch | null } | null>(null);
  readonly settingsForm = this.fb.group({
    legalName: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(200)]],
    commercialName: ['', Validators.maxLength(200)],
    taxIdentifier: ['', Validators.maxLength(32)],
    timeZoneId: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(64)]],
  });
  readonly restaurantForm = this.fb.group({
    name: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(160)]],
    isActive: true,
  });

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api
      .load(this.organizationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (context) => {
          this.context.set(context);
          if (context.settings) {
            const { legalName, timeZoneId, commercialName, taxIdentifier } = context.settings;
            this.settingsForm.reset({
              legalName,
              timeZoneId,
              commercialName: commercialName ?? '',
              taxIdentifier: taxIdentifier ?? '',
            });
          }
          this.loading.set(false);
        },
        error: (error: unknown) => {
          this.context.set(null);
          this.error.set(managementError(error));
          this.loading.set(false);
        },
      });
  }

  changeTab(index: number): void {
    this.tab.set(index);
    this.closeEditor();
  }

  closeEditor(): void {
    this.restaurantEditor.set(null);
    this.branchEditor.set(null);
    this.error.set('');
    this.notice.set('');
  }

  openRestaurant(item: Restaurant | null): void {
    this.closeEditor();
    this.restaurantForm.reset({ name: item?.name ?? '', isActive: item?.isActive ?? true });
    this.restaurantEditor.set({ item });
  }

  openBranch(item: Branch | null): void {
    this.closeEditor();
    this.branchEditor.set({ item });
  }

  saveSettings(): void {
    if (!this.valid(this.settingsForm)) return;
    this.save(
      this.api.saveSettings(this.organizationId, this.settingsForm.getRawValue()),
      'Ajustes guardados.',
    );
  }

  saveRestaurant(): void {
    const editor = this.restaurantEditor();
    if (!editor || !this.valid(this.restaurantForm)) return;
    this.save(
      this.api.saveRestaurant(this.organizationId, editor.item, this.restaurantForm.getRawValue()),
      'Restaurante guardado.',
    );
  }

  saveBranch({ restaurantId, data }: BranchSubmission): void {
    const editor = this.branchEditor();
    if (!editor) return;
    this.save(
      this.api.saveBranch(this.organizationId, editor.item, restaurantId, data),
      'Sucursal guardada.',
    );
  }

  private valid(form: FormGroup): boolean {
    form.markAllAsTouched();
    return form.valid;
  }

  private save(request: Observable<unknown>, message: string): void {
    if (this.saving() || this.loading()) return;
    this.saving.set(true);
    this.error.set('');
    this.notice.set('');
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false);
        this.closeEditor();
        this.notice.set(message);
        this.load();
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.error.set(managementError(error));
      },
    });
  }
}
