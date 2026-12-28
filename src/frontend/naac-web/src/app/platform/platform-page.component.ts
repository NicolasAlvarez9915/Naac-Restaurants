import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Router, RouterLink } from '@angular/router';
import {
  PlatformApiService,
  PlatformAuditEvent,
  PlatformCity,
  PlatformCityPayload,
  PlatformCityStatus,
} from './platform-api.service';
import {
  CITIES_MANAGE_PERMISSION,
  ORGANIZATIONS_MANAGE_PERMISSION,
  PLATFORM_AUDIT_READ_PERMISSION,
} from './platform.guard';
import { PlatformAdministratorsComponent } from './platform-administrators.component';
import { PlatformOrganizationsComponent } from './platform-organizations.component';

@Component({
  imports: [
    MatButtonModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    PlatformAdministratorsComponent,
    PlatformOrganizationsComponent,
    ReactiveFormsModule,
    RouterLink,
  ],
  selector: 'app-platform-page',
  styleUrl: './platform-page.component.scss',
  templateUrl: './platform-page.component.html',
})
export class PlatformPageComponent implements OnInit {
  private readonly formBuilder = inject(FormBuilder).nonNullable;
  private readonly api = inject(PlatformApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);

  readonly permissions = signal<ReadonlySet<string>>(new Set());
  readonly permissionsLoading = signal(true);
  readonly permissionsError = signal<string | null>(null);
  readonly sectionAccessError = signal<string | null>(null);
  readonly canManageCities = computed(() => this.permissions().has(CITIES_MANAGE_PERMISSION));
  readonly canReadAudit = computed(() => this.permissions().has(PLATFORM_AUDIT_READ_PERMISSION));
  readonly canManageOrganizations = computed(() =>
    this.permissions().has(ORGANIZATIONS_MANAGE_PERMISSION),
  );

  readonly cities = signal<PlatformCity[]>([]);
  readonly citiesLoading = signal(false);
  readonly citiesError = signal<string | null>(null);
  readonly cityActionError = signal<string | null>(null);
  readonly cityNotice = signal<string | null>(null);
  readonly citySaving = signal(false);
  readonly statusSavingCityId = signal<string | null>(null);
  readonly showCityEditor = signal(false);
  readonly editingCity = signal<PlatformCity | null>(null);

  readonly cityFilterForm = this.formBuilder.group({
    countryCode: ['', [Validators.pattern(/^[A-Z]{2}$/)]],
    status: ['' as '' | PlatformCityStatus],
    search: ['', [Validators.maxLength(120)]],
  });

