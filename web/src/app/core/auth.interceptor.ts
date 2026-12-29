import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from './auth.service';

const basePath = new URL('.', document.baseURI).pathname.replace(/\/$/, '');

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const token = auth.token();
  // The portal may be hosted under a sub-path (e.g. /smartcity/tree-noc/), so API calls follow <base href>.
  const request = req.url.startsWith('/api/')
    ? req.clone({
        url: basePath + req.url,
        setHeaders: token ? { Authorization: `Bearer ${token}` } : {},
      })
    : req;

  return next(request).pipe(
    catchError((err: unknown) => {
      if (err instanceof HttpErrorResponse && err.status === 401 && !req.url.endsWith('/api/auth/login')) {
        auth.clear();
        void router.navigate(['/login'], { queryParams: { returnUrl: router.url, expired: 1 } });
      }
      return throwError(() => err);
    }),
  );
};
