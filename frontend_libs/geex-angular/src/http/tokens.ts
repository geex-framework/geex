import { geexI18nPacks } from "../i18n/geex-i18n-packs";
import { HttpContextToken } from "@angular/common/http";
import { InjectionToken } from "@angular/core";
import "../extensions/clear-history.extension";

/** Mark HTTP / GraphQL ops that should not show error UI. */
export const SILENT_REQUEST = new HttpContextToken<boolean>(() => false);

export const GEEX_DEFAULT_HTTP_STATUS_MESSAGES: Record<number, string> = geexI18nPacks["zh-cn"].Geex.http.status;

/** Host overrides for individual status codes. */
export const GEEX_HTTP_STATUS_MESSAGES = new InjectionToken<Record<number, string>>("GEEX_HTTP_STATUS_MESSAGES", {
  providedIn: "root",
  factory: () => ({}),
});

/** Login route after 401 (default `/authentication/login`). */
export const GEEX_LOGIN_PATH = new InjectionToken<string>("GEEX_LOGIN_PATH", {
  providedIn: "root",
  factory: () => "/authentication/login",
});

/** Called after navigating to login. Defaults to `window.clearHistory`. */
export const GEEX_AFTER_LOGIN_NAVIGATE = new InjectionToken<() => void>("GEEX_AFTER_LOGIN_NAVIGATE", {
  providedIn: "root",
  factory: () => () => window.clearHistory(),
});

/** API base URL for relative HTTP requests (host `environment.api.baseUrl`). */
export const GEEX_API_BASE_URL = new InjectionToken<string>("GEEX_API_BASE_URL");
