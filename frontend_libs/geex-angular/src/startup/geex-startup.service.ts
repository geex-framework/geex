import { inject, Injectable, Injector } from "@angular/core";
import { Router } from "@angular/router";
import { OAuthErrorEvent, OAuthService } from "angular-oauth2-oidc";
import { NzModalService } from "ng-zorro-antd/modal";
import { filter, firstValueFrom, interval, map, takeUntil, timer } from "rxjs";

import { ACLService } from "@delon/acl";
import { Menu, MenuService, SettingsService } from "@delon/theme";

import { GeexAuthLogin } from "../auth/login";
import { DebuggerBlockerService } from "../debugger-blocker.service";
import { Geex } from "../geex";
import { GEEX_AFTER_LOGIN_NAVIGATE, GEEX_LOGIN_PATH } from "../http/tokens";
import { GEEX_DEFAULT_MENUS, GEEX_MENU_CONTRIBUTIONS } from "../menu-contribution";
import { GeexModuleActivation } from "../module-activation";
import { GEEX_MODULE_CONTRIBUTIONS } from "../module-contribution";
import { GEEX_I18N, GEEX_I18N_SERVICE } from "../delon/tokens";
import { GEEX_LOCALIZATION_DATA_SETTING, GEEX_LOCALIZATION_LANGUAGE_SETTING } from "../i18n/tokens";
import { GEEX_APP_MENU_SETTING, GEEX_APP_NAME_SETTING } from "../settings-setting-names";
import { GEEX_SUPER_ADMIN_USER_ID } from "../tokens/identity.tokens";
import type { GeexStartupI18nAdapter, TenantIssue } from "./types";
import { GEEX_EXCEPTION_500_PATH, GEEX_SESSION_TERMINATED_COPY, GEEX_STARTUP_OPTIONS } from "./tokens";

const autoLoginTarget = "geex.authentication.autoLoginTarget";

// Older hosts accepted arbitrary JSON. Keep an invalid branch from breaking sign-in.
function hasValidMenuShape(item: unknown): boolean {
  if (!item || typeof item !== "object" || Array.isArray(item)) return false;
  const { children } = item as Menu;
  return children == null || (Array.isArray(children) && children.every(hasValidMenuShape));
}

/**
 * Single bootstrap entry for app session.
 *
 * Confirm the deep-link tenant before exchanging a code or restoring a session.
 * A failed link can only display the tenant recovery page until the next page load.
 * Login pages must not call tryLogin/load for OIDC callbacks.
 * Password / WeChat token handoff uses initCodeFlow → IdP → this bootstrap again.
 */
@Injectable()
export class GeexStartupService {
  private readonly options = inject(GEEX_STARTUP_OPTIONS);
  private readonly injector = inject(Injector);
  private readonly geex = inject(Geex);
  private readonly activation = inject(GeexModuleActivation);
  private readonly oAuthService = inject(OAuthService);
  private readonly login = inject(GeexAuthLogin);
  private readonly aclService = inject(ACLService);
  private readonly settingsService = inject(SettingsService);
  private readonly router = inject(Router);
  private readonly modalService = inject(NzModalService);
  private readonly menuService = inject(MenuService);
  private readonly loginPath = inject(GEEX_LOGIN_PATH);
  private readonly afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
  private readonly superAdminUserId = inject(GEEX_SUPER_ADMIN_USER_ID);
  private readonly exception500Url = inject(GEEX_EXCEPTION_500_PATH);
  private readonly I18N = inject(GEEX_I18N);
  private readonly sessionTerminatedCopy = inject(GEEX_SESSION_TERMINATED_COPY);
  private readonly defaultMenus = inject(GEEX_DEFAULT_MENUS);
  private readonly debuggerBlocker = inject(DebuggerBlockerService);

  private recovery?: { code: string; issue: TenantIssue; retry(): void; finish(): void };

  /** Only the recovery route may match until a retry or an explicit selection reloads the app. */
  get tenantRecovery() {
    return this.recovery;
  }

  get startupRetryUrl(): string | undefined {
    const url = new URL(location.href);
    if (url.pathname !== new URL(this.exception500Url, url.origin).pathname) return undefined;
    return this.retryTarget(history.state?.geexStartupTarget);
  }

  private retryTarget(href: unknown): string | undefined {
    if (typeof href !== "string" || !URL.canParse(href)) return undefined;
    const target = new URL(href);
    const { origin } = new URL(location.href);
    if (target.origin !== origin || target.username || target.password) return undefined;
    if (target.pathname === new URL(this.exception500Url, origin).pathname) return undefined;
    // Authorization responses can contain one-time credentials. Business pages may use code/state as filters.
    const callback = this.oAuthService.redirectUri || this.loginPath;
    if (!URL.canParse(callback, origin)) return undefined;
    if (target.pathname === new URL(callback, origin).pathname || target.pathname === new URL(this.loginPath, origin).pathname) {
      return undefined;
    }
    return target.href;
  }

