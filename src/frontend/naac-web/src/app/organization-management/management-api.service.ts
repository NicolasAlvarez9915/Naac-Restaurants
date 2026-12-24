import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, forkJoin, of, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';
import { managementAccess } from './management.guard';

export interface Settings {
  legalName: string;
  commercialName: string | null;
  taxIdentifier: string | null;
  timeZoneId: string;
}

export interface Restaurant {
  restaurantId: string;
  name: string;
  isActive: boolean;
}

export interface BranchData {
  name: string;
  address: string;
  timeZoneId: string | null;
  cityId: string;
  isActive: boolean;
}

export interface Branch extends BranchData {
  branchId: string;
  restaurantId: string;
  restaurantName: string;
  restaurantActive: boolean;
  cityName: string;
  history: {
    cityName: string;
    validFromUtc: string;
    validToUtc: string | null;
    reason: string;
  }[];
}

export interface BranchList {
  parents: Pick<Restaurant, 'restaurantId' | 'name'>[];
  items: Branch[];
}

export interface CityOption {
  cityId: string;
  label: string;
}

export interface ManagementContext {
  access: ReturnType<typeof managementAccess>;
  settings: Settings | null;
  restaurants: Restaurant[];
  branches: BranchList | null;
}

@Injectable({ providedIn: 'root' })
export class ManagementApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);

  load(id: string): Observable<ManagementContext> {
    const url = this.url(id);
    return this.auth.getEffectivePermissions(id).pipe(
      switchMap((grants) => {
        const access = managementAccess(grants);
        return forkJoin({
          access: of(access),
          settings: access.settings ? this.http.get<Settings>(`${url}/settings`) : of(null),
          restaurants: access.restaurants
            ? this.http.get<Restaurant[]>(`${url}/restaurants`)
            : of([]),
          branches: access.branches ? this.http.get<BranchList>(`${url}/branches`) : of(null),
        });
      }),
    );
  }

  cities(id: string, q: string) {
    return this.http.get<CityOption[]>(`${this.url(id)}/branches/city-options`, { params: { q } });
  }

  saveSettings(id: string, data: Settings) {
    return this.write(() => this.http.put<void>(`${this.url(id)}/settings`, data));
  }

  saveRestaurant(
    id: string,
    restaurant: Restaurant | null,
    data: Omit<Restaurant, 'restaurantId'>,
  ) {
    const url = `${this.url(id)}/restaurants`;
    return this.write(() =>
      restaurant
        ? this.http.put(`${url}/${restaurant.restaurantId}`, data)
        : this.http.post(url, data),
    );
  }

  saveBranch(
    id: string,
    branch: Branch | null,
    restaurantId: string,
    data: BranchData & { reason: string | null },
  ) {
    const url = this.url(id);
    return this.write(() =>
      branch
        ? this.http.put(`${url}/branches/${branch.branchId}`, data)
        : this.http.post(`${url}/restaurants/${restaurantId}/branches`, data),
    );
  }

  private write<T>(request: () => Observable<T>) {
    return this.auth.refreshAntiforgeryToken().pipe(switchMap(request));
  }

  private url(id: string) {
    return `${environment.apiBaseUrl}/api/organizations/${id}`;
  }
}

export function managementError(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    switch (error.status) {
      case 400:
      case 409:
        if (typeof error.error?.error === 'string') return error.error.error;
        return error.status === 400
          ? 'Revisa los datos enviados e inténtalo nuevamente.'
          : 'El cambio entra en conflicto con los datos actuales.';
      case 401:
        return 'Tu sesión terminó. Inicia sesión nuevamente.';
      case 403:
        return 'No tienes permiso para realizar esta acción.';
      case 404:
        return 'El recurso ya no está disponible. Actualiza los datos.';
    }
  }
  return 'No se pudo completar la operación. Inténtalo nuevamente.';
}
