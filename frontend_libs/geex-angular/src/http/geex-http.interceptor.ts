import { GEEX_I18N } from "../delon/tokens";
import { withTenantQuery } from "./tenant-query";
import { CURRENT_CREATE_DRAFT } from "./create-result";
import {
  HttpContext,
  HttpErrorResponse,
  HttpEvent,
  HttpHandler,
  HttpHeaders,
  HttpInterceptor,
  HttpRequest,
  HttpResponseBase,
} from "@angular/common/http";
import { ApplicationInitStatus, Injectable, Injector, inject } from "@angular/core";
import { Router } from "@angular/router";
import { ALAIN_I18N_TOKEN } from "@delon/theme";
import { OAuthService } from "angular-oauth2-oidc";
import { NzModalService } from "ng-zorro-antd/modal";
import { NzNotificationService } from "ng-zorro-antd/notification";
import { Observable, of, throwError, Subject } from "rxjs";
import { catchError, finalize, mergeMap, debounceTime, exhaustMap } from "rxjs/operators";

import { geex } from "../geex";
import { GEEX_EXCEPTION_500_PATH } from "../startup/tokens";
import {
  GEEX_AFTER_LOGIN_NAVIGATE,
  GEEX_API_BASE_URL,
  GEEX_HTTP_STATUS_MESSAGES,
  GEEX_LOGIN_PATH,
  SILENT_REQUEST,
} from "./tokens";

/**
 * Default Geex HTTP interceptor (localized messages, `/authentication/login`, tenant/Bearer headers).
 * Override via tokens or protected hooks; host may `extends` or provide callbacks.
 */
@Injectable()
export class GeexHttpInterceptor implements HttpInterceptor {
  protected injector = inject(Injector);
  protected oauthService = inject(OAuthService);
  protected modalSrv = inject(NzModalService);
  private readonly I18N = inject(GEEX_I18N);
  private readonly appInit = inject(ApplicationInitStatus);
  private readonly exception500Url = inject(GEEX_EXCEPTION_500_PATH);
  protected statusMessages = inject(GEEX_HTTP_STATUS_MESSAGES);
  protected loginPath = inject(GEEX_LOGIN_PATH);
  protected afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
  protected apiBaseUrl = inject(GEEX_API_BASE_URL, { optional: true }) ?? "";

  private loginTrigger$ = new Subject<void>();
  private loginModal$: Observable<void>;

  constructor() {
    this.loginModal$ = this.loginTrigger$.pipe(
      debounceTime(100),
      exhaustMap(() => {
        return new Observable<void>(subscriber => {
          const options = this.buildLoginConfirmOptions();
          const modal = this.modalSrv.confirm({
            ...options,
            nzOnOk: () => {
              this.goTo(this.loginPath);
              subscriber.next();
              subscriber.complete();
              return true;
            },
            nzOnCancel: () => {
              subscriber.next();
              subscriber.complete();
              return true;
            },
            nzClosable: true,
          });
          modal.afterClose.subscribe(() => {
            subscriber.next();
            subscriber.complete();
          });
          return () => {
            modal?.destroy();
          };
        });
      }),
    );
    this.loginModal$.subscribe();
  }

  protected get notification(): NzNotificationService {
    return this.injector.get(NzNotificationService);
  }

  protected buildLoginConfirmOptions(): { nzTitle: string } {
    return { nzTitle: this.I18N.Geex.session.expired };
  }

  protected goTo(url: string): void {
    this.injector
      .get(Router)
      .navigateByUrl(url, { skipLocationChange: true })
      .then(() => {
        this.afterLoginNavigate();
      });
  }

  protected isSilentRequest(req: HttpRequest<any>): boolean {
    return req.context.get(SILENT_REQUEST) === true;
  }

  protected shouldAttachTenant(): boolean {
    return true;
  }

  private showNotification(show: () => void): void {
    if (this.appInit.done) return show();

    // During bootstrap the same failure can take over the whole page.
    void this.appInit.donePromise.then(() => {
      if (this.injector.get(Router, null)?.url !== this.exception500Url) show();
    }, show);
  }

  protected notifyHttpError(status: number, text: string): void {
    this.showNotification(() => {
      this.notification.error(this.I18N.Geex.http.error.replace("{status}", String(status)), text, {
        nzKey: status.toString(),
      });
    });
  }

  protected onUnauthorized(): void {
    this.loginTrigger$.next();
  }

  protected checkStatus(ev: HttpResponseBase, silent: boolean, verifyingCreate = false): void {
    if (silent || (ev.status >= 200 && ev.status < 300) || ev.status === 401) {
      return;
    }
    if (ev instanceof HttpErrorResponse) {
      const error = ev.error?.errors?.[0];
      const showMessage = ev.status === 409 || (ev.status === 400 && error?.extensions?.code === "VALIDATION_ERROR");
      const errorText = error?.extensions?.message || (showMessage && error?.message) || this.statusMessages[ev.status]
        || this.I18N.Geex.http.status.get(String(ev.status), verifyingCreate ? "" : this.I18N.Geex.http.unknown);
      if (!verifyingCreate || errorText) this.notifyHttpError(ev.status, errorText);
    }
  }