  private bootstrapPromise: Promise<boolean> | null = null;
  private bootstrapped = false;
  private sessionWatchStarted = false;
  private autoLoginPending = false;

  /** Resolves to true if startup handed off to the issuer. Module initializers must finish before this resolves. */
  get pendingAutoLoginRedirect(): Promise<boolean> | null {
    return this.bootstrapPromise;
  }

  /** APP_INITIALIZER entry. Safe to call concurrently; runs the bootstrap pipeline once. */
  async load(): Promise<void> {
    if (this.bootstrapped) {
      return;
    }
    this.bootstrapPromise ??= this.bootstrap().then(() => this.autoLoginPending).finally(() => {
      this.bootstrapPromise = null;
    });
    await this.bootstrapPromise;
  }

  private async bootstrap(): Promise<void> {
    try {
      this.debuggerBlocker.init();
      this.oAuthService.configure(this.options.oauth.getConfig());
      await this.activation.load();
      const tenantConfirmed = await this.confirmTenant();
      if (this.tenantRecovery) {
        await this.geex.ui.init();
        await this.geex.multiTenant?.init();
        this.bootstrapped = true;
        return;
      }
      if (tenantConfirmed) await this.tryOidcCodeCallback();
      this.ensureSessionWatch();
      await this.geex.init();
      await this.bindUiSession();
      // initCodeFlow schedules navigation asynchronously. Guards can run before the browser leaves.
      if (tenantConfirmed && (!this.geex.multiTenant || this.geex.multiTenant.ready())) {
        await this.tryAutoOAuthLogin();
      }
      this.bootstrapped = true;
    } catch (error) {
      const target = this.startupRetryUrl ?? this.retryTarget(location.href);
      await this.router.navigateByUrl(this.exception500Url, {
        replaceUrl: true,
        state: target ? { geexStartupTarget: target } : undefined,
      });
      console.error(error);
    }
  }

  private async tryOidcCodeCallback(): Promise<void> {
    const url = new URL(location.href);
    const state = url.searchParams.get("state");
    const code = url.searchParams.get("code");
    const error = url.searchParams.get("error");
    if ((!code && !error) || state?.startsWith("WechatWeb")) return;

    // The OAuth client removes code and state before it validates them. Business routes own their query parameters.
    const callback = new URL(this.oAuthService.redirectUri || this.loginPath, url.origin);
    if (url.origin !== callback.origin || url.pathname !== callback.pathname) return;

    const pending = sessionStorage.getItem(autoLoginTarget);
    sessionStorage.removeItem(autoLoginTarget);
    if (!code) {
      // An anonymous authorization challenge needs a local login. Only reuse this tab's own return path.
      if (pending && (error === "access_denied" || error === "login_required") &&
          state?.endsWith(this.oAuthService.nonceStateSeparator + encodeURIComponent(pending))) {
        const login = new URL(this.loginPath, url.origin);
        login.searchParams.set("redirect_uri", pending);
        history.replaceState(history.state, "", this.oAuthService.hasValidAccessToken() ? url.origin + pending : login.href);
      }
      return;
    }

    // Discovery aligns issuer/jwks before tryLogin (id_token validation). tokenEndpoint alone is not enough.
    try {
      await this.oAuthService.loadDiscoveryDocument();
    } catch (err) {
      console.error(err);
    }
    await this.ensureOAuthTokenEndpoint();
    await this.oAuthService.tryLogin();
  }

  /** Fill tokenEndpoint gaps after discovery (or when discovery is unreachable). */
  private async ensureOAuthTokenEndpoint(): Promise<void> {
    if (this.oAuthService.tokenEndpoint) {
      return;
    }
    const issuer = this.oAuthService.issuer?.replace(/\/?$/, "/");
    if (issuer) {
      this.oAuthService.tokenEndpoint = `${issuer}idsvr/token`;
      return;
    }
    throw new Error(
      "OAuth tokenEndpoint is not configured. Set AuthConfig.tokenEndpoint (e.g. {issuer}/idsvr/token) or make OIDC discovery reachable.",
    );
  }

