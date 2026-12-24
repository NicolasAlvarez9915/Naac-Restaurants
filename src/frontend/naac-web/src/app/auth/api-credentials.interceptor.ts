import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { AntiforgeryTokenStore } from './antiforgery-token.store';

export const apiCredentialsInterceptor: HttpInterceptorFn = (request, next) => {
  const token = inject(AntiforgeryTokenStore).token();
  const isMutating = !['GET', 'HEAD', 'OPTIONS'].includes(request.method.toUpperCase());
  const headers = isMutating && token ? request.headers.set('X-XSRF-TOKEN', token) : request.headers;

  return next(request.clone({ withCredentials: true, headers }));
};