  readonly cityForm = this.formBuilder.group({
    countryCode: ['CO', [Validators.required, Validators.pattern(/^[A-Z]{2}$/)]],
    departmentName: ['', [
      Validators.required,
      Validators.pattern(/\S/),
      Validators.maxLength(100),
    ]],
    name: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(120)]],
    officialCode: ['', [
      Validators.maxLength(12),
      Validators.pattern(/^[\x20-\x7E]*$/),
    ]],
  });

  readonly auditFiltersForm = this.formBuilder.group({
    actionCode: ['', [Validators.maxLength(100)]],
    subjectType: ['', [Validators.maxLength(60)]],
    subjectId: [''],
    fromLocal: [''],
    toLocal: [''],
  });

  readonly auditEvents = signal<PlatformAuditEvent[]>([]);
  readonly auditLoading = signal(false);
  readonly auditError = signal<string | null>(null);
  readonly auditPage = signal(1);
  readonly auditPageSize = 25;
  readonly auditTotalCount = signal(0);
  readonly auditPageCount = computed(() =>
    Math.max(1, Math.ceil(this.auditTotalCount() / this.auditPageSize)),
  );

  ngOnInit(): void {
    this.loadPermissions();
  }

  loadPermissions(): void {
    this.permissionsLoading.set(true);
    this.permissionsError.set(null);
    this.api.effectivePermissions().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (permissionKeys) => {
        this.permissions.set(new Set(permissionKeys));
        this.permissionsLoading.set(false);
        this.sectionAccessError.set(null);
        if (this.canManageCities()) this.loadCities();
        if (this.canReadAudit()) this.loadAuditEvents();
        if (!this.canManageCities() && !this.canReadAudit() && !this.canManageOrganizations()) {
          this.permissionsError.set('Tu cuenta no tiene permisos de administración de plataforma.');
        }
      },
      error: (error: unknown) => {
        this.permissionsLoading.set(false);
        this.permissionsError.set(this.readError(error, 'No se pudieron consultar tus permisos.'));
      },
    });
  }

  loadCities(): void {
    const filter = this.cityFilterForm.getRawValue();
    this.citiesLoading.set(true);
    this.citiesError.set(null);
    this.api.cities({
      countryCode: filter.countryCode.trim() || undefined,
      status: filter.status || undefined,
      search: filter.search.trim() || undefined,
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (cities) => {
        this.cities.set(cities);
        this.citiesLoading.set(false);
      },
      error: (error: unknown) => {
        this.citiesLoading.set(false);
        this.citiesError.set(this.readError(
          error,
          'No se pudieron cargar las ciudades.',
          CITIES_MANAGE_PERMISSION,
        ));
      },
    });
  }

  applyCityFilters(): void {
    if (this.cityFilterForm.invalid) {
      this.cityFilterForm.markAllAsTouched();
      return;
    }

    this.loadCities();
  }

  clearCityFilters(): void {
    this.cityFilterForm.reset({ countryCode: '', status: '', search: '' });
    this.loadCities();
  }

  openNewCity(): void {
    this.cityActionError.set(null);
    this.cityNotice.set(null);
    this.editingCity.set(null);
    this.cityForm.reset({
      countryCode: 'CO',
      departmentName: '',
      name: '',
      officialCode: '',
    });
    this.showCityEditor.set(true);
  }

  editCity(city: PlatformCity): void {
    this.cityActionError.set(null);
    this.cityNotice.set(null);
    this.editingCity.set(city);
    this.cityForm.reset({
      countryCode: city.countryCode,
      departmentName: city.departmentName,
      name: city.name,
      officialCode: city.officialCode ?? '',
    });
    this.showCityEditor.set(true);
  }

  cancelCityEdit(): void {
    this.showCityEditor.set(false);
    this.editingCity.set(null);
    this.cityActionError.set(null);
    this.cityForm.reset({
      countryCode: 'CO',
      departmentName: '',
      name: '',
      officialCode: '',
    });
  }

  saveCity(): void {
    if (this.cityForm.invalid || this.citySaving()) {
      this.cityForm.markAllAsTouched();
      return;
    }

    const values = this.cityForm.getRawValue();
    const payload: PlatformCityPayload = {
      countryCode: values.countryCode.trim(),
      departmentName: values.departmentName.trim(),
      name: values.name.trim(),
      officialCode: values.officialCode.trim() || null,
    };
    const existing = this.editingCity();
    this.citySaving.set(true);
    this.cityActionError.set(null);
    this.cityNotice.set(null);
    const request = existing
      ? this.api.updateCity(existing.cityId, payload)
      : this.api.createCity(payload);

    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (city) => {
        this.citySaving.set(false);
        this.cityNotice.set(existing ? `Ciudad «${city.name}» actualizada.` : `Ciudad «${city.name}» creada.`);
        this.cancelCityEdit();
        this.loadCities();
      },
      error: (error: unknown) => {
        this.citySaving.set(false);
        this.cityActionError.set(this.readError(
          error,
          'No se pudo guardar la ciudad.',
          CITIES_MANAGE_PERMISSION,
        ));
      },
    });
  }

  toggleCityStatus(city: PlatformCity): void {
    if (this.statusSavingCityId()) return;

    const status: PlatformCityStatus = city.status === 'Active' ? 'Inactive' : 'Active';
    this.statusSavingCityId.set(city.cityId);
    this.cityActionError.set(null);
    this.cityNotice.set(null);
    this.api.changeCityStatus(city.cityId, status)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.statusSavingCityId.set(null);
          this.cityNotice.set(`Ciudad «${updated.name}» ${status === 'Active' ? 'activada' : 'desactivada'}.`);
          this.cities.update((cities) => {
            const filteredStatus = this.cityFilterForm.controls.status.value;
            if (filteredStatus && filteredStatus !== updated.status) {
              return cities.filter((item) => item.cityId !== updated.cityId);
            }

            return cities.map((item) => item.cityId === updated.cityId ? updated : item);
          });
        },
        error: (error: unknown) => {
          this.statusSavingCityId.set(null);
          this.cityActionError.set(this.readError(
            error,
            'No se pudo cambiar el estado de la ciudad.',
            CITIES_MANAGE_PERMISSION,
          ));
        },
      });
  }

  applyAuditFilters(): void {
    if (this.auditFiltersForm.invalid) {
      this.auditFiltersForm.markAllAsTouched();
      return;
    }

    this.loadAuditEvents(1);
  }

  clearAuditFilters(): void {
    this.auditFiltersForm.reset({
      actionCode: '',
      subjectType: '',
      subjectId: '',
      fromLocal: '',
      toLocal: '',
    });
    this.loadAuditEvents(1);
  }

  loadAuditEvents(page = this.auditPage()): void {
    const filter = this.auditFiltersForm.getRawValue();
    const fromUtc = this.toUtc(filter.fromLocal);
    const toUtc = this.toUtc(filter.toLocal);
    if ((filter.fromLocal && !fromUtc) || (filter.toLocal && !toUtc)) {
      this.auditError.set('Indica un rango de fechas válido.');
      return;
    }

    this.auditLoading.set(true);
    this.auditError.set(null);
    this.api.auditEvents({
      actionCode: filter.actionCode.trim() || undefined,
      subjectType: filter.subjectType.trim() || undefined,
      subjectId: filter.subjectId.trim() || undefined,
      fromUtc,
      toUtc,
      page,
      pageSize: this.auditPageSize,
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        this.auditEvents.set(result.items);
        this.auditPage.set(result.page);
        this.auditTotalCount.set(result.totalCount);
        this.auditLoading.set(false);
      },
      error: (error: unknown) => {
        this.auditLoading.set(false);
        this.auditError.set(this.readError(
          error,
          'No se pudo cargar la auditoría.',
          PLATFORM_AUDIT_READ_PERMISSION,
        ));
      },
    });
  }

  previousAuditPage(): void {
    if (this.auditPage() > 1 && !this.auditLoading()) {
      this.loadAuditEvents(this.auditPage() - 1);
    }
  }

  nextAuditPage(): void {
    if (this.auditPage() < this.auditPageCount() && !this.auditLoading()) {
      this.loadAuditEvents(this.auditPage() + 1);
    }
  }

  clearOrganizationPermission(): void {
    this.sectionAccessError.set('El servidor denegó el acceso a una sección de plataforma.');
    this.permissions.update((permissions) => {
      const remaining = new Set(permissions);
      remaining.delete(ORGANIZATIONS_MANAGE_PERMISSION);
      return remaining;
    });
  }

  formatDate(value: string): string {
    return new Date(value).toLocaleString();
  }

  private toUtc(value: string): string | undefined {
    if (!value) return undefined;
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? undefined : date.toISOString();
  }

  private readError(error: unknown, fallback: string, permissionToClear?: string): string {
    if (error instanceof HttpErrorResponse && error.status === 401) {
      void this.router.navigateByUrl('/login');
      return 'Tu sesión terminó. Inicia sesión nuevamente.';
    }

    if (error instanceof HttpErrorResponse && error.status === 403) {
      this.sectionAccessError.set('El servidor denegó el acceso a una sección de plataforma.');
      this.permissions.update((permissions) => {
        const remaining = new Set(permissions);
        if (permissionToClear) {
          remaining.delete(permissionToClear);
        } else {
          remaining.delete(CITIES_MANAGE_PERMISSION);
          remaining.delete(PLATFORM_AUDIT_READ_PERMISSION);
          remaining.delete(ORGANIZATIONS_MANAGE_PERMISSION);
        }
        return remaining;
      });
      return 'No tienes permiso para consultar este recurso de plataforma.';
    }

    if (error instanceof HttpErrorResponse && typeof error.error?.error === 'string') {
      return error.error.error;
    }

    return fallback;
  }
}