  private async bindUiSession(): Promise<void> {
    if (!this.oAuthService.hasValidAccessToken()) {
      return;
    }
    const user = await this.resolveAuthUser();
    if (!user) {
      console.error("bindUiSession: currentUser did not resolve the access token's user");
      this.oAuthService.logOut(true);
      return;
    }
    this.settingsService.setUser({
      avatar: user.avatarFile?.url,
      id: user.id,
      phoneNumber: user.phoneNumber,
      email: user.email,
      username: user.username,
      roleName: user.roleNames,
    });
    const adminId = this.superAdminUserId;
    if (user.id == adminId) {
      this.aclService.setFull(true);
    } else {
      this.aclService.setRole(user.permissions);
    }
    type SettingRow = { name?: string; value?: unknown };
    const settingsModule = this.geex["settings"] as { settings: () => SettingRow[] } | undefined;
    const settings = settingsModule?.settings?.() ?? [];
    const appName = settings.find(x => x?.name == GEEX_APP_NAME_SETTING)?.value;
    if (appName) {
      this.settingsService.setApp({ name: appName as string });
    }
    let menus = this.defaultMenus.map(menu => ({
      ...menu,
      children: menu.children ? [...menu.children] : menu.children,
    })) as Menu[];
    const settingMenus = settings.find(x => x?.name == GEEX_APP_MENU_SETTING)?.value;
    if (Array.isArray(settingMenus) && settingMenus.length && settingMenus.every(hasValidMenuShape)) {
      menus = (settingMenus as Menu[]).map(menu => ({
        ...menu,
        children: menu.children ? [...menu.children] : menu.children,
      }));
    }
    const contributions = this.injector.get(GEEX_MENU_CONTRIBUTIONS, []);
    const contributedGroups: Menu[] = [];
    for (const contribution of contributions) {
      for (const item of (await contribution.resolve(user)) as Menu[]) {
        if (item.group === true) {
          contributedGroups.push(item);
          continue;
        }
        // Leaf items must stay under a group. Delon top-level `group !== false` renders
        // as a non-clickable title without icons; never promote bare leaves to top-level.
        const leaf: Menu = {
          ...item,
          group: false,
          children: Array.isArray(item.children) ? item.children : [],
        };
        const existing = leaf.link ? this.findMenuByLink(menus, leaf.link) : undefined;
        if (existing) {
          Object.assign(existing, leaf, { hide: leaf.hide ?? false, group: false });
          continue;
        }
        const systemConfigGroup = this.findSystemConfigGroup(menus);
        if (systemConfigGroup) {
          systemConfigGroup.children = [...(systemConfigGroup.children ?? []), leaf];
        } else {
          contributedGroups.push({
            group: true,
            hideInBreadcrumb: true,
            open: true,
            text: this.I18N.Geex.systemConfig,
            i18n: "Common.menu.systemConfig",
            children: [leaf],
          });
        }
      }
    }
    const modules = this.injector.get(GEEX_MODULE_CONTRIBUTIONS, []);
    const visibleMenus = (items: Menu[]): Menu[] => items.flatMap(item => {
      if (modules.some(module => module.isMenuVisible?.(item) === false)) return [];
      if (!item.children?.length) return [item];
      const children = visibleMenus(item.children);
      return children.length || item.link || item.externalLink ? [{ ...item, children }] : [];
    });
    this.menuService.add(visibleMenus([...menus, ...contributedGroups]));
    this.menuService.resume();
    const i18n = this.resolveI18nAdapter();
    const translations = settings.find(x => x?.name == GEEX_LOCALIZATION_DATA_SETTING)?.value;
    if (translations && typeof translations === "object") i18n?.merge(translations);
    const backendLang = settings.find(x => x?.name == GEEX_LOCALIZATION_LANGUAGE_SETTING)?.value as string | undefined;
    if (backendLang) {
      this.settingsService.setLayout("lang", backendLang);
      i18n?.use(backendLang);
    } else {
      const cachedLang = this.settingsService.layout.lang as string | undefined;
      if (cachedLang) {
        i18n?.use(cachedLang);
      }
    }
  }

  /** The issuer owns the first guarded navigation while the current document is leaving. */
  consumeAutoLoginRedirect(): boolean {
    if (!this.autoLoginPending) return false;
    this.autoLoginPending = false;
    return true;
  }

  async tryAutoOAuthLogin(): Promise<void> {
    const url = new URL(location.href);
    if (!url.searchParams.get("_autoLogin")) return;

    url.searchParams.delete("_autoLogin");
    const target = url.pathname + url.search + url.hash;
    history.replaceState(history.state, "", url.href);
    sessionStorage.setItem(autoLoginTarget, target);
    this.login.start(target);
    this.autoLoginPending = true;
  }

