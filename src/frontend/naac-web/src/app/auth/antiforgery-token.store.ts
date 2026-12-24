import { Injectable, signal } from '@angular/core';

@Injectable({ providedIn: 'root' })
export class AntiforgeryTokenStore {
  private readonly currentToken = signal<string | null>(null);
  readonly token = this.currentToken.asReadonly();

  set(token: string): void {
    this.currentToken.set(token);
  }

  clear(): void {
    this.currentToken.set(null);
  }
}