  /** Status-branch template method; override for custom 200/403/exception routing. */
  protected handleHttpStatus(ev: HttpResponseBase, silent: boolean): void {
    switch (ev.status) {
      case 200:
        break;
      case 401:
        if (!silent) this.onUnauthorized();
        break;
      case 403:
      case 404:
      case 500:
        break;
      default:
        if (!silent && ev instanceof HttpErrorResponse) {
          console.warn(
            "未可知错误，大部分是由于后端不支持跨域CORS或无效配置引起，请参考 https://ng-alain.com/docs/server 解决跨域问题",
            ev,
          );
        }
        break;
    }
  }

  protected handleData(ev: HttpResponseBase, _req: HttpRequest<any>, _next: HttpHandler): Observable<any> {
    const silent = this.isSilentRequest(_req);
    const current = ev instanceof HttpErrorResponse ? _req.context.get(CURRENT_CREATE_DRAFT) : undefined;
    if (!current || current()) this.checkStatus(ev, silent, !!current);
    this.handleHttpStatus(ev, silent);
    if (ev instanceof HttpErrorResponse) {
      return throwError(() => ev) as unknown as Observable<any>;
    }
    return of(ev);
  }

  public buildCommonHeaders(headers?: HttpHeaders): { [name: string]: string } {
    const reqHeader: { [name: string]: string } = {};
    try {
      const lang = this.injector.get(ALAIN_I18N_TOKEN, null)?.currentLang;
      if (!headers?.has("Accept-Language") && lang) {
        reqHeader["Accept-Language"] = lang;
      }
    } catch {
      /* optional i18n */
    }

    try {
      const token = this.oauthService.hasValidAccessToken() && this.oauthService.getAccessToken();
      if (token && !headers?.has("Authorization")) {
        reqHeader["Authorization"] = `Bearer ${token}`;
      }
    } catch {
      /* optional oauth */
    }

    if (this.shouldAttachTenant()) {
      try {
        const tenantCode = geex.multiTenant.selection?.().code ?? geex.multiTenant.current()?.code;
        if (tenantCode != null && !headers?.has("__tenant")) {
          reqHeader["__tenant"] = tenantCode;
        }
      } catch {
        /* no tenant module */
      }
    }

    return reqHeader;
  }

  public handleGraphQLErrors(params: {
    graphQLErrors?: ReadonlyArray<{
      message?: string;
      locations?: any;
      path?: ReadonlyArray<string | number>;
      extensions?: any;
    }>;
    operation?: any;
    response?: { data?: any } | null;
  }): void {
    const { graphQLErrors, operation, response } = params;
    if (!graphQLErrors || graphQLErrors.length === 0) return;

    const context = operation?.getContext?.() ?? {};
    if (context.silent === true) {
      return;
    }
    const httpContext = context.httpContext;
    if (httpContext instanceof HttpContext &&
        (httpContext.get(SILENT_REQUEST) || httpContext.get(CURRENT_CREATE_DRAFT)?.() === false)) {
      return;
    }

    const messages = graphQLErrors
      .map(err => err?.message)
      .filter(m => !!m)
      .join("\n");

    const hasNoData = !response || (response as any).data == null;
    this.showNotification(() => {
      const labels = this.I18N.Geex.http;
      if (hasNoData) {
        this.notification.error(labels.error.replace("{status}", "200"), messages || labels.graphqlError, {
          nzKey: "graphql-200-error",
        });
      } else {
        this.notification.warning(labels.warning.replace("{status}", "200"), messages || labels.graphqlPartial, {
          nzKey: "graphql-200-warn",
        });
      }
    });
  }

  public handleGraphQLNetworkError(networkError: unknown): void {
    if (!networkError) return;
    console.error((networkError as any)?.message || "网络错误, 请稍后重试, 如有疑问, 请联系管理员。");
  }

  intercept(req: HttpRequest<any>, next: HttpHandler): Observable<HttpEvent<any>> {
    let url = req.url;
    if (!url.startsWith("https://") && !url.startsWith("http://") && this.apiBaseUrl) {
      url = this.apiBaseUrl + url;
    }

    const setHeaders = this.buildCommonHeaders(req.headers);
    // Proxies can omit an empty host header. An explicit query still wins over the shared cookie.
    const tenant = setHeaders["__tenant"] ?? req.headers.get("__tenant");
    if (tenant === "" && !req.params.has("__tenant")) url = withTenantQuery(url, tenant);
    const newReq = req.clone({ url, setHeaders });
    return next.handle(newReq).pipe(
      mergeMap(ev => {
        if (ev instanceof HttpResponseBase) {
          return this.handleData(ev, newReq, next);
        }
        return of(ev);
      }),
      catchError((err: HttpErrorResponse) => this.handleData(err, newReq, next)),
      finalize(() => {}),
    );
  }
}