  private findMenuByLink(menus: Menu[], link: string): Menu | undefined {
    for (const menu of menus) {
      if (menu.link === link) {
        return menu;
      }
      if (menu.children?.length) {
        const found = this.findMenuByLink(menu.children, link);
        if (found) {
          return found;
        }
      }
    }
    return undefined;
  }

  private findSystemConfigGroup(menus: Menu[]): Menu | undefined {
    return menus.find(
      m =>
        m.i18n === "Common.menu.systemConfig" ||
        m.i18n === "menu.systemConfig" ||
        m.children?.some(
          c =>
            c.link === "/settings" ||
            c.link === "/tenant" ||
            c.link === "/blob-storage" ||
            c.link === "/mocking" ||
            c.i18n === "Common.menu.settings" ||
            c.i18n === "Common.menu.tenant" ||
            c.i18n === "Mocking.title",
        ),
    );
  }

  private resolveI18nAdapter(): GeexStartupI18nAdapter | null {
    const service = this.injector.get(GEEX_I18N_SERVICE, null);
    if (service && typeof (service as GeexStartupI18nAdapter).merge === "function" && typeof (service as GeexStartupI18nAdapter).use === "function") {
      return service as GeexStartupI18nAdapter;
    }
    return null;
  }

  /** Safe read: guardedSignal throws before auth.init finishes. */
  private readAuthUser() {
    try {
      return this.geex.authentication.user() ?? undefined;
    } catch {
      return undefined;
    }
  }

  /**
   * After OIDC, auth.init may have finished with a null user (token race) or still be settling.
   * Never throw EmptyError into bootstrap (that becomes the 500 page).
   */
  private async resolveAuthUser() {
    let user = this.readAuthUser();
    if (user) {
      return user;
    }
    await this.geex.authentication.init(true);
    user = this.readAuthUser();
    if (user) return user;
    return firstValueFrom(
      interval(100).pipe(
        filter(() => this.readAuthUser() != undefined),
        map(() => this.readAuthUser()),
        takeUntil(timer(5000)),
      ),
      { defaultValue: undefined },
    );
  }

  private async confirmTenant(): Promise<boolean> {
    const url = new URL(location.href);
    const failed = history.state?.geexTenantTarget;
    if (typeof failed === "string" && url.href === new URL(this.loginPath, url.origin).href && URL.canParse(failed)) {
      const target = new URL(failed);
      if (target.origin === url.origin && target.searchParams.has("__tenant")) {
        return this.recoverTenant(target, history.state.geexTenantIssue);
      }
    }
    const code = url.searchParams.get("__tenant");
    if (code === null) return true;

    const tenants = this.geex.multiTenant;
    // An explicit host link is still valid when only the host exists.
    const result = code === "" && tenants && !tenants.enabled() ? "applied" : await tenants?.switchTenant(code);
    if (result === "superseded") return false;
    if (result !== "applied") return this.recoverTenant(url, result);
    url.searchParams.delete("__tenant");
    history.replaceState(history.state, "", url.href);
    return true;
  }

  private recoverTenant(target: URL, reason: unknown): false {
    const issue: TenantIssue = reason === "invalid" || reason === "disabled" ? reason : "unavailable";
    // Keep the link on this history entry only. Reloading the login page must not resume the old session.
    history.replaceState({ ...history.state, geexTenantTarget: target.href, geexTenantIssue: issue }, "", this.loginPath);
    this.recovery = {
      code: target.searchParams.get("__tenant")!,
      issue,
      retry: () => location.replace(target.href),
      finish: () => {
        const { geexTenantTarget, geexTenantIssue, ...state } = history.state;
        history.replaceState(state, "", this.loginPath);
      },
    };
    return false;
  }

  private ensureSessionWatch(): void {
    if (this.sessionWatchStarted) {
      return;
    }
    this.sessionWatchStarted = true;
    this.oAuthService.setupAutomaticSilentRefresh();
    this.oAuthService["initSessionCheck"]();
    const loginUrl = this.loginPath;
    const modalCopy = this.sessionTerminatedCopy;
    this.oAuthService.events.subscribe(e => {
      if (e instanceof OAuthErrorEvent && (e.reason as { status?: number } | undefined)?.status == 401) {
        this.oAuthService.logOut(true);
      }
      if (e.type == "session_terminated") {
        console.error(e);
        this.modalService.info({
          nzTitle: modalCopy.title ?? this.I18N.Geex.session.changed,
          nzOkText: modalCopy.okText ?? this.I18N.Geex.confirm,
          nzOnOk: async () => {
            this.settingsService.setUser({});
            this.aclService.set({});
            await this.router.navigateByUrl(loginUrl).then(() => {
              this.afterLoginNavigate();
            });
          },
          nzClosable: false,
        });
      }
    });
  }
}
