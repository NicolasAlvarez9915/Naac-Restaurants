import { Component, DestroyRef, OnInit, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { catchError, of, switchMap, timer } from 'rxjs';
import {
  Branch,
  BranchData,
  BranchList,
  CityOption,
  ManagementApiService,
  managementError,
} from './management-api.service';

export interface BranchSubmission {
  restaurantId: string;
  data: BranchData & { reason: string | null };
}

@Component({
  selector: 'app-branch-editor',
  imports: [
    ReactiveFormsModule,
    MatButtonModule,
    MatCheckboxModule,
    MatFormFieldModule,
    MatInputModule,
  ],
  templateUrl: './branch-editor.component.html',
  styleUrl: './management-page.component.scss',
})
export class BranchEditorComponent implements OnInit {
  private readonly fb = inject(FormBuilder).nonNullable;
  private readonly api = inject(ManagementApiService);
  private readonly destroyRef = inject(DestroyRef);
  readonly organizationId = input.required<string>();
  readonly branch = input.required<Branch | null>();
  readonly parents = input.required<BranchList['parents']>();
  readonly saving = input.required<boolean>();
  readonly submitted = output<BranchSubmission>();
  readonly cancelled = output();
  readonly search = this.fb.control('');
  readonly cities = signal<CityOption[]>([]);
  readonly searching = signal(false);
  readonly searchError = signal('');
  readonly form = this.fb.group({
    restaurantId: ['', Validators.required],
    name: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(120)]],
    address: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(300)]],
    timeZoneId: ['', Validators.maxLength(64)],
    cityId: ['', Validators.required],
    reason: ['', Validators.maxLength(500)],
    isActive: true,
  });

  ngOnInit(): void {
    const branch = this.branch();
    if (branch) {
      this.form.patchValue({ ...branch, timeZoneId: branch.timeZoneId ?? '' });
      if (!branch.restaurantActive) this.form.controls.isActive.disable();
    }
    this.search.valueChanges
      .pipe(
        switchMap((value) => {
          const query = value.trim();
          this.cities.set([]);
          this.searchError.set('');
          this.form.controls.cityId.setValue('');
          this.searching.set(query.length >= 2);
          if (query.length < 2) return of([]);
          return timer(250).pipe(
            switchMap(() => this.api.cities(this.organizationId(), query)),
            catchError((error: unknown) => {
              this.searchError.set(managementError(error));
              return of([]);
            }),
          );
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((cities) => {
        this.searching.set(false);
        this.cities.set(cities);
      });
  }

  get moving(): boolean {
    const city = this.form.controls.cityId.value;
    return !!this.branch() && !!city && city !== this.branch()?.cityId;
  }

  submit(): void {
    this.form.markAllAsTouched();
    const { restaurantId, reason, ...data } = this.form.getRawValue();
    if (this.saving() || this.form.invalid || (this.moving && !reason.trim())) return;
    this.submitted.emit({
      restaurantId,
      data: { ...data, reason: this.moving ? reason.trim() : null },
    });
  }
}
