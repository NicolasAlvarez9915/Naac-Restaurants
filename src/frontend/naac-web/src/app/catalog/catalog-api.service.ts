import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { forkJoin, map, switchMap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthApiService } from '../auth/auth-api.service';

export interface Branch {
  branchId: string;
  name: string;
  canRead: boolean;
  canManageAvailability: boolean;
  canManagePrices: boolean;
}
export interface Restaurant {
  restaurantId: string;
  name: string;
  canManageProducts: boolean;
  branches: Branch[];
}
export interface Item {
  name: string;
  displayOrder: number;
  isActive: boolean;
}
interface Definition extends Item {
  description: string | null;
}
export interface Category extends Definition {
  categoryId: string;
}
export interface Product extends Category {
  productId: string;
}
export interface Group extends Definition {
  modifierGroupId: string;
}
export interface Variant extends Item {
  productVariantId: string;
}
export interface Option extends Item {
  modifierOptionId: string;
}
export interface Rule {
  modifierGroupId: string;
  minimumSelections: number;
  maximumSelections: number;
  displayOrder: number;
}
export interface PriceProduct {
  productId: string;
  name: string;
  categoryId: string;
  categoryName: string;
  isEnabled: boolean;
  availabilityStatus: 'Available' | 'Unavailable';
}
export interface Publication extends Omit<PriceProduct, 'availabilityStatus'> {
  branchProductId: string | null;
  availabilityStatus: PriceProduct['availabilityStatus'] | null;
  isActive: boolean;
  categoryActive: boolean;
}
export interface Price {
  priceId: string;
  amount: string;
  validFromUtc: string;
  validToUtc: string | null;
}
interface Prices {
  variants: Omit<Variant, 'displayOrder'>[];
  history: (Price & { productVariantId: string | null })[];
}
interface Extras {
  options: (Omit<Option, 'displayOrder'> & {
    modifierGroupId: string;
    groupName: string;
    groupActive: boolean;
  })[];
  history: (Price & { modifierOptionId: string })[];
}
interface SaleItem {
  name: string;
  description: string | null;
}
export interface Sale {
  categories: (SaleItem & {
    categoryId: string;
    products: (SaleItem & {
      productId: string;
      baseAmount: string | null;
      variants: { productVariantId: string; name: string; amount: string }[];
      modifierGroups: (Rule &
        SaleItem & { options: { modifierOptionId: string; name: string; amount: string }[] })[];
    })[];
  })[];
}

export const amountPattern = /^(?:0|[1-9]\d{0,16})(?:[.,]\d{1,2})?$/;

export function cop(value: string) {
  const [whole, fraction = ''] = value.split('.');
  return `COP ${BigInt(whole).toLocaleString('es-CO')},${fraction.padEnd(2, '0')}`;
}

@Injectable({ providedIn: 'root' })
export class CatalogApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthApiService);
  private readonly base = `${environment.apiBaseUrl}/api/organizations`;

  context(org: string) {
    return this.http.get<Restaurant[]>(`${this.base}/${org}/catalog/context`);
  }

  root(org: string, restaurant: string, branch?: string) {
    const url = `${this.base}/${org}/restaurants/${restaurant}`;
    return branch ? `${url}/branches/${branch}/catalog` : `${url}/catalog`;
  }

  definitions(url: string, categoryId = '', isActive = '') {
    const params: Record<string, string> = {};
    if (categoryId) params['categoryId'] = categoryId;
    if (isActive) params['isActive'] = isActive;
    return forkJoin({
      categories: this.http.get<Category[]>(`${url}/categories`),
      products: this.http.get<Product[]>(`${url}/products`, { params }),
      groups: this.http.get<Group[]>(`${url}/modifier-groups`),
    });
  }
  productDetails(url: string, id: string) {
    const product = `${url}/products/${id}`;
    return forkJoin({
      variants: this.http.get<Variant[]>(`${product}/variants`),
      rules: this.http.get<Rule[]>(`${product}/modifier-groups`),
    });
  }
  options(url: string, id: string) {
    return this.http.get<Option[]>(`${url}/modifier-groups/${id}/options`);
  }
  publications(url: string) {
    return this.http.get<Publication[]>(`${url}/products`);
  }
  priceProducts(url: string) {
    return this.http.get<PriceProduct[]>(`${url}/price-products`);
  }
  sale(url: string) {
    return this.moneyResponse<Sale>(url);
  }
  prices(product: string) {
    return forkJoin({
      prices: this.moneyResponse<Prices>(`${product}/prices`),
      extras: this.moneyResponse<Extras>(`${product}/option-prices`),
    });
  }

  // Preserve decimal(19,2) tokens before JavaScript rounds them to binary numbers.
  private moneyResponse<T>(url: string) {
    return this.http.get(url, { responseType: 'text' }).pipe(
      map(
        (text) =>
          JSON.parse(text, (key: string, value: unknown, context?: { source?: string }) => {
            if ((key === 'amount' || key === 'baseAmount') && typeof value === 'number') {
              if (context?.source) return context.source;
              if (value >= 2 ** 46)
                throw new Error('El navegador no admite esta precisión monetaria.');
              return value.toFixed(2);
            }
            return value;
          }) as T,
      ),
    );
  }

  save(url: string, data: object, create = false) {
    return this.auth
      .refreshAntiforgeryToken()
      .pipe(switchMap(() => (create ? this.http.post(url, data) : this.http.put(url, data))));
  }
  changePrice(url: string, amount: string, expectedPriceId: string | null) {
    if (!amountPattern.test(amount)) throw new Error('Importe COP inválido.');
    const body = `{"amount":${amount.replace(',', '.')}, "expectedPriceId":${JSON.stringify(expectedPriceId)}}`;
    return this.auth
      .refreshAntiforgeryToken()
      .pipe(
        switchMap(() =>
          this.http.put(url, body, { headers: { 'Content-Type': 'application/json' } }),
        ),
      );
  }
}
