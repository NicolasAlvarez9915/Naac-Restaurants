import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, Subscription } from 'rxjs';
import { managementError } from '../organization-management/management-api.service';

export class CatalogRequest {
  private readonly destroy = inject(DestroyRef);
  private current?: Subscription;
  readonly busy = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly notice = signal('');

  load<T>(request: Observable<T>, done: (data: T) => void) {
    this.current?.unsubscribe();
    this.error.set('');
    this.busy.set(true);
    this.current = request.pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: (data) => {
        this.busy.set(false);
        done(data);
      },
      error: (error) => this.failed(error),
    });
  }

  save(request: Observable<unknown>, done: () => void, conflict?: () => string) {
    if (this.busy()) return;
    this.saving.set(true);
    this.busy.set(true);
    this.error.set('');
    this.notice.set('Guardando…');
    request.pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: () => {
        this.saving.set(false);
        this.busy.set(false);
        this.notice.set('Cambios guardados.');
        done();
      },
      error: (error) => {
        this.saving.set(false);
        this.notice.set('');
        this.failed(error);
        if (error instanceof HttpErrorResponse && error.status === 409 && conflict) {
          this.error.update((message) => `${message} ${conflict()}`);
        }
      },
    });
  }
  private failed(error: unknown) {
    this.busy.set(false);
    this.error.set(
      error instanceof HttpErrorResponse && error.status === 0
        ? 'No hay conexión con el servidor. Revisa la red e inténtalo nuevamente.'
        : managementError(error),
    );
  }
}
