import * as i0 from '@angular/core';
import { signal, InjectionToken, runInInjectionContext, makeEnvironmentProviders, Injector, inject, Injectable, ApplicationInitStatus, ErrorHandler, Component, DestroyRef, computed, provideAppInitializer, provideEnvironmentInitializer, importProvidersFrom, ChangeDetectorRef, effect, untracked, input, contentChild, Directive, output, ViewEncapsulation, viewChild, ElementRef, afterRenderEffect, afterNextRender, isDevMode, NgZone, ChangeDetectionStrategy, isSignal } from '@angular/core';
import { fromEvent, BehaviorSubject, Subject, Observable, throwError, of, filter, take, firstValueFrom, interval, map as map$1, takeUntil, timer, from, isObservable, lastValueFrom, switchMap } from 'rxjs';
import { debounceTime, map, exhaustMap, mergeMap, catchError, finalize, filter as filter$1 } from 'rxjs/operators';
import { toSignal, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpContextToken, HttpContext, HttpErrorResponse, HttpResponseBase, HttpHeaders, HTTP_INTERCEPTORS } from '@angular/common/http';
import { InMemoryCache, ApolloLink, CombinedGraphQLErrors, ServerError } from '@apollo/client';
import { ErrorLink } from '@apollo/client/link/error';
import { GraphQLWsLink } from '@apollo/client/link/subscriptions';
import { Apollo, APOLLO_OPTIONS, APOLLO_NAMED_OPTIONS, gql } from 'apollo-angular';
import { HttpLink } from 'apollo-angular/http';
import extractFiles from 'extract-files/extractFiles.mjs';
import isExtractableFile from 'extract-files/isExtractableFile.mjs';
import { createClient } from 'graphql-ws';
import json5 from 'json5';
import { getOperationAST } from 'graphql';
import { Router, NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped, NavigationStart, DefaultUrlSerializer, UrlTree, RouteReuseStrategy, ActivatedRoute, RouterLink, RoutesRecognized, PRIMARY_OUTLET, ChildrenOutletContexts, ActivatedRouteSnapshot } from '@angular/router';
import { ALAIN_I18N_TOKEN, SettingsService, MenuService, en_US, zh_CN, DelonLocaleService, ModalHelper, TitleService, AlainThemeModule } from '@delon/theme';
import { OAuthService, OAuthErrorEvent } from 'angular-oauth2-oidc';
import { NzModalService, NzModalState, NZ_MODAL_DATA, NzModalRef } from 'ng-zorro-antd/modal';
import { NzNotificationService } from 'ng-zorro-antd/notification';
import * as _ from 'lodash-es';
import { escape, isEqual, cloneDeep, merge } from 'lodash-es';
import { NzMessageService } from 'ng-zorro-antd/message';
import { ACLService } from '@delon/acl';
import { registerLocaleData, Location, NgTemplateOutlet, DOCUMENT, formatDate } from '@angular/common';
import ngEn from '@angular/common/locales/en';
import ngZh from '@angular/common/locales/zh';
import { TranslateService, TranslateModule, TranslateLoader } from '@ngx-translate/core';
import { enUS as enUS$1, zhCN as zhCN$1 } from 'date-fns/locale';
import kiwiIntl from 'kiwi-intl';
import { en_US as en_US$1, zh_CN as zh_CN$1, NzI18nService } from 'ng-zorro-antd/i18n';
import gql$1 from 'graphql-tag';
import SparkMD5 from 'spark-md5';
import { FormBuilder, FormControl, AbstractControl } from '@angular/forms';
import { ReuseTabService, ReuseTabStrategy, REUSE_TAB_CACHED_MANAGER, ReuseTabMatchMode, ReuseTabComponent, provideReuseTabConfig } from '@delon/abc/reuse-tab';
import { LoadingService } from '@delon/abc/loading';
import { match } from 'ts-pattern';
import { addDays, startOfDay, addYears, addMonths, addWeeks, addHours, addMinutes, addSeconds, addMilliseconds } from 'date-fns';
import * as i1$2 from '@delon/abc/footer-toolbar';
import { FooterToolbarModule } from '@delon/abc/footer-toolbar';
import * as i1 from '@delon/abc/page-header';
import { PageHeaderModule } from '@delon/abc/page-header';
import * as i2 from 'ng-zorro-antd/breadcrumb';
import { NzBreadCrumbModule } from 'ng-zorro-antd/breadcrumb';
import * as i1$1 from 'ng-zorro-antd/button';
import { NzButtonModule } from 'ng-zorro-antd/button';
import * as i6 from 'ng-zorro-antd/icon';
import { NzIconModule } from 'ng-zorro-antd/icon';
import * as i2$1 from 'ng-zorro-antd/core/transition-patch';
import * as i5 from 'ng-zorro-antd/card';
import { NzCardModule } from 'ng-zorro-antd/card';
import * as i7 from 'ng-zorro-antd/spin';
import { NzSpinModule } from 'ng-zorro-antd/spin';
import * as i8 from 'ng-zorro-antd/tooltip';
import { NzToolTipModule } from 'ng-zorro-antd/tooltip';
import * as i3 from 'ng-zorro-antd/core/wave';
import { SFComponent, DelonFormModule } from '@delon/form';
import * as i1$3 from '@delon/abc/st';
import { STComponent, STModule } from '@delon/abc/st';
import { XlsxService } from '@delon/abc/xlsx';
import { deepGet, deepCopy } from '@delon/util';
import * as i2$2 from 'ng-zorro-antd/alert';
import { NzAlertModule } from 'ng-zorro-antd/alert';
import * as i1$4 from 'ng-zorro-antd/result';
import { NzResultModule } from 'ng-zorro-antd/result';
import { List } from 'linqts-camelcase';

function guardedSignal(innerSignal, isInitialized) {
    const guard = (() => {
        if (!isInitialized()) {
            throw new Error(`GuardedSignal not initialized. isInitialized: ${isInitialized.toString()}`);
        }
        return innerSignal();
    });
    if ("set" in innerSignal) {
        guard.set = innerSignal.set.bind(innerSignal);
        guard.update = innerSignal.update.bind(innerSignal);
    }
    if ("asReadonly" in innerSignal) {
        guard.asReadonly = innerSignal.asReadonly.bind(innerSignal);
    }
    return guard;
}

const ExtensionModule = {};
function createUiModule(_injector) {
    const _fullScreenSignal = signal(false, ...(ngDevMode ? [{ debugName: "_fullScreenSignal" }] : []));
    const isMobileViewport = () => window.innerHeight / window.innerWidth >= 1.5;
    const _isMobile = toSignal(fromEvent(window, "resize").pipe(debounceTime(200), map(isMobileViewport)), { initialValue: isMobileViewport() });
    let _initialized = false;
    let _initPromise = null;
    const module = {
        fullScreen: guardedSignal(_fullScreenSignal, () => _initialized),
        isMobile: guardedSignal(_isMobile, () => _initialized),
        activeRoutedComponent: undefined,
        init: (force = false) => {
            if (force) {
                _initPromise = null;
                _initialized = false;
            }
            if (!_initPromise) {
                _initPromise = (async () => {
                    _initialized = true;
                })();
            }
            return _initPromise;
        },
    };
    return module;
}

let geex;
let Geex = new InjectionToken("Geex");
function configGeex(injector, overrides = {}, contributions = []) {
    runInInjectionContext(injector, () => {
        const modules = {
            ui: createUiModule(injector),
        };
        const moduleRecord = modules;
        for (const contribution of contributions) {
            const contributedModules = contribution.createModules({
                injector,
                modules,
            });
            for (const [name, module] of Object.entries(contributedModules)) {
                if (name === "init" || name in modules) {
                    throw new Error(`Geex module "${name}" is already registered.`);
                }
                moduleRecord[name] = module;
            }
        }
        Object.assign(modules, overrides);
        let pending;
        let initialized = new Map();
        modules.init ??= (force = false) => {
            if (!force && pending)
                return pending;
            if (force)
                initialized = new Map();
            const completed = initialized;
            const entries = Object.entries(moduleRecord).filter(([key]) => key !== "init");
            const attempt = Promise.all(entries.map(async ([key, mod]) => {
                if (completed.has(key))
                    return [key, completed.get(key)];
                try {
                    const value = await mod.init(force);
                    completed.set(key, value);
                    return [key, value];
                }
                catch (err) {
                    console.error(err);
                    return [key, null];
                }
            })).then(values => {
                if (pending === attempt && completed.size !== entries.length)
                    pending = undefined;
                return Object.fromEntries(values);
            });
            pending = attempt;
            return attempt;
        };
        geex = modules;
    });
}

const GEEX_MODULE_CONTRIBUTIONS = new InjectionToken("GEEX_MODULE_CONTRIBUTIONS");
function provideGeexModuleContribution(contribution) {
    return makeEnvironmentProviders([
        {
            provide: GEEX_MODULE_CONTRIBUTIONS,
            multi: true,
            useValue: contribution,
        },
    ]);
}

function provideGeexCommon(overrides = {}, extensions = {}) {
    return [
        {
            provide: Geex,
            useFactory: (injector) => {
                const contributions = inject(GEEX_MODULE_CONTRIBUTIONS, { optional: true }) ?? [];
                const mergedModules = {
                    ...extensions,
                    ...overrides,
                };
                configGeex(injector, mergedModules, contributions);
                return geex;
            },
            deps: [Injector],
        },
    ];
}

class GeexSubscriptionConnection {
    state = new BehaviorSubject("disconnected");
    changes = this.state.asObservable();
    update(state) { this.state.next(state); }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexSubscriptionConnection, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexSubscriptionConnection, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexSubscriptionConnection, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

// Interceptors run before the mutation can discard a late reply.
const CURRENT_CREATE_DRAFT = new HttpContextToken(() => undefined);
// Match the actual root field, independent of the operation name, alias or variable name.
function ordinaryCreate(document, context) {
    if (context?.geexReconciledCreate === true)
        return false;
    const operation = getOperationAST(document);
    if (operation?.operation !== "mutation" || operation.selectionSet.selections.length !== 1)
        return false;
    const [field] = operation.selectionSet.selections;
    if (field?.kind !== "Field" || !/^create(?:[A-Z_]|$)/.test(field.name.value))
        return false;
    return !field.arguments?.some(arg => arg.name.value === "id");
}
/** For operations that reconcile the original request themselves, including after a lost receipt. */
const RECONCILED_CREATE = { geexReconciledCreate: true };
class MutationRequest {
    current;
    httpContext;
    constructor(current) {
        this.current = current;
    }
    get creating() {
        return this.httpContext !== undefined;
    }
    forCreate() {
        this.httpContext ??= new HttpContext().set(CURRENT_CREATE_DRAFT, this.current);
        return { httpContext: this.httpContext };
    }
}

/**
 * Host provides AlainI18NService-compatible instance (e.g. `GeexI18nService`).
 */
const GEEX_I18N_SERVICE = new InjectionToken("GEEX_I18N_SERVICE");
/**
 * Typed kiwi/i18n dictionary (augment `GeexI18n` in the host app).
 */
const GEEX_I18N = new InjectionToken("GEEX_I18N");
/**
 * Typed AppPermission enum/map (augment `GeexAppPermission` in the host app).
 */
const GEEX_APP_PERMISSION = new InjectionToken("GEEX_APP_PERMISSION");

/** Keep relative URLs and existing parameters byte-for-byte, including any explicit tenant. */
function withTenantQuery(url, tenant) {
    const hash = url.indexOf("#");
    const target = hash < 0 ? url : url.slice(0, hash);
    const query = target.indexOf("?");
    if (query >= 0 && new URLSearchParams(target.slice(query + 1)).has("__tenant"))
        return url;
    const separator = query < 0 ? "?" : target.endsWith("?") || target.endsWith("&") ? "" : "&";
    return target + separator + "__tenant=" + encodeURIComponent(tenant) + url.slice(target.length);
}

const GEEX_STARTUP_OPTIONS = new InjectionToken("GEEX_STARTUP_OPTIONS");
const GEEX_EXCEPTION_500_PATH = new InjectionToken("GEEX_EXCEPTION_500_PATH", {
    providedIn: "root",
    factory: () => "/exception/500",
});
const GEEX_SESSION_TERMINATED_COPY = new InjectionToken("GEEX_SESSION_TERMINATED_COPY", {
    providedIn: "root",
    factory: () => ({}),
});

const zhCN = {
    Geex: {
        approvalStatus: { Default: "待上报", Approved: "已审批", Submitted: "已上报" },
        systemConfig: "系统及配置",
        create: "新增",
        save: "保存",
        back: "返回",
        refresh: "刷新",
        editLoadFailed: "编辑内容加载失败, 请刷新重试.",
        exception: {
            forbidden: "403 无权访问",
            forbiddenHint: "当前账号没有访问此页面的权限.",
            notFound: "404 页面不存在",
            notFoundHint: "请检查链接是否正确, 或返回首页.",
            serverError: "500 服务异常",
            serverErrorHint: "服务暂时无法完成请求, 请稍后再试.",
            profile: "个人中心",
            switchAccount: "切换账号",
            home: "返回首页",
            retry: "重试",
        },
        selectAll: "全选",
        selectAllHint: "选择当前查询条件下所有页的记录",
        crossSelection: "已跨页选择 {count} 项",
        listPageFailed: "列表数据不完整, 请刷新重试.",
        pickFailed: "未能获取全部记录, 请刷新后重试",
        selectionRemoved: "已从选中项中移除 {count} 条不再匹配的记录",
        export: "导出",
        exportFailed: "导出失败, 请重试",
        query: "查询",
        resetFilters: "重置",
        activeFilters: "已用 {count} 项",
        yes: "是",
        no: "否",
        selection: "已选择 {count} 项",
        clearSelection: "清空选择",
        expandFilters: "展开筛选",
        collapseFilters: "收起筛选",
        cancel: "取消",
        pagination: "当前 {{range[0]}}-{{range[1]}} 条，共 {{total}} 条记录",
        confirm: "确认",
        session: {
            changed: "检测到账号切换, 请重新登入",
            expired: "当前登录会话已失效或超时，是否重新登录？",
            logoutFailed: "退出登录未成功, 请重试.",
        },
        mutation: {
            unconfirmed: "操作结果未确认, 请刷新后重试.",
            checkCreate: "新增结果未确认. 请另开列表核对, 无查询权限时请联系有权限的同事协助核实.",
            verifyCreateTitle: "新增结果未确认",
            verifyCreate: "请另开列表核对, 无查询权限时请联系有权限的同事协助核实. 仅在确认未创建后继续, 然后再次主动提交.",
            notCreated: "已核实未创建",
            conflictTitle: "数据已发生变化",
            comparison: "请核对改动. 刷新会丢弃草稿. 选择允许覆盖后将保留你修改的字段, 仍需点击保存.",
            reviewOnly: "当前操作需要重新核对. 刷新会丢弃未提交的修改.",
            overwrite: "保留修改并允许本次覆盖",
            field: "字段", baseline: "原值", latest: "最新值", draft: "我的修改", unchanged: "沿用最新值",
            changedAgain: "数据再次变化, 请重新核对后保存.",
            conflictMessage: "当前数据已被其他操作修改, 本次提交未保存. 请刷新后重新填写.",
            draftChanged: "表单数据已更新. 刷新将丢弃当前未提交的输入, 请核对后重新填写.",
            selectionChanged: "操作范围已变化, 本次提交未保存. 请刷新后重新选择.",
            keepDraft: "暂不刷新",
            refreshData: "刷新数据",
            missingId: "选中记录缺少标识",
            selectOne: "至少选择一项",
            confirmDelete: "确认删除吗?",
            success: "操作成功",
        },
        http: {
            error: "请求错误 {status}",
            warning: "请求警告 {status}",
            graphqlError: "GraphQL 返回错误",
            graphqlPartial: "GraphQL 部分错误",
            unknown: "请求失败, 请稍后重试.",
            status: {
                200: "服务器成功返回请求的数据。",
                201: "新建或修改数据成功。",
                202: "一个请求已经进入后台排队（异步任务）。",
                204: "删除数据成功。",
                400: "发出的请求有错误，服务器拒绝处理。",
                401: "用户没有权限（令牌、用户名、密码错误）。",
                403: "当前登录的用户没有对应的权限。",
                404: "请求针对的记录不存在。",
                406: "请求的格式不受支持。",
                409: "请求与当前数据冲突, 请核对最新记录后重试.",
                410: "请求的资源已被永久删除。",
                422: "当创建一个对象时，发生一个验证错误。",
                500: "服务器发生错误，如有疑问，请联系管理员。",
                502: "网关错误。",
                503: "服务不可用，服务器暂时过载或维护。",
                504: "网关超时。",
            },
        },
        editDraft: {
            noChanges: "没有需要保存的更改.",
            saving: "正在保存, 请稍候.",
            currentPage: "当前页面",
            unsavedTitle: "{page}有尚未保存的更改",
            discardWarning: "放弃更改后, 已填写的内容将丢失.",
            keepEditing: "继续编辑",
            discardChanges: "放弃更改",
        },
    },
};
const enUS = {
    Geex: {
        approvalStatus: { Default: "Pending submission", Approved: "Approved", Submitted: "Submitted" },
        systemConfig: "System configuration",
        create: "Add",
        save: "Save",
        back: "Back",
        refresh: "Refresh",
        editLoadFailed: "Could not load the editor. Refresh to try again.",
        exception: {
            forbidden: "403 Access denied",
            forbiddenHint: "Your account does not have permission to view this page.",
            notFound: "404 Page not found",
            notFoundHint: "Check the link or return to the home page.",
            serverError: "500 Service error",
            serverErrorHint: "The service could not complete your request. Please try again later.",
            profile: "Profile",
            switchAccount: "Switch account",
            home: "Back to home",
            retry: "Retry",
        },
        selectAll: "Select all",
        selectAllHint: "Select all matching records across pages",
        crossSelection: "{count} selected across pages",
        listPageFailed: "The list is incomplete. Refresh and try again.",
        pickFailed: "Could not load all records. Refresh and try again.",
        selectionRemoved: "Removed {count} selected records that no longer match.",
        export: "Export",
        exportFailed: "Export failed. Try again.",
        query: "Search",
        resetFilters: "Reset",
        activeFilters: "{count} applied",
        yes: "Yes",
        no: "No",
        selection: "{count} selected",
        clearSelection: "Clear selection",
        expandFilters: "More filters",
        collapseFilters: "Fewer filters",
        cancel: "Cancel",
        pagination: "{{range[0]}}-{{range[1]}} of {{total}} records",
        confirm: "Confirm",
        session: {
            changed: "Account changed. Please sign in again.",
            expired: "Your session has expired. Sign in again?",
            logoutFailed: "Sign out failed. Please try again.",
        },
        mutation: {
            unconfirmed: "The result could not be confirmed. Refresh and try again.",
            checkCreate: "Creation is unconfirmed. Check the list in another tab or ask someone with list access to verify.",
            verifyCreateTitle: "Creation is unconfirmed",
            verifyCreate: "Check the list in another tab or ask someone with list access to verify. Confirm only if the record was not created, then submit again.",
            notCreated: "I verified it was not created",
            conflictTitle: "Data has changed",
            comparison: "Review the changes. Reload discards the draft. Allow overwrite keeps only your edits for the next save.",
            reviewOnly: "Review the latest data before continuing. Reload discards unsaved edits.",
            overwrite: "Keep edits and allow overwrite once",
            field: "Field", baseline: "Original", latest: "Latest", draft: "My edits", unchanged: "Use latest",
            changedAgain: "Data changed again. Review before saving.",
            conflictMessage: "Another operation changed this data. Your changes were not saved. Refresh and fill in the form again.",
            draftChanged: "The form has changed. Refreshing will discard unsaved input. Review the latest data and re-enter your changes.",
            selectionChanged: "The affected records have changed. Nothing was saved. Refresh and select the records again.",
            keepDraft: "Keep current data",
            refreshData: "Refresh data",
            missingId: "A selected record has no ID.",
            selectOne: "Select at least one record.",
            confirmDelete: "Delete the selected records?",
            success: "Operation successful",
        },
        http: {
            error: "Request error {status}",
            warning: "Request warning {status}",
            graphqlError: "GraphQL request failed.",
            graphqlPartial: "GraphQL returned partial data.",
            unknown: "Request failed. Please try again later.",
            status: {
                200: "The request succeeded.",
                201: "The record was created or updated.",
                202: "The request was queued.",
                204: "The record was deleted.",
                400: "The request is invalid.",
                401: "Sign in to continue.",
                403: "You do not have permission to perform this action.",
                404: "The requested record does not exist.",
                406: "Unsupported request format.",
                409: "The record has changed. Check the latest version and try again.",
                410: "This resource is no longer available.",
                422: "Validation failed. Check the data and try again.",
                500: "Server error. Contact an administrator if the problem persists.",
                502: "Bad gateway.",
                503: "The service is temporarily unavailable.",
                504: "Gateway timeout.",
            },
        },
        editDraft: {
            noChanges: "No changes to save.",
            saving: "Saving changes. Please wait.",
            currentPage: "This page",
            unsavedTitle: "{page} has unsaved changes",
            discardWarning: "Discarding these changes will erase your input.",
            keepEditing: "Keep editing",
            discardChanges: "Discard changes",
        },
    },
};
const geexI18nPacks = { "zh-cn": zhCN, "en-us": enUS };

function clearHistory() {
    history.pushState(null, "", location.href);
    window.onpopstate = function () {
        history.go(1);
    };
}
window.clearHistory = clearHistory;

/** Mark HTTP / GraphQL ops that should not show error UI. */
const SILENT_REQUEST = new HttpContextToken(() => false);
const GEEX_DEFAULT_HTTP_STATUS_MESSAGES = geexI18nPacks["zh-cn"].Geex.http.status;
/** Host overrides for individual status codes. */
const GEEX_HTTP_STATUS_MESSAGES = new InjectionToken("GEEX_HTTP_STATUS_MESSAGES", {
    providedIn: "root",
    factory: () => ({}),
});
/** Login route after 401 (default `/authentication/login`). */
const GEEX_LOGIN_PATH = new InjectionToken("GEEX_LOGIN_PATH", {
    providedIn: "root",
    factory: () => "/authentication/login",
});
/** Called after navigating to login. Defaults to `window.clearHistory`. */
const GEEX_AFTER_LOGIN_NAVIGATE = new InjectionToken("GEEX_AFTER_LOGIN_NAVIGATE", {
    providedIn: "root",
    factory: () => () => window.clearHistory(),
});
/** API base URL for relative HTTP requests (host `environment.api.baseUrl`). */
const GEEX_API_BASE_URL = new InjectionToken("GEEX_API_BASE_URL");

/**
 * Default Geex HTTP interceptor (localized messages, `/authentication/login`, tenant/Bearer headers).
 * Override via tokens or protected hooks; host may `extends` or provide callbacks.
 */
class GeexHttpInterceptor {
    injector = inject(Injector);
    oauthService = inject(OAuthService);
    modalSrv = inject(NzModalService);
    I18N = inject(GEEX_I18N);
    appInit = inject(ApplicationInitStatus);
    exception500Url = inject(GEEX_EXCEPTION_500_PATH);
    statusMessages = inject(GEEX_HTTP_STATUS_MESSAGES);
    loginPath = inject(GEEX_LOGIN_PATH);
    afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
    apiBaseUrl = inject(GEEX_API_BASE_URL, { optional: true }) ?? "";
    loginTrigger$ = new Subject();
    loginModal$;
    constructor() {
        this.loginModal$ = this.loginTrigger$.pipe(debounceTime(100), exhaustMap(() => {
            return new Observable(subscriber => {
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
        }));
        this.loginModal$.subscribe();
    }
    get notification() {
        return this.injector.get(NzNotificationService);
    }
    buildLoginConfirmOptions() {
        return { nzTitle: this.I18N.Geex.session.expired };
    }
    goTo(url) {
        this.injector
            .get(Router)
            .navigateByUrl(url, { skipLocationChange: true })
            .then(() => {
            this.afterLoginNavigate();
        });
    }
    isSilentRequest(req) {
        return req.context.get(SILENT_REQUEST) === true;
    }
    shouldAttachTenant() {
        return true;
    }
    showNotification(show) {
        if (this.appInit.done)
            return show();
        // During bootstrap the same failure can take over the whole page.
        void this.appInit.donePromise.then(() => {
            if (this.injector.get(Router, null)?.url !== this.exception500Url)
                show();
        }, show);
    }
    notifyHttpError(status, text) {
        this.showNotification(() => {
            this.notification.error(this.I18N.Geex.http.error.replace("{status}", String(status)), text, {
                nzKey: status.toString(),
            });
        });
    }
    onUnauthorized() {
        this.loginTrigger$.next();
    }
    checkStatus(ev, silent, verifyingCreate = false) {
        if (silent || (ev.status >= 200 && ev.status < 300) || ev.status === 401) {
            return;
        }
        if (ev instanceof HttpErrorResponse) {
            const error = ev.error?.errors?.[0];
            const showMessage = ev.status === 409 || (ev.status === 400 && error?.extensions?.code === "VALIDATION_ERROR");
            const errorText = error?.extensions?.message || (showMessage && error?.message) || this.statusMessages[ev.status]
                || this.I18N.Geex.http.status.get(String(ev.status), verifyingCreate ? "" : this.I18N.Geex.http.unknown);
            if (!verifyingCreate || errorText)
                this.notifyHttpError(ev.status, errorText);
        }
    }
    /** Status-branch template method; override for custom 200/403/exception routing. */
    handleHttpStatus(ev, silent) {
        switch (ev.status) {
            case 200:
                break;
            case 401:
                if (!silent)
                    this.onUnauthorized();
                break;
            case 403:
            case 404:
            case 500:
                break;
            default:
                if (!silent && ev instanceof HttpErrorResponse) {
                    console.warn("未可知错误，大部分是由于后端不支持跨域CORS或无效配置引起，请参考 https://ng-alain.com/docs/server 解决跨域问题", ev);
                }
                break;
        }
    }
    handleData(ev, _req, _next) {
        const silent = this.isSilentRequest(_req);
        const current = ev instanceof HttpErrorResponse ? _req.context.get(CURRENT_CREATE_DRAFT) : undefined;
        if (!current || current())
            this.checkStatus(ev, silent, !!current);
        this.handleHttpStatus(ev, silent);
        if (ev instanceof HttpErrorResponse) {
            return throwError(() => ev);
        }
        return of(ev);
    }
    buildCommonHeaders(headers) {
        const reqHeader = {};
        try {
            const lang = this.injector.get(ALAIN_I18N_TOKEN, null)?.currentLang;
            if (!headers?.has("Accept-Language") && lang) {
                reqHeader["Accept-Language"] = lang;
            }
        }
        catch {
            /* optional i18n */
        }
        try {
            const token = this.oauthService.hasValidAccessToken() && this.oauthService.getAccessToken();
            if (token && !headers?.has("Authorization")) {
                reqHeader["Authorization"] = `Bearer ${token}`;
            }
        }
        catch {
            /* optional oauth */
        }
        if (this.shouldAttachTenant()) {
            try {
                const tenantCode = geex.multiTenant.selection?.().code ?? geex.multiTenant.current()?.code;
                if (tenantCode != null && !headers?.has("__tenant")) {
                    reqHeader["__tenant"] = tenantCode;
                }
            }
            catch {
                /* no tenant module */
            }
        }
        return reqHeader;
    }
    handleGraphQLErrors(params) {
        const { graphQLErrors, operation, response } = params;
        if (!graphQLErrors || graphQLErrors.length === 0)
            return;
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
        const hasNoData = !response || response.data == null;
        this.showNotification(() => {
            const labels = this.I18N.Geex.http;
            if (hasNoData) {
                this.notification.error(labels.error.replace("{status}", "200"), messages || labels.graphqlError, {
                    nzKey: "graphql-200-error",
                });
            }
            else {
                this.notification.warning(labels.warning.replace("{status}", "200"), messages || labels.graphqlPartial, {
                    nzKey: "graphql-200-warn",
                });
            }
        });
    }
    handleGraphQLNetworkError(networkError) {
        if (!networkError)
            return;
        console.error(networkError?.message || "网络错误, 请稍后重试, 如有疑问, 请联系管理员。");
    }
    intercept(req, next) {
        let url = req.url;
        if (!url.startsWith("https://") && !url.startsWith("http://") && this.apiBaseUrl) {
            url = this.apiBaseUrl + url;
        }
        const setHeaders = this.buildCommonHeaders(req.headers);
        // Proxies can omit an empty host header. An explicit query still wins over the shared cookie.
        const tenant = setHeaders["__tenant"] ?? req.headers.get("__tenant");
        if (tenant === "" && !req.params.has("__tenant"))
            url = withTenantQuery(url, tenant);
        const newReq = req.clone({ url, setHeaders });
        return next.handle(newReq).pipe(mergeMap(ev => {
            if (ev instanceof HttpResponseBase) {
                return this.handleData(ev, newReq, next);
            }
            return of(ev);
        }), catchError((err) => this.handleData(err, newReq, next)), finalize(() => { }));
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexHttpInterceptor, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexHttpInterceptor });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexHttpInterceptor, decorators: [{
            type: Injectable
        }], ctorParameters: () => [] });

const GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS = new InjectionToken("GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS");
function provideGeexApolloTypePolicies(contribution) {
    return makeEnvironmentProviders([
        {
            provide: GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS,
            multi: true,
            useValue: contribution,
        },
    ]);
}
const geexApolloDefaultOptions = {
    query: {
        fetchPolicy: "no-cache",
        errorPolicy: "ignore",
    },
    mutate: {
        fetchPolicy: "no-cache",
        errorPolicy: "none",
    },
    watchQuery: {
        fetchPolicy: "cache-first",
        errorPolicy: "ignore",
    },
};
/** Core cache policies. Feature-specific policies are registered by extensions. */
function geexDefaultTypePolicies() {
    return {
        Setting: {
            keyFields: ["name"],
        },
    };
}
function mergeTypePolicies(base, extras) {
    let merged = base;
    for (const extra of extras) {
        merged = { ...merged, ...extra };
    }
    return merged;
}
function createGeexInMemoryCache(options = {}, contributions = []) {
    const includeDefaults = options.includeDefaults !== false;
    const contributedPolicies = contributions.map(contribution => contribution());
    const extras = options.typePolicies
        ? [...contributedPolicies, options.typePolicies]
        : contributedPolicies;
    const policies = includeDefaults
        ? mergeTypePolicies(geexDefaultTypePolicies(), extras)
        : mergeTypePolicies({}, extras);
    return new InMemoryCache({
        typePolicies: policies,
        possibleTypes: options.possibleTypes,
    });
}
function createGeexUriLink(baseUrl) {
    // A link can forward the same operation again. A new submission can reuse the caller's context.
    const attempts = new WeakMap();
    return new ApolloLink((operation, forward) => {
        if (ordinaryCreate(operation.query, operation.getContext())) {
            let attempt = attempts.get(operation);
            if (!attempt) {
                attempt = Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, "0")).join("");
                attempts.set(operation, attempt);
            }
            const { headers } = operation.getContext();
            const current = headers instanceof HttpHeaders ? headers : new HttpHeaders(headers);
            operation.setContext({ headers: current.set("X-Geex-Create-Attempt", attempt) });
        }
        const variables = Object.entries(operation.variables).filter(([, v]) => v != undefined);
        if (variables.length > 0) {
            operation.setContext(() => {
                const encodedParams = variables.map(([k, v]) => `${k}=${json5.stringify(v)}`).join("&");
                return {
                    uri: new URL(`/graphql/${operation.operationName}?${encodedParams}`, baseUrl).toString().substring(0, 2047),
                };
            });
        }
        else {
            operation.setContext(() => ({
                uri: new URL(`/graphql/${operation.operationName}`, baseUrl).toString().substring(0, 2047),
            }));
        }
        return forward(operation);
    });
}
function createGeexHttpApolloOptions(options) {
    const uriLink = createGeexUriLink(options.baseUrl);
    const links = [...(options.extraLinks ?? []), uriLink, options.httpLinkInstance];
    return {
        link: ApolloLink.from(links),
        cache: options.cache,
        defaultOptions: geexApolloDefaultOptions,
    };
}
function isGeexSilentOperation(operation, silentToken = SILENT_REQUEST) {
    const context = operation.getContext() ?? {};
    if (context["silent"] === true) {
        return true;
    }
    const httpContext = context["httpContext"];
    return httpContext instanceof HttpContext && httpContext.get(silentToken) === true;
}
function createGeexGraphqlErrorLink(handler) {
    return new ErrorLink(({ error, result, operation }) => {
        if (isGeexSilentOperation(operation)) {
            return;
        }
        if (CombinedGraphQLErrors.is(error)) {
            // GeexMutation gives the current draft a single verification prompt.
            const { httpContext } = operation.getContext();
            if (httpContext?.get(CURRENT_CREATE_DRAFT) && error.errors.every(item => item.extensions?.code === "CreateResultUnconfirmed")) {
                return;
            }
            handler.handleGraphQLErrors({
                graphQLErrors: error.errors,
                operation,
                response: result,
            });
        }
        else if (error) {
            handler.handleGraphQLNetworkError(error);
        }
    });
}
function createGeexSilentContextLink(silentToken = SILENT_REQUEST) {
    return new ApolloLink((operation, forward) => {
        operation.setContext(context => {
            const prevHttpContext = context.httpContext instanceof HttpContext ? context.httpContext : new HttpContext();
            return {
                silent: true,
                httpContext: prevHttpContext.set(silentToken, true),
            };
        });
        return forward(operation);
    });
}
function createGeexWsApolloOptions(options) {
    const url = options.url ??
        new URL("/graphql", (options.baseUrl ?? "").replace(/^http/, "ws")).toString();
    // Tenant selection is read during the HTTP upgrade, before connection_init.
    let headers;
    const client = createClient({
        url: async () => {
            headers = await options.connectionParams?.();
            const tenant = headers?.["__tenant"];
            return tenant == null ? url : withTenantQuery(url, tenant);
        },
        lazy: true,
        retryAttempts: options.retryAttempts ?? Infinity,
        connectionParams: () => {
            const current = headers;
            headers = undefined;
            return current;
        },
        on: {
            connecting: () => options.connection?.update("connecting"),
            connected: () => options.connection?.update("connected"),
            closed: () => options.connection?.update("disconnected"),
            opened: options.onOpened ?? (() => console.log("ws connected.")),
            error: options.onError ?? ((err) => console.error("ws connect failed.", err)),
        },
    });
    return {
        link: new GraphQLWsLink(client),
        cache: options.cache,
        defaultOptions: geexApolloDefaultOptions,
    };
}
/**
 * HttpLink with multipart upload support.
 * Uses peer `extract-files` by default; overrides via options.
 */
function createGeexUploadHttpLink(httpLink, options) {
    const extractFilesFn = options?.extractFilesFn ?? extractFiles;
    const isExtractable = options?.isExtractableFile ?? isExtractableFile;
    return httpLink.create({
        withCredentials: options?.withCredentials ?? true,
        useMultipart: true,
        extractFiles: body => extractFilesFn(body, isExtractable),
    });
}
const SilentApollo = new InjectionToken("silent_apollo");
const GEEX_APOLLO_CACHE = new InjectionToken("GEEX_APOLLO_CACHE");
function provideGeexApollo(options) {
    const createHttp = (httpLink) => {
        if (options.createHttpLinkInstance) {
            return options.createHttpLinkInstance(httpLink);
        }
        if (options.enableUpload === false) {
            return httpLink.create({ withCredentials: true });
        }
        return createGeexUploadHttpLink(httpLink);
    };
    return [
        Apollo,
        {
            provide: GEEX_APOLLO_CACHE,
            useFactory: () => createGeexInMemoryCache({
                possibleTypes: options.possibleTypes,
                typePolicies: options.typePolicies,
                includeDefaults: options.includeDefaultTypePolicies !== false,
            }, inject(GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS, { optional: true }) ?? []),
        },
        {
            provide: APOLLO_OPTIONS,
            useFactory: (cache, httpLink, interceptor) => {
                const handler = options.errorHandler ?? interceptor;
                return createGeexHttpApolloOptions({
                    baseUrl: options.baseUrl,
                    httpLinkInstance: createHttp(httpLink),
                    cache,
                    extraLinks: [createGeexGraphqlErrorLink(handler)],
                });
            },
            deps: [GEEX_APOLLO_CACHE, HttpLink, GeexHttpInterceptor],
        },
        {
            provide: APOLLO_NAMED_OPTIONS,
            useFactory: (cache, httpLink, interceptor) => {
                const handler = options.errorHandler ?? interceptor;
                const connection = inject(GeexSubscriptionConnection);
                return {
                    subscription: createGeexWsApolloOptions({
                        connection,
                        baseUrl: options.baseUrl,
                        cache,
                        connectionParams: async () => handler.buildCommonHeaders?.() ?? interceptor.buildCommonHeaders(),
                    }),
                    silent: createGeexHttpApolloOptions({
                        baseUrl: options.baseUrl,
                        httpLinkInstance: createHttp(httpLink),
                        cache,
                        extraLinks: [createGeexSilentContextLink()],
                    }),
                };
            },
            deps: [GEEX_APOLLO_CACHE, HttpLink, GeexHttpInterceptor],
        },
        {
            provide: SilentApollo,
            useFactory: (apollo) => apollo.use("silent"),
            deps: [Apollo],
        },
    ];
}

/** Messages are hints. Only the page's authorized read can establish a new baseline. */
class GeexDataChanges {
    events = new Subject();
    seen = new Set();
    router = inject(Router);
    dialogs = inject(NzModalService);
    errors = inject(ErrorHandler);
    epoch = 0;
    cancelReview;
    /** A decision belongs to exactly one dialog, editor and sign-in session. */
    beginReview(close) {
        if (this.cancelReview)
            return;
        this.cancelReview = close;
        return () => {
            if (this.cancelReview !== close)
                return false;
            this.cancelReview = undefined;
            return true;
        };
    }
    reset() {
        this.seen.clear();
        this.epoch++;
        const close = this.cancelReview;
        this.cancelReview = undefined;
        close?.();
    }
    notify(type, eventId) {
        if (eventId) {
            if (this.seen.has(eventId))
                return;
            this.seen.add(eventId);
            if (this.seen.size > 512)
                this.seen.delete(this.seen.values().next().value);
        }
        this.events.next(type);
    }
    watch(lifetime, page) {
        let closed = false, pending = false, running = false;
        let epoch = this.epoch;
        let timer;
        let waiting;
        const unobstructed = () => {
            const top = this.dialogs.openModals.at(-1);
            // NG-ZORRO keeps a closing dialog on the stack until its exit animation completes.
            return top === page.modal && (!top || top.getState() === NzModalState.OPEN);
        };
        const visible = () => !closed && !lifetime.destroyed && !document.hidden && page.active();
        const schedule = () => {
            if (!pending || running || timer !== undefined || !visible())
                return;
            timer = setTimeout(async () => {
                timer = undefined;
                if (!visible() || epoch !== this.epoch)
                    return;
                if (!unobstructed()) {
                    // A nested confirmation can close while the editor is still open.
                    waiting?.unsubscribe();
                    waiting = this.dialogs.openModals.at(-1)?.afterClose.subscribe(schedule);
                    return;
                }
                if (page.busy()) {
                    schedule();
                    return;
                }
                pending = false;
                running = true;
                const session = epoch;
                const current = () => session === this.epoch && visible() && unobstructed();
                try {
                    await page.check(current);
                }
                catch (error) {
                    if (current())
                        this.errors.handleError(error);
                }
                finally {
                    running = false;
                    if (!lifetime.destroyed && !current() && session === this.epoch)
                        pending = true;
                    schedule();
                }
            }, 120);
        };
        const subscription = this.events.subscribe(type => {
            if (type && !page.types.includes(type))
                return;
            epoch = this.epoch;
            pending = true;
            schedule();
        });
        subscription.add(this.router.events.subscribe(event => { if (event instanceof NavigationEnd)
            schedule(); }));
        subscription.add(this.dialogs.afterAllClose.subscribe(schedule));
        document.addEventListener("visibilitychange", schedule);
        const close = () => {
            closed = true;
            clearTimeout(timer);
            waiting?.unsubscribe();
            subscription.unsubscribe();
            document.removeEventListener("visibilitychange", schedule);
        };
        const unregister = lifetime.onDestroy(close);
        return () => { unregister(); close(); };
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexDataChanges, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexDataChanges, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexDataChanges, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

const formOptions = {
    size: 520,
    exact: true,
    modalOptions: {
        nzClassName: "geex-form-modal",
        nzCentered: true,
        // Preserve the field chosen by the user while the dialog is animating in.
        nzAutofocus: null,
        nzMaskClosable: false,
        nzCloseOnNavigation: false,
        nzClosable: true,
        nzBodyStyle: { padding: "16px" },
    },
};
const forms = new WeakMap();
const decisions = new WeakMap();
function registerModalForm(dialog, policy) {
    let confirmation;
    const locked = () => dialog.getState() !== NzModalState.OPEN || dialog.getElement().inert || policy.saving();
    const canLeave = async () => {
        if (locked())
            return false;
        if (!policy.dirty())
            return true;
        confirmation ??= policy.confirm().finally(() => confirmation = undefined);
        return await confirmation && !locked();
    };
    forms.set(dialog, { canLeave, locked });
    dialog.afterClose.subscribe({ complete: () => forms.delete(dialog) });
    // Delon treats a truthy close result as a successful save.
    return async () => await canLeave() ? undefined : false;
}
async function leaveForms(router, navigation, dialogs) {
    for (const dialog of dialogs) {
        if (!await forms.get(dialog)?.canLeave() || router.currentNavigation() !== navigation)
            return false;
    }
    if (dialogs.some(dialog => forms.get(dialog)?.locked() !== false))
        return false;
    // Other guards and resolvers may still cancel. Freeze accepted drafts until
    // this exact navigation commits so a subsequent edit cannot be discarded.
    for (const dialog of dialogs)
        dialog.getElement().inert = true;
    router.events.pipe(filter(event => (event instanceof NavigationEnd || event instanceof NavigationCancel ||
        event instanceof NavigationError || event instanceof NavigationSkipped) && event.id === navigation.id), take(1)).subscribe(event => {
        for (const dialog of dialogs) {
            if (!forms.has(dialog))
                continue;
            if (event instanceof NavigationEnd)
                dialog.close();
            else
                dialog.getElement().inert = false;
        }
    });
    return true;
}
function canLeaveGeexForms() {
    const router = inject(Router);
    const navigation = router.currentNavigation();
    if (!navigation)
        return true;
    // Angular restores the history position after a cancelled Back. With
    // same-URL reload enabled this restoration also runs the guards.
    if (navigation.trigger === "popstate" && navigation.finalUrl && router.serializeUrl(navigation.finalUrl) === router.url)
        return true;
    const decision = decisions.get(navigation);
    if (decision)
        return decision;
    const dialogs = inject(NzModalService).openModals.filter(dialog => forms.has(dialog)).reverse();
    if (!dialogs.length)
        return true;
    const pending = leaveForms(router, navigation, dialogs);
    decisions.set(navigation, pending);
    return pending;
}
/** Keep confirmed dialogs inert during the exit animation. Components may close their own dialog. */
async function submitModalForm(dialog, submit) {
    const element = dialog.getElement();
    if (element.inert)
        return false;
    element.inert = true;
    let confirmed = false;
    try {
        confirmed = (await submit()) === true;
        return confirmed;
    }
    finally {
        if (!confirmed && dialog.getState() === NzModalState.OPEN)
            element.inert = false;
    }
}
async function confirmDiscard(modal, labels, page, title) {
    const dialog = modal.confirm({
        nzClassName: "geex-discard-confirm",
        nzTitle: escape(title ?? labels.unsavedTitle.replaceAll("{page}", () => page)),
        nzContent: labels.discardWarning,
        nzCancelText: labels.keepEditing,
        nzOkText: labels.discardChanges,
        nzOkDanger: true,
        nzCentered: true,
        nzAutofocus: "cancel",
        nzOnOk: () => true,
    });
    // Wait for the prompt to return focus before removing the underlying form.
    return (await firstValueFrom(dialog.afterClose, { defaultValue: undefined })) === true;
}

class ChangeReviewComponent {
    data = inject(NZ_MODAL_DATA);
    labels = inject(GEEX_I18N).Geex.mutation;
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ChangeReviewComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: ChangeReviewComponent, isStandalone: true, selector: "geex-change-review", ngImport: i0, template: `
    <p>{{ data.allow ? labels.comparison : labels.reviewOnly }}</p>
    @if (data.rows.length) {
      <div class="comparison">
        <table>
          <thead><tr>
            <th>{{ labels.field }}</th><th>{{ labels.baseline }}</th>
            <th>{{ labels.latest }}</th><th>{{ labels.draft }}</th>
          </tr></thead>
          <tbody>
            @for (row of data.rows; track $index) {
              <tr>
                <th scope="row">{{ row.label }}</th>
                <td>{{ row.baseline ?? "—" }}</td>
                <td>{{ row.latest ?? "—" }}</td>
                <td><strong>{{ row.changed ? (row.draft ?? "—") : labels.unchanged }}</strong></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `, isInline: true, styles: [".comparison{max-height:50vh;overflow:auto}table{width:100%;table-layout:fixed;border-collapse:collapse}th,td{padding:8px;border:1px solid #dedede;text-align:start;vertical-align:top;overflow-wrap:anywhere;white-space:pre-wrap}thead{background:#f5f6f8;color:#242b36}\n"] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ChangeReviewComponent, decorators: [{
            type: Component,
            args: [{ standalone: true, selector: "geex-change-review", template: `
    <p>{{ data.allow ? labels.comparison : labels.reviewOnly }}</p>
    @if (data.rows.length) {
      <div class="comparison">
        <table>
          <thead><tr>
            <th>{{ labels.field }}</th><th>{{ labels.baseline }}</th>
            <th>{{ labels.latest }}</th><th>{{ labels.draft }}</th>
          </tr></thead>
          <tbody>
            @for (row of data.rows; track $index) {
              <tr>
                <th scope="row">{{ row.label }}</th>
                <td>{{ row.baseline ?? "—" }}</td>
                <td>{{ row.latest ?? "—" }}</td>
                <td><strong>{{ row.changed ? (row.draft ?? "—") : labels.unchanged }}</strong></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `, styles: [".comparison{max-height:50vh;overflow:auto}table{width:100%;table-layout:fixed;border-collapse:collapse}th,td{padding:8px;border:1px solid #dedede;text-align:start;vertical-align:top;overflow-wrap:anywhere;white-space:pre-wrap}thead{background:#f5f6f8;color:#242b36}\n"] }]
        }] });

// Page bindings own draft boundaries. Business actions cannot clear an uncertain result.
const drafts = new WeakMap();
const editors = new WeakMap();
function bindMutationDraft(mutation, reset, review) {
    drafts.set(mutation, { reset, review });
}
function resetMutationDraft(mutation) {
    drafts.get(mutation)?.reset();
}
function bindMutationLayout(layout, mutation) {
    editors.set(layout, mutation);
    return () => editors.delete(layout);
}
function reviewMutationLayout(layout) {
    const mutation = editors.get(layout);
    return mutation && drafts.get(mutation)?.review();
}

/** Compare only editable fields, after converting widget values to their API representation. */
function changedFields(original, current) {
    const changes = {};
    for (const key of Object.keys(current)) {
        if (current[key] !== undefined && !isEqual(original[key], current[key])) {
            changes[key] = current[key];
        }
    }
    return changes;
}
const baselines = new WeakMap();
/** Native groups need pristine state too, but only fb.build() exposes getChanges(). */
function acceptForm(form) {
    if (baselines.has(form))
        baselines.set(form, cloneDeep(form.value));
    form.markAsPristine();
}
function withChanges(form) {
    baselines.set(form, cloneDeep(form.value));
    return Object.assign(form, {
        getChanges(project) {
            const original = baselines.get(form);
            return project
                ? changedFields(project(cloneDeep(original)), project(form.value))
                : changedFields(original, form.value);
        },
    });
}

function hasPartialData(data) {
    return data != null && (typeof data !== "object" || Object.values(data).some(value => value != null));
}
/** Apollo's HTTP link wraps non-2xx Angular responses in a ServerError. */
function rejectionDetails(error, creating = false) {
    const failure = error;
    let errors = failure?.errors ?? failure?.error?.errors;
    let data = failure?.data ?? failure?.error?.data;
    const status = failure?.statusCode ?? failure?.status;
    if ((failure?.statusCode === 409 || failure?.statusCode === 400 || failure?.statusCode === 404) && ServerError.is(error)) {
        try {
            const body = JSON.parse(error.bodyText);
            errors = body?.errors;
            data = body?.data;
        }
        catch {
            errors = undefined;
        }
    }
    if (creating) {
        const rejected = status === 401 || status === 403 || status === 409 ||
            (Array.isArray(errors) && errors.length > 0 && errors.every(item => {
                const code = item?.extensions?.code;
                if (status === 404)
                    return code === "NotFound";
                if (status != null && status !== 200 && status !== 400)
                    return false;
                return code === "VALIDATION_ERROR" || code === "Conflict" || code === "NotFound" ||
                    code === "AUTH_NOT_AUTHORIZED" || code === "AUTH_NOT_AUTHENTICATED";
            }));
        if (!rejected || hasPartialData(data))
            return { unconfirmed: true };
    }
    const conflict = Array.isArray(errors) && errors.find(item => item?.extensions?.code === "Conflict");
    if (conflict) {
        const { reason, field } = conflict.extensions;
        const marker = conflict.extensions?.unregisteredRequestNo;
        const unregisteredRequestNo = errors?.length === 1 && (status == null || status === 200 || status === 409 || status === 400)
            && typeof marker === "string" && marker ? marker : undefined;
        return { unregisteredRequestNo, conflict: {
                reason: reason === "DuplicateValue" || reason === "SelectionChanged" || reason === "RevisionChanged" ? reason : undefined,
                field: typeof field === "string" ? field : undefined,
                message: typeof conflict.message === "string" ? conflict.message : undefined,
            } };
    }
    if (status === 409)
        return { conflict: {} };
    const rejection = Array.isArray(errors) && errors.length === 1 ? errors[0]?.extensions : undefined;
    if ((status == null || status === 200 || status === 400 || status === 404) && rejection?.code === "NotFound")
        return { notFound: true };
    if ((status == null || status === 400 || status === 200) && rejection?.code === "VALIDATION_ERROR" &&
        typeof rejection.unregisteredRequestNo === "string" && rejection.unregisteredRequestNo) {
        return { unregisteredRequestNo: rejection.unregisteredRequestNo };
    }
    return {};
}
function isGeexConflict(error) {
    return !!rejectionDetails(error).conflict;
}
/** One instance per form or independent action. The caller defines what confirms the business operation. */
class GeexMutation {
    I18N = inject(GEEX_I18N);
    apollo = inject(Apollo);
    message = inject(NzMessageService);
    busy = signal(false, ...(ngDevMode ? [{ debugName: "busy" }] : []));
    pending = this.busy.asReadonly();
    rejection;
    lifetime = inject(DestroyRef);
    draft = {};
    constructor() {
        bindMutationDraft(this, () => this.startDraft(), () => this.reviewPending());
    }
    startDraft(draft = {}) {
        this.draft.cancelReview?.();
        this.draft = draft;
        this.rejection = undefined;
        this.busy.set(false);
        return draft;
    }
    current(draft) {
        return this.draft === draft && !this.lifetime.destroyed && (draft.open?.() ?? true);
    }
    get unregisteredRequestNo() {
        return this.rejection?.unregisteredRequestNo;
    }
    get conflict() {
        return this.rejection?.conflict;
    }
    /** Only a rejected write can be refreshed safely. A timeout leaves the outcome unknown. */
    get conflicted() {
        return !!this.conflict;
    }
    /** A business object was missing. Only the caller can identify which object by rereading it. */
    get notFound() {
        return this.rejection?.notFound === true;
    }
    run(...args) {
        if (args.length === 2)
            return this.attempt(...args);
        const [mutation, variables, confirmed, options] = args;
        return this.attempt(async (context) => {
            const creating = ordinaryCreate(mutation, options);
            const result = await firstValueFrom(this.apollo.mutate({
                mutation, variables, errorPolicy: "none", context: creating ? context.forCreate() : options,
            }));
            if (result.error) {
                if (creating && hasPartialData(result.data))
                    return;
                throw result.error;
            }
            return result.data;
        }, confirmed);
    }
    reviewPending() {
        return this.draft.unverified ? this.attempt() : undefined;
    }
    async attempt(...args) {
        const draft = this.draft;
        if (this.busy() || !this.current(draft))
            return;
        this.busy.set(true);
        this.rejection = undefined;
        try {
            if (draft.unverified) {
                await this.verifyCreation(draft);
                return;
            }
            if (!args.length)
                return;
            return await this.execute(draft, ...args);
        }
        finally {
            if (this.draft === draft)
                this.busy.set(false);
        }
    }
    async execute(draft, request, confirmed) {
        const context = new MutationRequest(() => this.current(draft));
        let value;
        try {
            value = await request(context);
        }
        catch (error) {
            if (!this.current(draft))
                return;
            this.rejection = rejectionDetails(error, context.creating);
            if (!this.rejection.unconfirmed)
                return;
        }
        if (!this.current(draft))
            return;
        if (value != null && confirmed(value))
            return value;
        if (context.creating) {
            draft.unverified = true;
            this.message.warning(this.I18N.Geex.mutation.checkCreate);
        }
        else {
            this.message.error(this.I18N.Geex.mutation.unconfirmed);
        }
        return;
    }
    async verifyCreation(draft) {
        let close = () => { };
        const finish = this.injector.get(GeexDataChanges).beginReview(() => close());
        if (!finish)
            return;
        let accepted = false, current = true;
        try {
            const labels = this.I18N.Geex.mutation;
            const dialog = this.modal.confirm({
                nzTitle: labels.verifyCreateTitle, nzContent: labels.verifyCreate,
                nzCancelText: this.I18N.Geex.cancel, nzOkText: labels.notCreated,
                nzAutofocus: "cancel", nzOnOk: () => true,
            });
            draft.cancelReview = close = () => {
                if (!current)
                    return;
                current = false;
                dialog.close();
            };
            // Switching to a cached tab can detach the editor without destroying it.
            const stop = this.injector.get(Router, null)?.events.subscribe(event => {
                if (event instanceof NavigationStart)
                    close();
            });
            const remove = this.lifetime.onDestroy(close);
            try {
                accepted = (await firstValueFrom(dialog.afterClose, { defaultValue: undefined })) === true;
            }
            finally {
                stop?.unsubscribe();
                remove();
            }
        }
        finally {
            draft.cancelReview = undefined;
            if (finish() && current && accepted && this.current(draft))
                draft.unverified = false;
        }
    }
    confirming = false;
    modal = inject(NzModalService);
    injector = inject(Injector);
    async reviewChanges(rows, allow) {
        let close = () => { };
        const finish = this.injector.get(GeexDataChanges).beginReview(() => close());
        if (!finish)
            return "keep";
        let result;
        let current = false;
        try {
            const labels = this.I18N.Geex.mutation;
            const dialog = this.modal.create({
                nzTitle: labels.conflictTitle,
                nzContent: ChangeReviewComponent,
                nzData: { rows, allow },
                nzWidth: 720,
                nzAutofocus: null,
                nzFooter: [
                    { label: labels.keepDraft, onClick: () => dialog.close() },
                    { label: labels.refreshData, type: "primary", onClick: () => dialog.close("refresh") },
                    ...(allow ? [{ label: labels.overwrite, danger: true, onClick: () => dialog.close("overwrite") }] : []),
                ],
            });
            close = () => dialog.close();
            result = await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
        }
        finally {
            current = finish();
        }
        if (!current)
            return "keep";
        return result === "refresh" || (allow && result === "overwrite") ? result : "keep";
    }
    async confirmRefresh(content = this.I18N.Geex.mutation.conflictMessage) {
        const labels = this.I18N.Geex.mutation;
        let accepted = false;
        const dialog = this.modal.confirm({
            nzTitle: labels.conflictTitle,
            nzContent: escape(content),
            nzCancelText: labels.keepDraft,
            nzOkText: labels.refreshData,
            nzAutofocus: "cancel",
            nzOnOk: () => { accepted = true; },
        });
        await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
        return accepted;
    }
    openForm({ form, submit, afterSuccess, watch, review, ...options }) {
        let saved = false, checking = false;
        const draft = this.startDraft({ open: () => dialog.getState() === NzModalState.OPEN });
        const dialog = this.modal.create({
            nzWidth: formOptions.size,
            ...formOptions.modalOptions,
            nzOkText: this.I18N.Geex.save,
            nzCancelText: this.I18N.Geex.cancel,
            ...options,
            nzOnCancel: () => cancel(),
            nzOnOk: async () => {
                if (!this.current(draft) || checking || dialog.getElement().inert || this.pending())
                    return false;
                try {
                    const refreshing = review?.required() ? review : undefined;
                    if (!refreshing && form && !form.valid) {
                        form.markAllAsTouched();
                        return false;
                    }
                    const submitted = await submitModalForm(dialog, () => this.reviewPending() ?? (refreshing ? refreshing.refresh() : submit()));
                    saved = submitted && this.current(draft);
                    return saved;
                }
                finally {
                    // Notify the zoneless footer when the form stays open for another attempt.
                    if (this.current(draft))
                        dialog.updateConfig({ nzOkLoading: false });
                }
            },
        });
        dialog.afterClose.subscribe({ complete: () => {
                if (this.draft === draft)
                    this.startDraft();
            } });
        const cancel = registerModalForm(dialog, {
            saving: this.pending,
            dirty: () => !!form?.dirty,
            confirm: () => confirmDiscard(this.modal, this.I18N.Geex.editDraft, typeof options.nzTitle === "string" ? options.nzTitle : this.I18N.Geex.confirm),
        });
        if (watch) {
            const stop = this.injector.get(GeexDataChanges).watch(this.injector.get(DestroyRef), {
                types: watch.types, modal: dialog, active: () => this.modal.openModals.includes(dialog),
                busy: () => checking || this.pending() || dialog.getElement().inert,
                check: async (current) => {
                    checking = true;
                    try {
                        await watch.check(current);
                    }
                    finally {
                        checking = false;
                    }
                },
            });
            dialog.afterClose.subscribe({ complete: stop });
        }
        if (afterSuccess) {
            void firstValueFrom(dialog.afterClose, { defaultValue: undefined })
                .then(() => saved ? afterSuccess() : undefined)
                .catch(() => this.message.error(this.I18N.Geex.editLoadFailed));
        }
        return dialog;
    }
    async confirmBatch(rows, document, confirmed, title) {
        if (this.confirming || this.pending())
            return false;
        const ids = this.batchIds(rows);
        if (!ids)
            return false;
        return this.confirmAction(title, async () => (await this.run(document, { ids }, data => confirmed(data, ids.length))) !== undefined);
    }
    async confirmAction(title, action) {
        if (this.confirming || this.pending())
            return false;
        this.confirming = true;
        try {
            let submission;
            const dialog = this.modal.confirm({
                nzTitle: escape(title),
                nzOnCancel: () => !submission,
                nzOnOk: async () => {
                    dialog.updateConfig({ nzCancelDisabled: true });
                    submission ??= action();
                    await submission;
                },
            });
            await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
            // Navigation can destroy a dialog before its write returns.
            return await (submission ?? false);
        }
        finally {
            this.confirming = false;
        }
    }
    batchIds(rows) {
        const labels = this.I18N.Geex.mutation;
        if (!rows.length || rows.some(row => !row.id?.trim())) {
            this.message.warning(rows.length ? labels.missingId : labels.selectOne);
            return;
        }
        return [...new Set(rows.map(row => row.id))];
    }
}

/** The failed baseline belongs to one editor instance, not to every mutation on the page. */
class GeexEditConflict {
    rejected = signal(undefined, ...(ngDevMode ? [{ debugName: "rejected" }] : []));
    busy = signal(false, ...(ngDevMode ? [{ debugName: "busy" }] : []));
    refreshing = this.busy.asReadonly();
    has(target) {
        return !!target && this.rejected()?.target === target;
    }
    reset() {
        this.rejected.set(undefined);
    }
    reject(target, action) {
        if (!action.current() || this.has(target))
            return Promise.resolve(false);
        const pending = {
            target,
            recover: async () => {
                const current = () => this.rejected() === pending && action.current();
                if (!current() || (!action.review && !await action.confirm?.()) || !current())
                    return;
                let value;
                try {
                    value = await action.read();
                }
                catch {
                    // The query adapter reports read failures. Keep the rejected draft available for another read.
                    return;
                }
                if (value == null || !current())
                    return;
                const decision = action.review ? await action.review(value) : "refresh";
                if (decision === "keep" || !current())
                    return;
                await action.apply(value, decision === "overwrite");
                if (this.rejected() === pending)
                    this.reset();
            },
        };
        this.rejected.set(pending);
        return this.retry(target);
    }
    async retry(target) {
        const pending = this.rejected();
        if (!pending || pending.target !== target || this.busy())
            return false;
        this.busy.set(true);
        try {
            await pending.recover();
        }
        finally {
            this.busy.set(false);
        }
        // Refreshing is never itself a successful save.
        return false;
    }
}

const tabOnly = "geex.authentication.tabOnly";
/** Keep the PKCE verifier, callback state and tokens in the same storage across full-page redirects. */
class GeexOAuthStorage {
    persistent;
    tab;
    constructor(persistent, tab) {
        this.persistent = persistent;
        this.tab = tab;
    }
    get remember() {
        return !this.tab.getItem(tabOnly);
    }
    set remember(value) {
        if (value)
            this.tab.removeItem(tabOnly);
        else
            this.tab.setItem(tabOnly, "1");
    }
    get active() {
        return this.remember ? this.persistent : this.tab;
    }
    getItem(key) {
        return this.active.getItem(key);
    }
    setItem(key, value) {
        this.active.setItem(key, value);
    }
    removeItem(key) {
        this.active.removeItem(key);
    }
}

class GeexAuthLogin {
    oauth = inject(OAuthService);
    storage = inject(GeexOAuthStorage, { optional: true });
    /** Choose the storage scope before the OAuth client creates its nonce and PKCE verifier. */
    start(returnUrl, { token, remember } = {}) {
        // An automatic challenge can return to a still-valid private session when the issuer has no SSO cookie.
        if (remember === undefined) {
            remember = !token && this.storage && this.oauth.hasValidAccessToken() ? this.storage.remember : true;
        }
        const params = {};
        if (token)
            params["access_token"] = token;
        if (!remember) {
            if (!this.storage)
                throw new Error("Tab-only login requires provideGeexAuthentication().");
            params["geex_tab_only"] = "1";
        }
        if (this.storage)
            this.storage.remember = remember;
        this.oauth.initCodeFlow(returnUrl, params);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogin, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogin, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogin, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

/** When true, DebuggerBlockerService activates anti-devtools measures. */
const GEEX_BLOCK_DEBUGGER = new InjectionToken("GEEX_BLOCK_DEBUGGER", {
    providedIn: "root",
    factory: () => false,
});

class DebuggerBlockerService {
    enabled = inject(GEEX_BLOCK_DEBUGGER, { optional: true }) ?? false;
    init() {
        if (!this.enabled) {
            return;
        }
        this.blockDebugger();
        this.disableDevToolsShortcuts();
    }
    blockDebugger() {
        setInterval(() => {
            eval(`
        if (window.outerHeight - window.innerHeight > 160 || window.outerWidth - window.innerWidth > 160) {
          alert("Debugger detected! Please close dev tools to continue.")
          location.reload();
        }
        `);
        }, 1000);
    }
    disableDevToolsShortcuts() {
        document.addEventListener("keydown", e => {
            if (e.key === "F12") {
                e.preventDefault();
                e.stopPropagation();
                return;
            }
            if (e.ctrlKey && e.shiftKey && ["I", "J", "C"].includes(e.key)) {
                e.preventDefault();
                e.stopPropagation();
            }
        }, true);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: DebuggerBlockerService, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: DebuggerBlockerService, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: DebuggerBlockerService, decorators: [{
            type: Injectable,
            args: [{
                    providedIn: "root",
                }]
        }] });

const GEEX_MENU_CONTRIBUTIONS = new InjectionToken("GEEX_MENU_CONTRIBUTIONS");
/** Host-composed default menus (e.g. from module-registry). */
const GEEX_DEFAULT_MENUS = new InjectionToken("GEEX_DEFAULT_MENUS", {
    providedIn: "root",
    factory: () => [],
});
function provideGeexMenus(menus) {
    return [{ provide: GEEX_DEFAULT_MENUS, useValue: menus }];
}

const enabledModules = gql `query enabledModules { enabledModules }`;
/** Returning false for a pathless child can leave its parent layout active with an empty outlet. */
function moduleEnabledGuard(enabled) {
    return () => enabled() || inject(Router).parseUrl("/exception/404");
}
/** One discovery request per application, shared by bootstrap and extension initializers. */
class GeexModuleActivation {
    injector;
    active = signal(undefined, ...(ngDevMode ? [{ debugName: "active" }] : []));
    request;
    constructor(injector) {
        this.injector = injector;
    }
    enabled(name) {
        return computed(() => this.active()?.has(name) ?? false);
    }
    load() {
        return this.request ??= this.discover().catch(error => {
            this.request = undefined;
            throw error;
        });
    }
    async discover() {
        const client = this.injector.get(SilentApollo, null) ?? this.injector.get(Apollo);
        const result = await firstValueFrom(client.query({
            query: enabledModules, fetchPolicy: "no-cache", errorPolicy: "none",
        }));
        const names = result.data?.enabledModules;
        if (result.error || !Array.isArray(names) || names.some(name => typeof name !== "string")) {
            throw result.error ?? new Error("Invalid enabledModules response");
        }
        this.active.set(new Set(names));
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexModuleActivation, deps: [{ token: i0.Injector }], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexModuleActivation, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexModuleActivation, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }], ctorParameters: () => [{ type: i0.Injector }] });

/** Per-language ngx-translate dictionaries keyed by locale code (e.g. `zh-cn`). */
const GEEX_I18N_PACKS = new InjectionToken("GEEX_I18N_PACKS");
/** Well-known setting names for post-login localization (aligned with SettingDefinition). */
const GEEX_LOCALIZATION_DATA_SETTING = "LocalizationData";
const GEEX_LOCALIZATION_LANGUAGE_SETTING = "LocalizationLanguage";

/** Well-known setting names for post-login app/menu bind (aligned with SettingDefinition). */
const GEEX_APP_NAME_SETTING = "AppAppName";
const GEEX_APP_MENU_SETTING = "AppAppMenu";

const GEEX_SUPER_ADMIN_USER_ID = new InjectionToken("GEEX_SUPER_ADMIN_USER_ID", {
    providedIn: "root",
    factory: () => "000000000000000000000001",
});

const autoLoginTarget = "geex.authentication.autoLoginTarget";
// Older hosts accepted arbitrary JSON. Keep an invalid branch from breaking sign-in.
function hasValidMenuShape(item) {
    if (!item || typeof item !== "object" || Array.isArray(item))
        return false;
    const { children } = item;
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
class GeexStartupService {
    options = inject(GEEX_STARTUP_OPTIONS);
    injector = inject(Injector);
    geex = inject(Geex);
    activation = inject(GeexModuleActivation);
    oAuthService = inject(OAuthService);
    login = inject(GeexAuthLogin);
    aclService = inject(ACLService);
    settingsService = inject(SettingsService);
    router = inject(Router);
    modalService = inject(NzModalService);
    menuService = inject(MenuService);
    loginPath = inject(GEEX_LOGIN_PATH);
    afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
    superAdminUserId = inject(GEEX_SUPER_ADMIN_USER_ID);
    exception500Url = inject(GEEX_EXCEPTION_500_PATH);
    I18N = inject(GEEX_I18N);
    sessionTerminatedCopy = inject(GEEX_SESSION_TERMINATED_COPY);
    defaultMenus = inject(GEEX_DEFAULT_MENUS);
    debuggerBlocker = inject(DebuggerBlockerService);
    recovery;
    /** Only the recovery route may match until a retry or an explicit selection reloads the app. */
    get tenantRecovery() {
        return this.recovery;
    }
    get startupRetryUrl() {
        const url = new URL(location.href);
        if (url.pathname !== new URL(this.exception500Url, url.origin).pathname)
            return undefined;
        return this.retryTarget(history.state?.geexStartupTarget);
    }
    retryTarget(href) {
        if (typeof href !== "string" || !URL.canParse(href))
            return undefined;
        const target = new URL(href);
        const { origin } = new URL(location.href);
        if (target.origin !== origin || target.username || target.password)
            return undefined;
        if (target.pathname === new URL(this.exception500Url, origin).pathname)
            return undefined;
        // Authorization responses can contain one-time credentials. Business pages may use code/state as filters.
        const callback = this.oAuthService.redirectUri || this.loginPath;
        if (!URL.canParse(callback, origin))
            return undefined;
        if (target.pathname === new URL(callback, origin).pathname || target.pathname === new URL(this.loginPath, origin).pathname) {
            return undefined;
        }
        return target.href;
    }
    bootstrapPromise = null;
    bootstrapped = false;
    sessionWatchStarted = false;
    autoLoginPending = false;
    /** Resolves to true if startup handed off to the issuer. Module initializers must finish before this resolves. */
    get pendingAutoLoginRedirect() {
        return this.bootstrapPromise;
    }
    /** APP_INITIALIZER entry. Safe to call concurrently; runs the bootstrap pipeline once. */
    async load() {
        if (this.bootstrapped) {
            return;
        }
        this.bootstrapPromise ??= this.bootstrap().then(() => this.autoLoginPending).finally(() => {
            this.bootstrapPromise = null;
        });
        await this.bootstrapPromise;
    }
    async bootstrap() {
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
            if (tenantConfirmed)
                await this.tryOidcCodeCallback();
            this.ensureSessionWatch();
            await this.geex.init();
            await this.bindUiSession();
            // initCodeFlow schedules navigation asynchronously. Guards can run before the browser leaves.
            if (tenantConfirmed && (!this.geex.multiTenant || this.geex.multiTenant.ready())) {
                await this.tryAutoOAuthLogin();
            }
            this.bootstrapped = true;
        }
        catch (error) {
            const target = this.startupRetryUrl ?? this.retryTarget(location.href);
            await this.router.navigateByUrl(this.exception500Url, {
                replaceUrl: true,
                state: target ? { geexStartupTarget: target } : undefined,
            });
            console.error(error);
        }
    }
    async tryOidcCodeCallback() {
        const url = new URL(location.href);
        const state = url.searchParams.get("state");
        const code = url.searchParams.get("code");
        const error = url.searchParams.get("error");
        if ((!code && !error) || state?.startsWith("WechatWeb"))
            return;
        // The OAuth client removes code and state before it validates them. Business routes own their query parameters.
        const callback = new URL(this.oAuthService.redirectUri || this.loginPath, url.origin);
        if (url.origin !== callback.origin || url.pathname !== callback.pathname)
            return;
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
        }
        catch (err) {
            console.error(err);
        }
        await this.ensureOAuthTokenEndpoint();
        await this.oAuthService.tryLogin();
    }
    /** Fill tokenEndpoint gaps after discovery (or when discovery is unreachable). */
    async ensureOAuthTokenEndpoint() {
        if (this.oAuthService.tokenEndpoint) {
            return;
        }
        const issuer = this.oAuthService.issuer?.replace(/\/?$/, "/");
        if (issuer) {
            this.oAuthService.tokenEndpoint = `${issuer}idsvr/token`;
            return;
        }
        throw new Error("OAuth tokenEndpoint is not configured. Set AuthConfig.tokenEndpoint (e.g. {issuer}/idsvr/token) or make OIDC discovery reachable.");
    }
    async bindUiSession() {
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
        }
        else {
            this.aclService.setRole(user.permissions);
        }
        const settingsModule = this.geex["settings"];
        const settings = settingsModule?.settings?.() ?? [];
        const appName = settings.find(x => x?.name == GEEX_APP_NAME_SETTING)?.value;
        if (appName) {
            this.settingsService.setApp({ name: appName });
        }
        let menus = this.defaultMenus.map(menu => ({
            ...menu,
            children: menu.children ? [...menu.children] : menu.children,
        }));
        const settingMenus = settings.find(x => x?.name == GEEX_APP_MENU_SETTING)?.value;
        if (Array.isArray(settingMenus) && settingMenus.length && settingMenus.every(hasValidMenuShape)) {
            menus = settingMenus.map(menu => ({
                ...menu,
                children: menu.children ? [...menu.children] : menu.children,
            }));
        }
        const contributions = this.injector.get(GEEX_MENU_CONTRIBUTIONS, []);
        const contributedGroups = [];
        for (const contribution of contributions) {
            for (const item of (await contribution.resolve(user))) {
                if (item.group === true) {
                    contributedGroups.push(item);
                    continue;
                }
                // Leaf items must stay under a group. Delon top-level `group !== false` renders
                // as a non-clickable title without icons; never promote bare leaves to top-level.
                const leaf = {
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
                }
                else {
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
        const visibleMenus = (items) => items.flatMap(item => {
            if (modules.some(module => module.isMenuVisible?.(item) === false))
                return [];
            if (!item.children?.length)
                return [item];
            const children = visibleMenus(item.children);
            return children.length || item.link || item.externalLink ? [{ ...item, children }] : [];
        });
        this.menuService.add(visibleMenus([...menus, ...contributedGroups]));
        this.menuService.resume();
        const i18n = this.resolveI18nAdapter();
        const translations = settings.find(x => x?.name == GEEX_LOCALIZATION_DATA_SETTING)?.value;
        if (translations && typeof translations === "object")
            i18n?.merge(translations);
        const backendLang = settings.find(x => x?.name == GEEX_LOCALIZATION_LANGUAGE_SETTING)?.value;
        if (backendLang) {
            this.settingsService.setLayout("lang", backendLang);
            i18n?.use(backendLang);
        }
        else {
            const cachedLang = this.settingsService.layout.lang;
            if (cachedLang) {
                i18n?.use(cachedLang);
            }
        }
    }
    /** The issuer owns the first guarded navigation while the current document is leaving. */
    consumeAutoLoginRedirect() {
        if (!this.autoLoginPending)
            return false;
        this.autoLoginPending = false;
        return true;
    }
    async tryAutoOAuthLogin() {
        const url = new URL(location.href);
        if (!url.searchParams.get("_autoLogin"))
            return;
        url.searchParams.delete("_autoLogin");
        const target = url.pathname + url.search + url.hash;
        history.replaceState(history.state, "", url.href);
        sessionStorage.setItem(autoLoginTarget, target);
        this.login.start(target);
        this.autoLoginPending = true;
    }
    findMenuByLink(menus, link) {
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
    findSystemConfigGroup(menus) {
        return menus.find(m => m.i18n === "Common.menu.systemConfig" ||
            m.i18n === "menu.systemConfig" ||
            m.children?.some(c => c.link === "/settings" ||
                c.link === "/tenant" ||
                c.link === "/blob-storage" ||
                c.link === "/mocking" ||
                c.i18n === "Common.menu.settings" ||
                c.i18n === "Common.menu.tenant" ||
                c.i18n === "Mocking.title"));
    }
    resolveI18nAdapter() {
        const service = this.injector.get(GEEX_I18N_SERVICE, null);
        if (service && typeof service.merge === "function" && typeof service.use === "function") {
            return service;
        }
        return null;
    }
    /** Safe read: guardedSignal throws before auth.init finishes. */
    readAuthUser() {
        try {
            return this.geex.authentication.user() ?? undefined;
        }
        catch {
            return undefined;
        }
    }
    /**
     * After OIDC, auth.init may have finished with a null user (token race) or still be settling.
     * Never throw EmptyError into bootstrap (that becomes the 500 page).
     */
    async resolveAuthUser() {
        let user = this.readAuthUser();
        if (user) {
            return user;
        }
        await this.geex.authentication.init(true);
        user = this.readAuthUser();
        if (user)
            return user;
        return firstValueFrom(interval(100).pipe(filter(() => this.readAuthUser() != undefined), map$1(() => this.readAuthUser()), takeUntil(timer(5000))), { defaultValue: undefined });
    }
    async confirmTenant() {
        const url = new URL(location.href);
        const failed = history.state?.geexTenantTarget;
        if (typeof failed === "string" && url.href === new URL(this.loginPath, url.origin).href && URL.canParse(failed)) {
            const target = new URL(failed);
            if (target.origin === url.origin && target.searchParams.has("__tenant")) {
                return this.recoverTenant(target, history.state.geexTenantIssue);
            }
        }
        const code = url.searchParams.get("__tenant");
        if (code === null)
            return true;
        const tenants = this.geex.multiTenant;
        // An explicit host link is still valid when only the host exists.
        const result = code === "" && tenants && !tenants.enabled() ? "applied" : await tenants?.switchTenant(code);
        if (result === "superseded")
            return false;
        if (result !== "applied")
            return this.recoverTenant(url, result);
        url.searchParams.delete("__tenant");
        history.replaceState(history.state, "", url.href);
        return true;
    }
    recoverTenant(target, reason) {
        const issue = reason === "invalid" || reason === "disabled" ? reason : "unavailable";
        // Keep the link on this history entry only. Reloading the login page must not resume the old session.
        history.replaceState({ ...history.state, geexTenantTarget: target.href, geexTenantIssue: issue }, "", this.loginPath);
        this.recovery = {
            code: target.searchParams.get("__tenant"),
            issue,
            retry: () => location.replace(target.href),
            finish: () => {
                const { geexTenantTarget, geexTenantIssue, ...state } = history.state;
                history.replaceState(state, "", this.loginPath);
            },
        };
        return false;
    }
    ensureSessionWatch() {
        if (this.sessionWatchStarted) {
            return;
        }
        this.sessionWatchStarted = true;
        this.oAuthService.setupAutomaticSilentRefresh();
        this.oAuthService["initSessionCheck"]();
        const loginUrl = this.loginPath;
        const modalCopy = this.sessionTerminatedCopy;
        this.oAuthService.events.subscribe(e => {
            if (e instanceof OAuthErrorEvent && e.reason?.status == 401) {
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
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexStartupService, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexStartupService });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexStartupService, decorators: [{
            type: Injectable
        }] });

function provideGeexStartup(options) {
    return [
        { provide: GEEX_STARTUP_OPTIONS, useValue: options },
        { provide: GEEX_BLOCK_DEBUGGER, useValue: options.blockDebugger ?? false },
        DebuggerBlockerService,
        GeexStartupService,
        provideAppInitializer(() => inject(GeexStartupService).load()),
    ];
}

function mergeGeexI18nPacks(base, ...overlays) {
    return merge({}, base, ...overlays);
}

class GeexTranslateLoader {
    packs = inject(GEEX_I18N_PACKS, { optional: true });
    getTranslation(lang) {
        if (this.packs?.[lang]) {
            return of(this.packs[lang]);
        }
        return of({});
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTranslateLoader, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTranslateLoader, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTranslateLoader, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

const currentDictionary = signal(geexI18nPacks["zh-cn"], ...(ngDevMode ? [{ debugName: "currentDictionary" }] : []));
// Reading the signal inside the proxy also invalidates computed columns and zoneless views.
const I18N = new Proxy({}, {
    get(_target, prop) {
        const dictionary = currentDictionary();
        const value = Reflect.get(dictionary, prop);
        return typeof value === "function" ? value.bind(dictionary) : value;
    },
});

const DEFAULT = "zh-cn";
const LANGS = {
    "zh-cn": {
        text: "简体中文",
        ng: ngZh,
        zorro: zh_CN$1,
        date: zhCN$1,
        delon: zh_CN,
        abbr: "🇨🇳",
    },
    "en-us": {
        text: "English",
        ng: ngEn,
        zorro: en_US$1,
        date: enUS$1,
        delon: en_US,
        abbr: "🇺🇸",
    },
};
function attachGetter(key, value) {
    if (value === null || typeof value !== "object")
        return;
    for (const [childKey, child] of Object.entries(value)) {
        attachGetter(`${key}.${childKey}`, child);
    }
    // Generated labels can include a field named Get.
    if (Object.hasOwn(value, "get"))
        return;
    const dictionary = value;
    dictionary["get"] = (childKey, notFoundValue) => dictionary[childKey] ?? notFoundValue ?? `${key}.${childKey}`;
}
function attachGettersToPacks(packs) {
    for (const pack of Object.values(packs)) {
        for (const [key, value] of Object.entries(pack))
            attachGetter(`I18N.${key}`, value);
    }
}
/**
 * Alain + kiwi i18n runtime. Packs come from `GEEX_I18N_PACKS` (host zh-CN/en-US assembly).
 */
class GeexI18nService {
    _default = DEFAULT;
    change$ = new BehaviorSubject(null);
    kiwiLangs;
    _langs = Object.keys(LANGS).map(code => {
        const item = LANGS[code];
        return { code, text: item.text, abbr: item.abbr };
    });
    settings = inject(SettingsService);
    nzI18nService = inject(NzI18nService);
    delonLocaleService = inject(DelonLocaleService);
    translate = inject(TranslateService);
    packs = inject(GEEX_I18N_PACKS);
    constructor() {
        this.kiwiLangs = this.packs ?? {};
        attachGettersToPacks(this.kiwiLangs);
        const lans = this._langs.map(item => item.code);
        this.translate.addLangs(lans);
        const defaultLan = this.getDefaultLang().toLowerCase();
        this._default = lans.includes(defaultLan) ? defaultLan : DEFAULT;
        this.updateLangData(this._default);
        this.translate.use(this._default).subscribe(() => this.change$.next(this._default));
    }
    /** Current kiwi dictionary (also mirrored by module `I18N`). */
    get dictionary() {
        return I18N;
    }
    getDefaultLang() {
        if (this.settings.layout.lang) {
            return this.settings.layout.lang;
        }
        return (navigator.languages?.[0] || navigator.language || DEFAULT).toLowerCase();
    }
    updateLangData(lang) {
        const item = LANGS[lang.toLocaleLowerCase()] ?? LANGS[DEFAULT];
        registerLocaleData(item.ng);
        this.nzI18nService.setLocale(item.zorro);
        this.nzI18nService.setDateLocale(item.date);
        // Delon revalidates mounted fields synchronously when its locale changes.
        currentDictionary.set(kiwiIntl.init(lang, this.kiwiLangs));
        this.delonLocaleService.setLocale(item.delon);
    }
    get change() {
        return this.change$.asObservable().pipe(filter$1(w => w != null));
    }
    merge(translations) {
        merge(this.kiwiLangs, translations);
        attachGettersToPacks(this.kiwiLangs);
        currentDictionary.set(kiwiIntl.init(this.currentLang, this.kiwiLangs));
    }
    use(lang) {
        lang = (lang || this.translate.getDefaultLang() || this._default).toLowerCase();
        if (!Object.hasOwn(LANGS, lang))
            lang = DEFAULT;
        if (this.currentLang === lang) {
            return;
        }
        this.updateLangData(lang);
        this.translate.use(lang).subscribe(() => this.change$.next(lang));
    }
    getLangs() {
        return this._langs;
    }
    fanyi(key, interpolateParams) {
        const result = this.translate.instant(key, interpolateParams);
        if (key == result) {
            return `I18N.${key}`;
        }
        return result;
    }
    get defaultLang() {
        return this._default;
    }
    get currentLang() {
        return this.translate.currentLang || this.translate.getDefaultLang() || this._default;
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexI18nService, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexI18nService });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexI18nService, decorators: [{
            type: Injectable
        }], ctorParameters: () => [] });

/**
 * Register kiwi packs + GeexI18nService + Alain/ngx-translate wiring.
 */
function provideGeexI18n(packs, options = {}) {
    return [
        { provide: GEEX_I18N_PACKS, useValue: mergeGeexI18nPacks(geexI18nPacks, packs) },
        GeexI18nService,
        { provide: GEEX_I18N_SERVICE, useExisting: GeexI18nService },
        { provide: GEEX_I18N, useValue: I18N },
        provideEnvironmentInitializer(() => { inject(GeexI18nService); }),
        { provide: ALAIN_I18N_TOKEN, useExisting: GeexI18nService },
        importProvidersFrom(TranslateModule.forRoot({
            loader: {
                provide: TranslateLoader,
                useClass: GeexTranslateLoader,
            },
            fallbackLang: options.fallbackLang ?? "en",
        })),
    ];
}

const GEEX_CANCEL_AUTHENTICATION_DOCUMENT = new InjectionToken("GEEX_CANCEL_AUTHENTICATION_DOCUMENT");
/** Header profile route (default `/identity/me`). */
const GEEX_PROFILE_PATH = new InjectionToken("GEEX_PROFILE_PATH", {
    providedIn: "root",
    factory: () => "/identity/me",
});
/** Header profile menu label override. */
const GEEX_PROFILE_LABEL = new InjectionToken("GEEX_PROFILE_LABEL");

const cancelAuthenticationMutation = gql$1 `
  mutation cancelAuthenticate {
    cancelAuthentication
  }
`;
class GeexAuthLogout {
    I18N = inject(GEEX_I18N);
    apollo = inject(Apollo);
    oauth = inject(OAuthService);
    settings = inject(SettingsService);
    acl = inject(ACLService);
    router = inject(Router);
    loginPath = inject(GEEX_LOGIN_PATH);
    afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
    cancelDocument = inject(GEEX_CANCEL_AUTHENTICATION_DOCUMENT, { optional: true });
    async logout() {
        const mutation = this.cancelDocument ?? cancelAuthenticationMutation;
        const result = await firstValueFrom(this.apollo.mutate({ mutation, errorPolicy: "none" }));
        if (result.data?.cancelAuthentication !== true)
            throw new Error(this.I18N.Geex.session.logoutFailed);
        await this.finishLogout();
    }
    /** Complete local and OIDC sign-out after the server has already revoked this session. */
    async finishLogout() {
        this.settings.setUser({});
        this.acl.set({});
        this.oauth.logOut({ client_id: this.oauth.clientId });
        // With an end-session endpoint, the issuer redirects to the registered login page.
        if (this.oauth.logoutUrl)
            return;
        await this.router.navigateByUrl(this.loginPath);
        this.afterLoginNavigate();
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogout, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogout, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexAuthLogout, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

/** Convert the exact user input once at the Identity / Authentication request boundary. */
function passwordDigest(value) {
    return SparkMD5.hash(value);
}

function setByPath(target, path, value) {
    const parts = path.split(".");
    let cur = target;
    for (let i = 0; i < parts.length - 1; i++) {
        const key = parts[i];
        const next = cur[key];
        if (next == null || typeof next !== "object") {
            cur[key] = {};
        }
        cur = cur[key];
    }
    cur[parts[parts.length - 1]] = value;
}
/** Deep-set env from flat / dotted override keys. Host may pass typed `environment` objects. */
function applyEnvironmentOverrides(env, override) {
    const target = env;
    for (const [key, value] of Object.entries(override)) {
        if (key.includes(".")) {
            setByPath(target, key, value);
        }
        else {
            target[key] = value;
        }
    }
}
/**
 * Loads `/assets/environment.override.js` (or options.url) and merges into env.
 * Missing / invalid override is non-fatal.
 */
async function loadEnvironmentOverrides(env, options = {}) {
    const url = options.url ?? "/assets/environment.override.js";
    try {
        const mod = await import(/* @vite-ignore */ /* webpackIgnore: true */ url);
        const override = (mod.default ?? mod);
        if (override && typeof override === "object") {
            applyEnvironmentOverrides(env, override);
            return;
        }
        if (options.onInvalid) {
            options.onInvalid(override, url);
        }
        else {
            console.warn(`[environment] Invalid override export from ${url}, expected object. Using defaults.`, override);
        }
    }
    catch (error) {
        if (options.onLoadError) {
            options.onLoadError(error, url);
        }
        else {
            console.warn(`[environment] Failed to load ${url}, using defaults.`, error);
        }
    }
}

function provideGeexHttp(options) {
    return [
        { provide: GEEX_API_BASE_URL, useValue: options.apiBaseUrl },
        GeexHttpInterceptor,
        { provide: HTTP_INTERCEPTORS, useExisting: GeexHttpInterceptor, multi: true },
    ];
}

class BusinessComponentBase {
    acl = inject(ACLService);
    apollo = inject(Apollo);
    mutation = new GeexMutation();
    i18n = inject(GEEX_I18N_SERVICE, { optional: true });
    modal = inject(ModalHelper);
    msgSrv = inject(NzMessageService);
    nzModalSrv = inject(NzModalService);
    router = inject(Router);
    params;
    I18N = inject(GEEX_I18N);
    AppPermission = inject(GEEX_APP_PERMISSION);
    can(permission) {
        return this.acl.can(permission);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: BusinessComponentBase, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: BusinessComponentBase });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: BusinessComponentBase, decorators: [{
            type: Injectable
        }] });

// @ts-nocheck
/* eslint-disable */
// Converted from UMD rison.js for ng-packagr bundling
var risonRegex = /^\s*(?:\([^()]*:[^()]*\)|!\([^()]*\)|!t|!f|!n|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE]\d+)?|'(?:[^'!]|!(?:'|!))*'|[A-Za-z0-9_./~-]+)\s*$/;
const exports$1 = {};
var rison = exports$1;
//////////////////////////////////////////////////
//
//  the stringifier is based on
//    http://json.org/json.js as of 2006-04-28 from json.org
//  the parser is based on 
//    http://osteele.com/sources/openlaszlo/json
//
if (typeof rison == 'undefined')
    window.rison = {};
/**
*  rules for an uri encoder that is more tolerant than encodeURIComponent
*
*  encodeURIComponent passes  ~!*()-_.'
*
*  we also allow              ,:@$/
*
*/
rison.uri_ok = {
    '~': true, '!': true, '*': true, '(': true, ')': true,
    '-': true, '_': true, '.': true, ',': true,
    ':': true, '@': true, '$': true,
    "\"": true, '/': true
};
/*
* we divide the uri-safe glyphs into three sets
*   <rison> - used by rison                         ' ! : ( ) ,
*   <reserved> - not common in strings, reserved    * @ $ & ; =
*
* we define <identifier> as anything that's not forbidden
*/
/**
* punctuation characters that are legal inside ids.
*/
// this var isn't actually used
//rison.idchar_punctuation = "_-./~";  
(function () {
    var l = [];
    for (var hi = 0; hi < 16; hi++) {
        for (var lo = 0; lo < 16; lo++) {
            if (hi + lo == 0)
                continue;
            var c = String.fromCharCode(hi * 16 + lo);
            if (!/\w|[-_.\/~]/.test(c))
                l.push('\\u00' + hi.toString(16) + lo.toString(16));
        }
    }
    /**
     * characters that are illegal inside ids.
     * <rison> and <reserved> classes are illegal in ids.
     *
     */
    rison.not_idchar = l.join("");
    //idcrx = new RegExp('[' + rison.not_idchar + ']');
    //console.log('NOT', (idcrx.test(' ')) );
})();
//rison.not_idchar  = " \t\r\n\"<>[]{}'!=:(),*@$;&";
rison.not_idchar = " '!:(),*@$";
/**
* characters that are illegal as the start of an id
* this is so ids can't look like numbers.
*/
rison.not_idstart = "-0123456789";
(function () {
    var idrx = '[^' + rison.not_idstart + rison.not_idchar +
        '][^' + rison.not_idchar + ']*';
    rison.id_ok = new RegExp('^' + idrx + '$');
    // regexp to find the end of an id when parsing
    // g flag on the regexp is necessary for iterative regexp.exec()
    rison.next_id = new RegExp(idrx, 'g');
})();
/**
* this is like encodeURIComponent() but quotes fewer characters.
*
* @see rison.uri_ok
*
* encodeURIComponent passes   ~!*()-_.'
* rison.quote also passes   ,:@$/
*   and quotes " " as "+" instead of "%20"
*/
rison.quote = function (x) {
    if (/^[-A-Za-z0-9~!*()_.",:@$\/]*$/.test(x))
        return x;
    return encodeURIComponent(x)
        .replace('%2C', ',', 'g')
        .replace('%3A', ':', 'g')
        .replace('%40', '@', 'g')
        .replace('%24', '$', 'g')
        .replace('%2F', '/', 'g')
        .replace('%20', '+', 'g');
};
//
//  based on json.js 2006-04-28 from json.org
//  license: http://www.json.org/license.html
//
//  hacked by nix for use in uris.
//
(function () {
    var s = {
        array: function (x) {
            var a = ['!('], b, f, i, l = x.length, v;
            for (i = 0; i < l; i += 1) {
                v = x[i];
                f = s[typeof v];
                if (f) {
                    v = f(v);
                    if (typeof v == 'string') {
                        if (b) {
                            a[a.length] = ',';
                        }
                        a[a.length] = v;
                        b = true;
                    }
                }
            }
            a[a.length] = ')';
            return a.join("");
        },
        'boolean': function (x) {
            if (x)
                return '!t';
            return '!f';
        },
        'null': function (x) {
            return "!n";
        },
        number: function (x) {
            if (!isFinite(x))
                return '!n';
            // strip '+' out of exponent, '-' is ok though
            return String(x).replace(/\+/, "");
        },
        object: function (x) {
            if (x) {
                if (Array.isArray(x)) {
                    return s.array(x);
                }
                if (x instanceof Date) {
                    return `!d"${x.toISOString()}"`;
                }
                // WILL: will this work on non-Firefox browsers?
                if (typeof x.__prototype__ === 'object' && typeof x.__prototype__.encode_rison !== 'undefined')
                    return x.encode_rison();
                var a = ['('], b, f, i, v, ki, ks = [];
                for (i in x)
                    ks[ks.length] = i;
                ks.sort();
                for (ki = 0; ki < ks.length; ki++) {
                    i = ks[ki];
                    v = x[i];
                    f = s[typeof v];
                    if (f) {
                        v = f(v);
                        if (typeof v == 'string') {
                            if (b) {
                                a[a.length] = ',';
                            }
                            a.push(s.string(i), ':', v);
                            b = true;
                        }
                    }
                }
                a[a.length] = ')';
                return a.join("");
            }
            return '!n';
        },
        string: function (x) {
            if (x == "")
                return "\"\"";
            if (rison.id_ok.test(x) && !x.includes('"'))
                return x;
            x = x.replace(/["!]/g, "!$&");
            return "\"" + x + "\"";
        },
        undefined: function (x) {
            throw new Error("rison can't encode the undefined value");
        }
    };
    /**
     * rison-encode a javascript structure
     *
     *  implemementation based on Douglas Crockford's json.js:
     *    http://json.org/json.js as of 2006-04-28 from json.org
     *
     */
    rison.encode = function (v) {
        return s[typeof v](v);
    };
    /**
     * rison-encode a javascript object without surrounding parens
     *
     */
    rison.encode_object = function (v) {
        if (typeof v != 'object' || v === null || Array.isArray(v))
            throw new Error("rison.encode_object expects an object argument");
        var r = s[typeof v](v);
        return r.substring(1, r.length - 1);
    };
    /**
     * rison-encode a javascript array without surrounding parens
     *
     */
    rison.encode_array = function (v) {
        if (!Array.isArray(v))
            throw new Error("rison.encode_array expects an array argument");
        var r = s[typeof v](v);
        return r.substring(2, r.length - 1);
    };
    /**
     * rison-encode and uri-encode a javascript structure
     *
     */
    rison.encode_uri = function (v) {
        return rison.quote(s[typeof v](v));
    };
})();
//
// based on openlaszlo-json and hacked by nix for use in uris.
//
// Author: Oliver Steele
// Copyright: Copyright 2006 Oliver Steele.  All rights reserved.
// Homepage: http://osteele.com/sources/openlaszlo/json
// License: MIT License.
// Version: 1.0
/**
* parse a rison string into a javascript structure.
*
* this is the simplest decoder entry point.
*
*  based on Oliver Steele's OpenLaszlo-JSON
*     http://osteele.com/sources/openlaszlo/json
*/
rison.decode = function (r) {
    var errcb = function (e) { throw Error('rison decoder error: ' + e); };
    var p = new rison.parser(errcb);
    return p.parse(r);
};
/**
* decode a GeexRouter query param value.
* falls back to the raw string when the value is not valid rison
* (e.g. external OAuth callbacks that bypass GeexRouter encoding).
*/
rison.decode_query_param = function (r) {
    if (r == null || r === "") {
        return "";
    }
    try {
        var decoded = rison.decode(r);
        return decoded == null ? "" : String(decoded);
    }
    catch (e) {
        return String(r);
    }
};
/**
* parse an o-rison string into a javascript structure.
*
* this simply adds parentheses around the string before parsing.
*/
rison.decode_object = function (r) {
    return rison.decode('(' + r + ')');
};
/**
* parse an a-rison string into a javascript structure.
*
* this simply adds array markup around the string before parsing.
*/
rison.decode_array = function (r) {
    return rison.decode('!(' + r + ')');
};
/**
* construct a new parser object for reuse.
*
* @constructor
* @class A Rison parser class.  You should probably
*        use rison.decode instead.
* @see rison.decode
*/
rison.parser = function (errcb) {
    this.errorHandler = errcb;
};
/**
* a string containing acceptable whitespace characters.
* by default the rison decoder tolerates no whitespace.
* to accept whitespace set rison.parser.WHITESPACE = " \t\n\r\f";
*/
rison.parser.WHITESPACE = "";
// expose this as-is?
rison.parser.prototype.setOptions = function (options) {
    if (options['errorHandler'])
        this.errorHandler = options.errorHandler;
};
/**
* parse a rison string into a javascript structure.
*/
rison.parser.prototype.parse = function (str) {
    this.string = str;
    this.index = 0;
    this.message = null;
    var value = this.readValue();
    if (!this.message && this.next())
        value = this.error("unable to parse string as rison: '" + rison.encode(str) + "\"");
    if (this.message && this.errorHandler)
        this.errorHandler(this.message, this.index);
    return value;
};
rison.parser.prototype.error = function (message) {
    if (typeof (console) != 'undefined')
        console.log('rison parser error: ', message);
    this.message = message;
    return undefined;
};
rison.parser.prototype.readValue = function () {
    var c = this.next();
    var fn = c && this.table[c];
    if (fn)
        return fn.apply(this);
    // fell through table, parse as an id
    var s = this.string;
    var i = this.index - 1;
    // Regexp.lastIndex may not work right in IE before 5.5?
    // g flag on the regexp is also necessary
    rison.next_id.lastIndex = i;
    var m = rison.next_id.exec(s);
    // console.log('matched id', i, r.lastIndex);
    if (m.length > 0) {
        var id = m[0];
        this.index = i + id.length;
        return id; // a string
    }
    if (c)
        return this.error("invalid character: '" + c + "\"");
    return this.error("empty expression");
};
rison.parser.parse_date = function (parser) {
    var c;
    while ((c = parser.next()) != "Z") {
        --parser.index;
        var n = parser.readValue();
        if (typeof n == "undefined")
            return undefined;
        return new Date(n);
    }
    return undefined;
};
rison.parser.parse_array = function (parser) {
    var ar = [];
    var c;
    while ((c = parser.next()) != ')') {
        if (!c)
            return parser.error("unmatched '!('");
        if (ar.length) {
            if (c != ',')
                parser.error("missing ','");
        }
        else if (c == ',') {
            return parser.error("extra ','");
        }
        else
            --parser.index;
        var n = parser.readValue();
        if (typeof n == "undefined")
            return undefined;
        ar.push(n);
    }
    return ar;
};
rison.parser.bangs = {
    t: true,
    f: false,
    n: null,
    '(': rison.parser.parse_array,
    d: rison.parser.parse_date
};
rison.parser.prototype.table = {
    '!': function () {
        var s = this.string;
        var c = s.charAt(this.index++);
        if (!c)
            return this.error('"!" at end of input');
        var x = rison.parser.bangs[c];
        if (typeof (x) == 'function') {
            return x.call(null, this);
        }
        else if (typeof (x) == 'undefined') {
            return this.error('unknown literal: "!' + c + '"');
        }
        return x;
    },
    '(': function () {
        var o = {};
        var c;
        var count = 0;
        while ((c = this.next()) != ')') {
            if (count) {
                if (c != ',')
                    this.error("missing ','");
            }
            else if (c == ',') {
                return this.error("extra ','");
            }
            else
                --this.index;
            var k = this.readValue();
            if (typeof k == "undefined")
                return undefined;
            if (this.next() != ':')
                return this.error("missing ':'");
            var v = this.readValue();
            if (typeof v == "undefined")
                return undefined;
            o[k] = v;
            count++;
        }
        return o;
    },
    "\"": function () {
        var s = this.string;
        var i = this.index;
        var start = i;
        var segments = [];
        var c;
        while ((c = s.charAt(i++)) != "\"") {
            //if (i == s.length) return this.error('unmatched "\""');
            if (!c)
                return this.error('unmatched "\""');
            if (c == '!') {
                if (start < i - 1)
                    segments.push(s.slice(start, i - 1));
                c = s.charAt(i++);
                if ("!'\"".indexOf(c) >= 0) {
                    segments.push(c);
                }
                else {
                    return this.error('invalid string escape: "!' + c + '"');
                }
                start = i;
            }
        }
        if (start < i - 1)
            segments.push(s.slice(start, i - 1));
        this.index = i;
        return segments.length == 1 ? segments[0] : segments.join("");
    },
    // Also any digit.  The statement that follows this table
    // definition fills in the digits.
    '-': function () {
        var s = this.string;
        var i = this.index;
        var start = i - 1;
        var state = 'int';
        var permittedSigns = '-';
        var transitions = {
            'int+.': 'frac',
            'int+e': 'exp',
            'frac+e': 'exp'
        };
        do {
            var c = s.charAt(i++);
            if (!c)
                break;
            if ('0' <= c && c <= '9')
                continue;
            if (permittedSigns.indexOf(c) >= 0) {
                permittedSigns = "";
                continue;
            }
            state = transitions[state + '+' + c.toLowerCase()];
            if (state == 'exp')
                permittedSigns = '-';
        } while (state);
        this.index = --i;
        s = s.slice(start, i);
        if (s == '-')
            return this.error("invalid number");
        return Number(s);
    }
};
// copy table['-'] to each of table[i] | i <- '0'..'9':
(function (table) {
    for (var i = 0; i <= 9; i++)
        table[String(i)] = table['-'];
})(rison.parser.prototype.table);
// return the next non-whitespace character, or undefined
rison.parser.prototype.next = function () {
    var s = this.string;
    var i = this.index;
    do {
        if (i == s.length)
            return undefined;
        var c = s.charAt(i++);
    } while (rison.parser.WHITESPACE.indexOf(c) >= 0);
    this.index = i;
    return c;
};

const GEEX_TAB_DEFAULTS = new InjectionToken("GEEX_TAB_DEFAULTS", {
    providedIn: "root", factory: () => ({ menu: "path", other: "full" }),
});
const serializer = new DefaultUrlSerializer();
function geexTabPath(url) {
    const tree = serializer.parse(url);
    return serializer.serialize(new UrlTree(tree.root));
}
function geexTabKey(url, policy) {
    const tree = serializer.parse(url);
    const query = {};
    if (policy.reuse !== "path") {
        const keys = policy.reuse === "query" && policy.queryKeys ? policy.queryKeys : Object.keys(tree.queryParams);
        for (const key of [...new Set(keys)].sort()) {
            if (Object.prototype.hasOwnProperty.call(tree.queryParams, key))
                query[key] = tree.queryParams[key];
        }
    }
    return serializer.serialize(new UrlTree(tree.root, query, policy.reuse === "full" || policy.reuse === "none" ? tree.fragment : null));
}
class GeexTabPolicy {
    menus = inject(MenuService);
    defaults = inject(GEEX_TAB_DEFAULTS);
    menuPath(url, recursive = false) {
        return this.menus.getPathByUrl(geexTabPath(url), recursive);
    }
    resolve(url, snapshot) {
        while (snapshot?.firstChild)
            snapshot = snapshot.firstChild;
        const data = snapshot?.routeConfig?.data;
        if (data?.["tab"])
            return data["tab"];
        if (data?.["reuse"] === false)
            return { reuse: "none" };
        return { reuse: this.menuPath(url).length ? this.defaults.menu : this.defaults.other };
    }
    key(url, snapshot) {
        return geexTabKey(url, this.resolve(url, snapshot));
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabPolicy, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabPolicy, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabPolicy, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });

const switchTab = Symbol("geex.switchTab");
/** Use this in a page field initializer. The page owns the draft and its saved baseline. */
function injectGeexCanLeave(page, title) {
    const i18n = inject(GEEX_I18N);
    const messages = inject(NzMessageService);
    const modal = inject(NzModalService);
    const tabs = inject(ReuseTabService, { optional: true });
    const router = inject(Router);
    let confirmation;
    return async () => {
        const labels = i18n.Geex.editDraft;
        if (page.saving) {
            messages.info(labels.saving);
            return false;
        }
        if (!page.dirty)
            return true;
        const name = tabs?.get(router.url)?.title.text;
        const current = name && name !== router.url ? name : labels.currentPage;
        confirmation ??= confirmDiscard(modal, labels, current, title?.())
            .finally(() => confirmation = undefined);
        return confirmation;
    };
}
const canLeaveGeexEdit = async (page, current) => {
    const navigation = inject(Router).currentNavigation();
    const info = navigation?.extras.info;
    const keepEditor = info === switchTab && inject(RouteReuseStrategy).shouldDetach(current);
    if (!await canLeaveGeexForms())
        return false;
    if (keepEditor)
        return true;
    if (!await page.canLeave())
        return false;
    if (navigation)
        navigation.extras.closeCurrentTab = true;
    return true;
};
function isRouteActive(router, source) {
    const contains = (route) => route === source || route.children.some(contains);
    return contains(router.routerState.root);
}
function cachedEditor(handle) {
    const page = handle?.componentRef?.instance;
    return typeof page?.canLeave === "function" ? page : undefined;
}
/** The editor can finish after its list has already been reattached. */
class ListInvalidation {
    location = inject(Location);
    saved = new Subject();
    get originKey() {
        return this.location.getState()?.geexTab?.origin?.key;
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ListInvalidation, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ListInvalidation, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ListInvalidation, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }] });
/** Capture the original list while opening a composite page, before navigation can change history.state. */
function injectGeexListRefresh() {
    const lists = inject(ListInvalidation);
    const origin = lists.originKey;
    return () => { if (origin)
        lists.saved.next(origin); };
}
class GeexTabService {
    router = inject(Router);
    location = inject(Location);
    reuse = inject(ReuseTabService);
    policy = inject(GeexTabPolicy);
    origins = new Map();
    constructor() {
        this.router.events.pipe(takeUntilDestroyed()).subscribe(event => {
            if (!(event instanceof NavigationEnd))
                return;
            const context = this.location.getState()?.geexTab;
            if (context?.url === this.router.url && context.origin?.url?.startsWith("/") && !context.origin.url.startsWith("//")) {
                this.origins.set(this.currentKey(), context.origin);
            }
        });
    }
    currentKey() {
        return this.policy.key(this.router.url, this.router.routerState.snapshot.root);
    }
    contextFor(url) {
        const item = this.reuse.get(url);
        const key = this.policy.key(url, item?._snapshot);
        const origin = item ? this.origins.get(key) : undefined;
        return origin ? { geexTab: { url, origin } } : {};
    }
    async open(commands, extras = {}) {
        const tree = this.router.createUrlTree(commands, extras);
        const url = this.router.serializeUrl(tree);
        const item = this.reuse.get(url);
        const key = this.policy.key(url, item?._snapshot);
        const retained = item && this.policy.resolve(url, item._snapshot).reuse !== "none" ? this.origins.get(key) : undefined;
        const origin = retained ?? { key: this.currentKey(), url: this.router.url };
        return this.router.navigateByUrl(tree, { ...extras, info: switchTab, state: { ...extras.state, geexTab: { url, origin } } });
    }
    async activate(url) {
        return this.switchTo(url, false);
    }
    switchTo(url, replaceUrl) {
        return this.router.navigateByUrl(url, { info: switchTab, replaceUrl, state: this.contextFor(url) });
    }
    async openMenu(url) {
        const requested = typeof url === "string" ? url : this.router.serializeUrl(url);
        if (/[?#]/.test(requested))
            return this.activate(requested);
        return this.activate(this.reuse.get(requested)?.url ?? requested);
    }
    async closeCurrent(options) {
        const source = options.source;
        if (source && !isRouteActive(this.router, source)) {
            const item = this.reuse.items.find(candidate => candidate._handle && candidate._snapshot === source.snapshot);
            if (!item || this.policy.key(item.url, item._snapshot) === this.currentKey())
                return false;
            const editor = cachedEditor(item._handle);
            if (editor?.saving || editor?.dirty)
                return false;
            return this.close(item.url);
        }
        const closingUrl = this.router.url;
        const closingKey = this.currentKey();
        const restored = this.location.getState()?.geexTab;
        const origin = restored?.url === closingUrl ? restored.origin : this.origins.get(closingKey);
        const destination = origin?.key !== closingKey && origin?.url ? origin.url : options.fallbackUrl;
        const succeeded = await this.router.navigateByUrl(destination, {
            replaceUrl: true, forceReload: options.refreshOrigin, state: this.contextFor(destination),
        });
        if (!succeeded || this.currentKey() === closingKey)
            return false;
        this.reuse.close(closingUrl, true);
        this.origins.delete(closingKey);
        return true;
    }
    async close(url, includeNonCloseable = false) {
        const item = this.reuse.get(url);
        if (!item || (!includeNonCloseable && !item.closable))
            return false;
        const key = this.policy.key(item.url, item._snapshot);
        if (key === this.currentKey()) {
            const index = this.reuse.index(url);
            const adjacent = this.reuse.items[index + 1] ?? this.reuse.items[index - 1];
            if (!adjacent)
                return false;
            return this.closeCurrent({ fallbackUrl: adjacent.url });
        }
        const editor = cachedEditor(item._handle);
        if (editor?.saving)
            return editor.canLeave();
        if (editor?.dirty) {
            // Reattaching replaces the cached handle. Only discard the same editor after a successful return.
            const returnUrl = this.router.url;
            if (!await this.switchTo(item.url, true) || this.currentKey() !== key)
                return false;
            if (!await editor.canLeave() || this.currentKey() !== key)
                return false;
            if (!await this.switchTo(returnUrl, true) || this.router.url !== returnUrl)
                return false;
            if (cachedEditor(this.reuse.get(url)?._handle) !== editor || editor.saving)
                return false;
        }
        this.origins.delete(key);
        return this.reuse.close(item.url, includeNonCloseable);
    }
    async closeOthers(url, rightOnly, includeNonCloseable = false) {
        const index = this.reuse.index(url);
        if (index < 0)
            return false;
        const candidates = this.reuse.items.filter((item, i) => i !== index && (!rightOnly || i > index) && (includeNonCloseable || item.closable));
        if (candidates.some(item => this.policy.key(item.url, item._snapshot) === this.currentKey())) {
            if (!await this.activate(url))
                return false;
        }
        for (const item of candidates) {
            if (!await this.close(item.url, includeNonCloseable))
                return false;
        }
        return true;
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabService, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabService, providedIn: "root" });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabService, decorators: [{
            type: Injectable,
            args: [{ providedIn: "root" }]
        }], ctorParameters: () => [] });

function geexIsEqual(a, b) {
    if (Object.is(a, b)) {
        return true;
    }
    try {
        return JSON.stringify(a) === JSON.stringify(b);
    }
    catch {
        return false;
    }
}
class RoutedComponent extends BusinessComponentBase {
    defaultParams;
    paramsForm;
    params;
    title = signal(undefined, ...(ngDevMode ? [{ debugName: "title" }] : []));
    cdr = inject(ChangeDetectorRef);
    fb = inject(FormBuilder);
    loading = signal(false, ...(ngDevMode ? [{ debugName: "loading" }] : []));
    routeLoadFailed = signal(false, ...(ngDevMode ? [{ debugName: "routeLoadFailed" }] : []));
    loadingSrv = inject(LoadingService);
    location = inject(Location);
    reuseTabSrv = inject(ReuseTabService);
    route = inject(ActivatedRoute);
    titleSrv = inject(TitleService);
    tabs = inject(GeexTabService);
    routeErrors = inject(ErrorHandler);
    loadId = 0;
    loadedUrl;
    changes = inject(GeexDataChanges);
    changeLifetime = inject(DestroyRef);
    changeTypes = [];
    async checkDataChange(_current) { }
    changeBusy() { return this.loading() || this.mutation.pending(); }
    async ngOnInit() {
        if (this.changeTypes.length)
            this.changes.watch(this.changeLifetime, {
                types: this.changeTypes,
                active: () => isRouteActive(this.router, this.route),
                busy: () => this.changeBusy(),
                check: current => this.checkDataChange(current),
            });
        this.defaultParams = Object.fromEntries(Object.entries(this.routeParamsMappings).map(([key, mapping]) => [key, mapping.default]));
        this.params ??= signal(this.defaultParams);
        this.paramsForm ??= this.buildParamsForm(this.defaultParams);
    }
    constructor() {
        super();
        inject(DestroyRef).onDestroy(() => {
            // Closing a cached tab can leave a query in flight. Detachment alone keeps the page alive.
            ++this.loadId;
            this.loadedUrl = undefined;
        });
        effect(async () => {
            await this.handleRouteReload();
        }, {});
    }
    async retryRouteLoad() {
        if (this.routeLoadFailed() && !this.loading())
            await this.handleRouteReload();
    }
    /** Full route-reload pipeline; override to replace navigation side effects. */
    async handleRouteReload() {
        const navigation = this.router.navigationReload();
        if (!isRouteActive(this.router, this.route))
            return;
        const url = this.router.url;
        if (this.loadedUrl && !navigation?.extras?.forceReload) {
            if (this.loadedUrl === url)
                return;
            // A path-only editor must not rebind a dirty form when an obsolete query or fragment changes.
            if (this.route.snapshot.routeConfig?.data?.["tab"]?.reuse === "path" &&
                Object.keys(this.routeParamsMappings).every(key => this.routeParamsMappings[key].position === "pathParams") &&
                geexTabPath(this.loadedUrl) === geexTabPath(url))
                return;
        }
        const load = ++this.loadId;
        this.loadedUrl = url;
        this.loading.set(true);
        this.routeLoadFailed.set(false);
        try {
            const routeParams = {
                pathParams: await this.route.params.firstValuePromise(),
                queryParams: await this.route.queryParams.firstValuePromise(),
                fragment: await this.route.fragment.firstValuePromise(),
            };
            if (load !== this.loadId)
                return;
            const params = await this.resolve(routeParams);
            if (load !== this.loadId)
                return;
            this.syncParamsForm(params);
            this.params.set(params);
            await this.beforeOnRouted(params);
            if (load !== this.loadId)
                return;
            await this.onRouted(params);
            if (load !== this.loadId)
                return;
            await this.afterOnRouted(params);
            if (load !== this.loadId)
                return;
            const title = this.title();
            if (title && this.router.url === url && isRouteActive(this.router, this.route))
                this.reuseTabSrv.title = title;
        }
        catch (error) {
            if (load !== this.loadId)
                return;
            this.routeLoadFailed.set(true);
            this.loadedUrl = undefined;
            this.onRouteLoadFailed();
            this.routeErrors.handleError(error);
        }
        finally {
            if (load === this.loadId) {
                this.loading.set(false);
                this.cdr.markForCheck();
            }
        }
    }
    onRouteLoadFailed() { }
    syncParamsForm(params) {
        this.paramsForm.reset(params, { emitEvent: false });
    }
    beforeOnRouted(_params) { }
    afterOnRouted(_params) { }
    buildParamsForm(defaults) {
        return this.fb.group(Object.fromEntries(Object.entries(defaults).map(x => [x[0], new FormControl(x[1])])));
    }
    decodeQueryParam(raw, defaultValue, type) {
        // Direct links can contain ordinary text. Only quoted strings need Rison unescaping.
        if ((type === "string" || typeof defaultValue === "string") && typeof raw === "string") {
            return raw.startsWith('"') && raw.endsWith('"') ? exports$1.decode_query_param(raw) : raw;
        }
        return exports$1.decode(raw);
    }
    async resolve({ pathParams, queryParams, fragment }) {
        const params = {};
        if (this.routeParamsMappings) {
            const mappings = Object.entries(this.routeParamsMappings);
            mappings.forEach(([key, mappingValue]) => {
                const value = match(mappingValue.position)
                    .with("pathParams", () => pathParams?.[key])
                    .with("queryParams", () => {
                    const raw = queryParams?.[key];
                    if (raw == null || (raw === "" && mappingValue.type !== "string"))
                        return undefined;
                    return this.decodeQueryParam(raw, mappingValue.default, mappingValue.type);
                })
                    .with("fragment", () => fragment)
                    .exhaustive();
                params[key] = value ?? mappingValue.default;
            });
        }
        return params;
    }
    refresh() {
        return this.navigateWithParams(this.paramsForm.value);
    }
    navigateWithParams(params) {
        // A list action can finish after switching tabs. Reload on reattachment without navigating away.
        if (!isRouteActive(this.router, this.route)) {
            this.loadedUrl = undefined;
            return Promise.resolve(false);
        }
        const { pathParams, queryParams, fragment } = this.paramsToRouteParams(params);
        // Existing path parameters are already part of the URL. Repeating them creates matrix parameters.
        const changed = Object.entries(pathParams ?? {}).some(([key, value]) => String(value) !== this.route.snapshot.paramMap.get(key));
        return this.router.navigate(changed ? [".", pathParams] : ["."], {
            relativeTo: this.route,
            queryParams,
            fragment,
            forceReload: true,
            replaceUrl: true,
        });
    }
    reset() {
        this.paramsForm.reset(this.defaultParams, { emitEvent: false });
        this.refresh();
    }
    paramsToRouteParams(params) {
        const routeParams = { pathParams: {}, queryParams: {}, fragment: undefined };
        const mappings = Object.entries(this.routeParamsMappings);
        mappings.forEach(([key, mappingValue]) => {
            const paramValue = params[key] ?? mappingValue.default;
            const defaultParamValue = this.defaultParams[key];
            if (paramValue == undefined || this.isEqualToDefault(paramValue, defaultParamValue)) {
                return;
            }
            match(mappingValue.position)
                .with("pathParams", () => (routeParams.pathParams[key] = paramValue))
                .with("queryParams", () => (routeParams.queryParams[key] = paramValue))
                .with("fragment", () => (routeParams.fragment = paramValue))
                .exhaustive();
        });
        return routeParams;
    }
    isEqualToDefault(value, defaultValue) {
        return geexIsEqual(value, defaultValue);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedComponent, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedComponent });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedComponent, decorators: [{
            type: Injectable
        }], ctorParameters: () => [] });

class IncompleteListPageError extends Error {
}
/** Validate the entire response before using its count for navigation or batch selection. */
function requireListPage(page) {
    if (!Array.isArray(page?.items) || page.totalCount == null ||
        !Number.isSafeInteger(page.totalCount) || page.totalCount < 0)
        throw new IncompleteListPageError("Incomplete list page.");
    return page;
}

function listFilters(params) {
    const { pi, ps, sort, ...filters } = params;
    return filters;
}
/** A page index reuses that page. Select all rereads every page so it can compare the displayed versions. */
async function readSelection(selection, items, total, ps, { pi, loadPage, loadSelected, current, reviewed }) {
    const rows = new Map();
    const absent = new Set();
    const changed = [];
    let snapshot = reviewed?.();
    const baseline = snapshot && new Map(snapshot.map(row => [selection.key(row), row]));
    const review = () => {
        const latest = reviewed?.();
        if (!baseline || !latest || latest === snapshot)
            return;
        snapshot = latest;
        baseline.clear();
        for (const row of latest) {
            const key = selection.key(row);
            baseline.set(key, row);
            const seen = rows.get(key);
            if (seen ? !GeexListSelection.matches(row, seen) : absent.has(key))
                changed.push(row);
        }
    };
    const add = (page, count, expected) => {
        // An ID lookup returns all matches in one batch. A normal page reports the total for the whole query.
        let valid = expected ? page.length === count : count === total;
        for (const row of page) {
            if (!row) {
                valid = false;
                continue;
            }
            const key = selection.key(row);
            const seen = baseline?.get(key);
            if (seen && !GeexListSelection.matches(seen, row))
                changed.push(seen);
            if (rows.has(key) || (expected && !expected.delete(key)))
                valid = false;
            rows.set(key, row);
        }
        // An observed change is conclusive even if this response is inconsistent. A removal needs a complete read.
        if (changed.length)
            return false;
        if (!valid || rows.size > total)
            throw new IncompleteListPageError("Inconsistent list page.");
        // A complete ID batch proves absence even if a later request fails.
        if (expected && baseline)
            for (const key of expected) {
                const selected = baseline.get(key);
                if (selected)
                    changed.push(selected);
                else
                    absent.add(key);
            }
        return !changed.length;
    };
    const read = async (request, ids) => {
        try {
            const response = await request;
            if (!current())
                return false;
            review();
            const page = requireListPage(response);
            return add(page.items, page.totalCount, ids && new Set(ids));
        }
        catch (error) {
            // A new check can concern a version already seen, even when this request fails.
            if (!current())
                return false;
            review();
            if (changed.length)
                return false;
            throw error;
        }
    };
    const scanAll = pi == null && items.length !== total;
    if (!scanAll && !add(items, total))
        return { changed };
    const missing = !scanAll && rows.size !== total ? [...(baseline?.keys() ?? selection.ids())].filter(id => !rows.has(id)) : [];
    if (missing.length && loadSelected && ps > 0 && missing.every(id => typeof id === "string")) {
        let remaining = missing;
        for (let offset = 0; offset < remaining.length;) {
            const ids = remaining.slice(offset, offset + ps);
            offset += ps;
            const before = snapshot;
            if (!await read(loadSelected(ids), ids))
                return changed.length ? { changed } : undefined;
            if (baseline && before !== snapshot) {
                remaining = [...baseline.keys()].filter((id) => typeof id === "string" && !rows.has(id));
                offset = 0;
            }
        }
    }
    else if (scanAll || missing.length) {
        if (!loadPage || ps <= 0)
            throw new IncompleteListPageError("Incomplete list pages.");
        for (let index = 1; index <= Math.ceil(total / ps); index++) {
            if (index === pi)
                continue;
            if (!await read(loadPage(index, ps)))
                return changed.length ? { changed } : undefined;
            if (!scanAll && baseline?.size === 0)
                return { rows };
        }
        if (rows.size !== total)
            throw new IncompleteListPageError("Incomplete list pages.");
    }
    if (baseline) {
        for (const [key, row] of baseline)
            if (!rows.has(key))
                changed.push(row);
    }
    return changed.length ? { changed } : { rows };
}
/** One selection per applied query. ST only reports the checked rows on the displayed page. */
class GeexListSelection {
    loadPage;
    key;
    onChanged;
    rows = signal([], ...(ngDevMode ? [{ debugName: "rows" }] : []));
    busy = signal(false, ...(ngDevMode ? [{ debugName: "busy" }] : []));
    removed = signal(0, ...(ngDevMode ? [{ debugName: "removed" }] : []));
    get removedCount() { return this.removed(); }
    ids = computed(() => new Set(this.rows().map(this.key)), ...(ngDevMode ? [{ debugName: "ids" }] : []));
    visible = signal(new Set(), ...(ngDevMode ? [{ debugName: "visible" }] : []));
    checkboxEvents = new WeakSet();
    acrossPages = computed(() => this.rows().some(row => !this.visible().has(this.key(row))), ...(ngDevMode ? [{ debugName: "acrossPages" }] : []));
    scope;
    rejected = new Map();
    /** Compare server fields only. ST may add local checkbox state to a displayed row. */
    static matches(row, latest) {
        if (!latest)
            return false;
        if ("revision" in row || "revision" in latest)
            return "revision" in row && typeof row.revision === "string" && "revision" in latest && row.revision === latest.revision;
        return Object.entries(latest).every(([field, value]) => isEqual(Reflect.get(row, field), value));
    }
    /** Rejected versions follow the selection across page and sort changes. */
    reject(rows) {
        for (const { id, revision } of rows) {
            if (id && typeof revision === "string")
                this.rejected.set(id, revision);
        }
    }
    isRejected(rows) {
        return rows.some(row => this.isRejectedVersion(row));
    }
    isRejectedVersion({ id, revision }) {
        return !!id && typeof revision === "string" && this.rejected.get(id) === revision;
    }
    revision = 0;
    constructor(loadPage, key = row => row.id ?? row, onChanged) {
        this.loadPage = loadPage;
        this.key = key;
        this.onChanged = onChanged;
    }
    summary(labels, targets) {
        const across = targets ? targets.some(({ id }) => !this.visible().has(id)) : this.acrossPages();
        return (across ? labels.crossSelection : labels.selection).replace("{count}", String(targets?.length ?? this.ids().size));
    }
    apply(params) {
        const scope = listFilters(params);
        if (!isEqual(this.scope, scope))
            this.clear();
        else
            this.cancel();
        this.scope = scope;
    }
    show(page) {
        this.visible.set(new Set(page.map(this.key)));
    }
    /** A refresh can replace a row on another page without changing totalCount. */
    async refreshPage(page, total, pi, ps, loadSelected) {
        this.removed.set(0);
        this.show(page);
        const count = this.rows().length;
        const rejected = this.isRejected(this.rows());
        if (count && (this.visible().size !== page.length || page.length > total)) {
            this.clear();
            throw new IncompleteListPageError("Inconsistent list page.");
        }
        if (page.length === total || !this.acrossPages() || !ps) {
            this.updateRows(page, total);
        }
        else {
            const pending = this.collect(page, total, ps, pi, loadSelected);
            const revision = this.revision;
            await pending;
            if (revision !== this.revision)
                return 0;
        }
        const removed = Math.max(0, count - this.rows().length);
        this.removed.set(removed);
        if (!rejected && this.isRejected(this.rows()))
            await this.onChanged?.();
        return removed;
    }
    /** Refresh selected values without treating a local array as the displayed ST page. */
    reconcile(data, total = data.length) {
        this.updateRows(data, total, true);
    }
    updateRows(data, total = data.length, reviewed = false) {
        this.rows.update(rows => {
            if (!rows.length)
                return rows;
            // ST reports the visible page again after checks change. Only new data should trigger reconciliation.
            const visible = untracked(this.visible);
            const current = new Map(data.map(row => [this.key(row), row]));
            const complete = current.size === total;
            return rows
                .filter(row => !complete || current.has(this.key(row)))
                .map(row => {
                const key = this.key(row);
                // Only an explicit review can replace the version supplied to a batch command.
                const latest = current.get(key);
                if (!reviewed && latest && "revision" in row && !GeexListSelection.matches(row, latest))
                    this.reject([row]);
                if (this.isRejectedVersion(row) || (!visible.has(key) && "revision" in row))
                    return row;
                return latest ?? row;
            });
        });
    }
    /** Layout and page may receive the same ST event. Only the layout knows the visible slice for local paging. */
    checkEvent(page, event) {
        if (this.checkboxEvents.has(event))
            return;
        this.checkboxEvents.add(event);
        this.check(page, event.checkbox ?? []);
    }
    check(page, checked) {
        if (this.busy())
            return;
        this.cancel();
        const ids = new Set(page.map(this.key));
        this.visible.set(ids);
        this.rows.update(rows => {
            const otherPages = rows.filter(row => !ids.has(this.key(row)));
            if (!this.rejected.size)
                return [...otherPages, ...checked];
            // ST reports every checked row, including unchanged checks when another row is toggled.
            const rejected = new Map(rows.filter(row => this.isRejectedVersion(row)).map(row => [this.key(row), row]));
            return [...otherPages, ...checked.map(row => rejected.get(this.key(row)) ?? row)];
        });
    }
    clear() {
        this.cancel();
        this.rejected.clear();
        this.rows.set([]);
    }
    cancel() {
        this.revision++;
        this.busy.set(false);
        this.removed.set(0);
    }
    /** Commit only a complete, unique result. Never expose partially loaded IDs to a batch command. */
    selectAll(data, total, ps) {
        if (this.busy())
            return Promise.resolve();
        this.removed.set(0);
        return this.collect(data, total, ps);
    }
    async collect(data, total, ps, loadedPage, loadSelected) {
        const revision = ++this.revision;
        this.busy.set(true);
        try {
            const reviewed = loadedPage == null ? [...data, ...this.rows()] : undefined;
            const result = await readSelection(this, data, total, ps, {
                pi: loadedPage, loadPage: this.loadPage, loadSelected, current: () => revision === this.revision,
                reviewed: reviewed && (() => reviewed),
            });
            if (!result || revision !== this.revision)
                return;
            if (result.changed) {
                this.reject(result.changed);
                if (!this.onChanged)
                    throw new IncompleteListPageError("Reviewed rows changed.");
                await this.onChanged();
                return;
            }
            if (loadedPage != null)
                this.updateRows([...result.rows.values()]);
            else
                this.rows.set([...result.rows.values()]);
        }
        catch (error) {
            if (revision !== this.revision)
                return;
            if (loadedPage != null)
                this.clear();
            throw error;
        }
        finally {
            if (revision === this.revision)
                this.busy.set(false);
        }
    }
}

/** Each URL array element supplies exactly one GraphQL sort key. Old object links retain their stored order. */
function orderedSort(input) {
    const values = new Map();
    for (const part of Array.isArray(input) ? input : [input]) {
        if (!part || typeof part !== "object")
            continue;
        for (const [key, value] of Object.entries(part)) {
            if (key && (value === "ascend" || value === "descend"))
                values.set(key, value);
        }
    }
    return Array.from(values, ([key, value]) => ({ [key]: value }));
}
class ListPageParams {
    pi;
    ps;
    sort;
}
class RoutedListComponent extends RoutedComponent {
    data = signal([], ...(ngDevMode ? [{ debugName: "data" }] : []));
    total = signal(0, ...(ngDevMode ? [{ debugName: "total" }] : []));
    selection = new GeexListSelection((pi, ps) => this.loadPage({ ...this.params(), pi, ps }), undefined, () => this.rejectPage(this.data()));
    selectedData = computed(() => this.loading() || this.selection.busy() ? [] : this.selection.rows(), ...(ngDevMode ? [{ debugName: "selectedData" }] : []));
    allSelected = computed(() => {
        const selected = new Set(this.selectedData().map(row => row.id ?? row));
        return this.data().length > 0 && this.data().every(row => selected.has(row.id ?? row));
    }, ...(ngDevMode ? [{ debugName: "allSelected" }] : []));
    constructor() {
        super();
        const policy = inject(GeexTabPolicy);
        inject(ListInvalidation).saved.pipe(takeUntilDestroyed()).subscribe(key => {
            if (!this.loadedUrl || policy.key(this.loadedUrl, this.route.snapshot) !== key)
                return;
            this.selection.clear();
            this.loadedUrl = undefined;
            void this.handleRouteReload();
        });
    }
    pageConflict = new GeexEditConflict();
    changeBusy() {
        return super.changeBusy() || this.selection.busy() || this.pageConflict.refreshing();
    }
    async checkDataChange(current = () => true) {
        const params = this.params();
        const sourceUrl = this.loadedUrl;
        const rows = this.data();
        if (this.routeLoadFailed() || !params || this.pageConflict.has(rows))
            return;
        const valid = () => current() && params === this.params() && rows === this.data() &&
            !this.pageConflict.has(rows) && !this.loading() && !this.mutation.pending() && !this.selection.busy();
        const page = requireListPage(await this.loadPage(params));
        if (!valid())
            return;
        if (!this.selection.rows().length)
            return this.applyPage(params, page, sourceUrl, true);
        // A known conflict must not stop the scan before it reaches later selections.
        const reviewed = computed(() => {
            const checked = this.selection.rows();
            return this.selection.isRejected(checked) ? checked.filter(row => !this.selection.isRejected([row])) : checked;
        }, ...(ngDevMode ? [{ debugName: "reviewed" }] : []));
        if (!reviewed().length)
            return;
        const result = await readSelection(this.selection, page.items, page.totalCount, Math.max(1, params.ps ?? 10), {
            reviewed, pi: params.pi ?? 1, loadPage: (pi, ps) => this.loadPage({ ...params, pi, ps }),
            loadSelected: this.selectedPageLoader(params), current: valid,
        });
        if (!valid() || !result)
            return;
        const rejected = this.selection.isRejected(this.selection.rows());
        if (result.changed) {
            // The scan stops at the first change, so the whole reviewed batch needs confirmation.
            this.selection.reject(reviewed());
            if (!rejected)
                await this.rejectPage(rows);
            return;
        }
        if (!rejected)
            await this.applyPage(params, page, sourceUrl, true);
    }
    /** Recover the rejected snapshot directly. A navigation result cannot confirm that a guarded list was read. */
    rejectPage(rows) {
        const params = this.params();
        const sourceUrl = this.loadedUrl;
        return this.pageConflict.reject(rows, {
            current: () => rows === this.data() && params === this.params() && sourceUrl === this.loadedUrl,
            confirm: () => this.mutation.confirmRefresh(this.I18N.Geex.mutation.selectionChanged),
            read: async () => requireListPage(await this.loadPage(params)),
            apply: page => {
                this.selection.clear();
                return this.applyPage(params, page, sourceUrl);
            },
        });
    }
    selectedPageLoader(params) {
        const selected = this.loadSelectedPage?.bind(this);
        return selected && ((ids) => selected({ ...params, pi: 1, ps: ids.length }, ids));
    }
    async resolve(route) {
        const params = await super.resolve(route);
        if (params.sort != null) {
            const sort = orderedSort(params.sort);
            params.sort = sort.length ? sort : this.defaultParams.sort;
        }
        return params;
    }
    sortDirection(key) {
        return this.params().sort?.find(order => Object.hasOwn(order, key))?.[key];
    }
    /** Keep the unique tie-breaker in the offset query, separate from the user's sort in the URL. */
    pageSort(sort, fallback = []) {
        const fields = sort?.length ? sort : fallback;
        return fields.some(field => Object.hasOwn(field, "id")) ? fields : [...fields, { id: "descend" }];
    }
    syncParamsForm(params) {
        const current = this.params();
        if (current === this.defaultParams || !isEqual(listFilters(current), listFilters(params))) {
            // Picker controls can mutate their arrays. Keep the applied route snapshot independent.
            super.syncParamsForm(cloneDeep(params));
            return;
        }
        const { pi, ps, sort } = params;
        this.paramsForm.patchValue({ pi, ps, sort: cloneDeep(sort) }, { emitEvent: false });
    }
    beforeOnRouted(params) {
        this.selection.apply(params);
    }
    onRouteLoadFailed() {
        this.selection.clear();
        this.total.set(0);
        this.data.set([]);
    }
    async onRouted(params) {
        const sourceUrl = this.loadedUrl;
        let page;
        try {
            page = requireListPage(await this.loadPage(params));
        }
        catch (error) {
            if (params !== this.params() || sourceUrl !== this.loadedUrl)
                return;
            // handleRouteReload owns cleanup while loading. Direct callers have no outer error handler.
            if (!this.loading())
                this.onRouteLoadFailed();
            if (error instanceof IncompleteListPageError)
                this.msgSrv.error(this.I18N.Geex.listPageFailed);
            throw error;
        }
        await this.applyPage(params, page, sourceUrl);
    }
    async applyPage(params, page, sourceUrl, notification = false) {
        if (params !== this.params() || sourceUrl !== this.loadedUrl)
            return;
        const { pi = 1, ps } = params;
        if (ps && ps > 0) {
            const lastPage = Math.max(1, Math.ceil(page.totalCount / ps));
            if (pi > lastPage) {
                if (sourceUrl !== this.router.url) {
                    // Retry on reactivation. Navigating from a cached list would steal focus from the active tab.
                    this.loadedUrl = undefined;
                    return;
                }
                await this.navigateWithParams({ ...params, pi: lastPage });
                return;
            }
        }
        if (notification) {
            if (page.totalCount === this.total() && isEqual(this.data(), page.items))
                return;
            if (this.selection.rows().length) {
                // The notification already checked every selected version, including off-page rows.
                const items = this.displayPage(page);
                this.selection.show(items);
                this.selection.reconcile(items, page.totalCount);
                return;
            }
        }
        await this.setPage(params, page);
    }
    displayPage(page) {
        const items = (page.items ?? []).filter((item) => item != null);
        this.total.set(page.totalCount ?? items.length);
        this.data.set(items);
        return items;
    }
    async setPage(params, page) {
        if (params !== this.params())
            return;
        this.selection.apply(params);
        const items = this.displayPage(page);
        try {
            const removed = await this.selection.refreshPage(items, this.total(), params.pi ?? 1, params.ps ?? 0, this.selectedPageLoader(params));
            if (removed && params === this.params())
                this.msgSrv.warning(this.I18N.Geex.selectionRemoved.replace("{count}", String(removed)));
        }
        catch {
            if (params === this.params())
                this.msgSrv.error(this.I18N.Geex.pickFailed);
        }
    }
    /** Date-only pickers describe whole local days, including days that cross a clock change. */
    dateRangeFilter([start, end]) {
        return {
            ...(start && { gte: startOfDay(start) }),
            ...(end && { lt: addDays(startOfDay(end), 1) }),
        };
    }
    reset() {
        this.paramsForm.reset({ ...cloneDeep(this.defaultParams), ps: this.params().ps }, { emitEvent: false });
        this.search();
    }
    search() {
        void this.navigateWithParams({ ...this.paramsForm.value, pi: 1 });
    }
    refresh() {
        return this.navigateWithParams(this.params());
    }
    onAllChecked(value) {
        this.selection.check(this.data(), value ? this.data() : []);
    }
    onItemChecked(data, checked) {
        this.selection.check([data], checked ? [data] : []);
        this.selection.show(this.data());
    }
    async tableChange(args) {
        if (args.type == "loaded") {
            return;
        }
        if (args.type == "checkbox") {
            this.onTableCheckbox(args);
            return;
        }
        if (args.type == "pi" || args.type == "ps") {
            this.onTablePage(args);
            return;
        }
        if (args.sort?.column?.index) {
            this.onTableSort(args);
        }
    }
    onTableCheckbox(args) {
        this.selection.checkEvent(this.data(), args);
    }
    onTablePage(args) {
        const params = this.params();
        if (args.pi !== params.pi || args.ps !== params.ps) {
            void this.navigateWithParams({ ...params, pi: args.type === "ps" ? 1 : args.pi, ps: args.ps });
        }
    }
    onTableSort(args) {
        const map = args.sort?.map ?? {};
        const current = orderedSort(map["sort"] == null ? map : map["sort"].split("-").map(pair => {
            const [key, value] = pair.split(".");
            return { [key]: value };
        }));
        // Rebuilding ST headers resets their click order. Keep unchanged keys in the order used by the last query.
        const column = args.sort?.column;
        const key = (typeof column?.sort === "object" && column.sort?.key) ||
            (Array.isArray(column?.index) ? column.index.join(".") : column?.index);
        const pending = new Map(current.flatMap(entry => Object.entries(entry)));
        const sort = [];
        for (const previous of orderedSort(this.params().sort)) {
            const name = Object.keys(previous)[0];
            if (name !== key && pending.get(name) === previous[name]) {
                sort.push(previous);
                pending.delete(name);
            }
        }
        for (const [name, value] of pending)
            sort.push({ [name]: value });
        void this.navigateWithParams({ ...this.params(), pi: 1, sort: sort.length ? sort : this.defaultParams.sort });
    }
    /** Freeze only reviewed IDs and versions. The caller owns the operation, its input and its success check. */
    async reviewedOperation(rows, write, options = {}) {
        if (this.routeLoadFailed() || this.loading() || this.selection.busy() || this.mutation.pending())
            return false;
        const page = this.data();
        if (this.pageConflict.has(page))
            return this.pageConflict.retry(page);
        const labels = this.I18N.Geex.mutation;
        if (!rows.length) {
            this.msgSrv.warning(labels.selectOne);
            return false;
        }
        const versions = new Map();
        for (const { id, revision } of rows) {
            if (!id?.trim() || typeof revision !== "string" || (versions.has(id) && versions.get(id) !== revision)) {
                this.msgSrv.warning(this.I18N.Geex.listPageFailed);
                return false;
            }
            versions.set(id, revision);
        }
        const targets = Array.from(versions, ([id, revision]) => ({ id, revision }));
        if (this.selection.isRejected(targets))
            return this.rejectPage(page);
        let rejected = false;
        const submit = async () => {
            if (page !== this.data() || this.routeLoadFailed() || this.loading() || this.selection.busy() || this.mutation.pending())
                return false;
            const saved = await write(targets);
            rejected = !saved && this.mutation.conflicted;
            return saved;
        };
        let title = options.title;
        if (title && (targets.length > 1 || !page.some(row => row.id === targets[0].id))) {
            title += " (" + this.selection.summary(this.I18N.Geex, targets) + ")";
        }
        const saved = title ? await this.mutation.confirmAction(title, submit) : await submit();
        if (rejected) {
            this.selection.reject(targets);
            return this.rejectPage(page);
        }
        if (!saved)
            return false;
        this.msgSrv.success(options.success ?? labels.success);
        if (page === this.data()) {
            this.selection.clear();
            await this.refresh();
        }
        return true;
    }
    async batchOperation(document, confirmed, options) {
        if (this.routeLoadFailed() || this.loading() || this.selection.busy())
            return false;
        const rows = options.rows ?? this.selectedData();
        const { title } = options;
        const ok = await this.mutation.confirmBatch(rows, document, confirmed, options.rows ? title : title + " (" + this.selection.summary(this.I18N.Geex) + ")");
        if (!ok)
            return false;
        this.selection.clear();
        this.msgSrv.success(this.I18N.Geex.mutation.success);
        await this.refresh();
        return true;
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedListComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "14.0.0", version: "20.3.26", type: RoutedListComponent, isStandalone: true, selector: "ng-component", usesInheritance: true, ngImport: i0, template: "", isInline: true });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedListComponent, decorators: [{
            type: Component,
            args: [{ template: "", standalone: true }]
        }], ctorParameters: () => [] });

const pageTypeIcons = {
    list: "unordered-list",
    create: "plus",
    detail: "file-text",
    edit: "edit",
};
// A detached tab retains its own snapshot. Closing it also releases its page type.
const types = new WeakMap();
function tabPageType(route) {
    let type = types.get(route);
    if (!type) {
        type = signal(undefined);
        types.set(route, type);
    }
    return type;
}

class GeexPageLayout {
    title = input.required(...(ngDevMode ? [{ debugName: "title" }] : []));
    parentUrl = input(...(ngDevMode ? [undefined, { debugName: "parentUrl" }] : []));
    headerTags = contentChild("headerTags", ...(ngDevMode ? [{ debugName: "headerTags" }] : []));
    headerAction = contentChild("headerAction", ...(ngDevMode ? [{ debugName: "headerAction" }] : []));
    headerInfo = contentChild("headerInfo", ...(ngDevMode ? [{ debugName: "headerInfo" }] : []));
    headerTab = contentChild("headerTab", ...(ngDevMode ? [{ debugName: "headerTab" }] : []));
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexPageLayout, deps: [], target: i0.ɵɵFactoryTarget.Directive });
    static ɵdir = i0.ɵɵngDeclareDirective({ minVersion: "17.2.0", version: "20.3.26", type: GeexPageLayout, isStandalone: true, inputs: { title: { classPropertyName: "title", publicName: "title", isSignal: true, isRequired: true, transformFunction: null }, parentUrl: { classPropertyName: "parentUrl", publicName: "parentUrl", isSignal: true, isRequired: false, transformFunction: null } }, queries: [{ propertyName: "headerTags", first: true, predicate: ["headerTags"], descendants: true, isSignal: true }, { propertyName: "headerAction", first: true, predicate: ["headerAction"], descendants: true, isSignal: true }, { propertyName: "headerInfo", first: true, predicate: ["headerInfo"], descendants: true, isSignal: true }, { propertyName: "headerTab", first: true, predicate: ["headerTab"], descendants: true, isSignal: true }], ngImport: i0 });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexPageLayout, decorators: [{
            type: Directive
        }], propDecorators: { title: [{ type: i0.Input, args: [{ isSignal: true, alias: "title", required: true }] }], parentUrl: [{ type: i0.Input, args: [{ isSignal: true, alias: "parentUrl", required: false }] }], headerTags: [{ type: i0.ContentChild, args: ["headerTags", { isSignal: true }] }], headerAction: [{ type: i0.ContentChild, args: ["headerAction", { isSignal: true }] }], headerInfo: [{ type: i0.ContentChild, args: ["headerInfo", { isSignal: true }] }], headerTab: [{ type: i0.ContentChild, args: ["headerTab", { isSignal: true }] }] } });
class GeexPageHeaderComponent {
    title = input.required(...(ngDevMode ? [{ debugName: "title" }] : []));
    pageType = input(...(ngDevMode ? [undefined, { debugName: "pageType" }] : []));
    parentUrl = input(...(ngDevMode ? [undefined, { debugName: "parentUrl" }] : []));
    recordName = input(...(ngDevMode ? [undefined, { debugName: "recordName" }] : []));
    recordUrl = input(...(ngDevMode ? [undefined, { debugName: "recordUrl" }] : []));
    tags = input(...(ngDevMode ? [undefined, { debugName: "tags" }] : []));
    action = input(...(ngDevMode ? [undefined, { debugName: "action" }] : []));
    info = input(...(ngDevMode ? [undefined, { debugName: "info" }] : []));
    tab = input(...(ngDevMode ? [undefined, { debugName: "tab" }] : []));
    showBack = input(false, ...(ngDevMode ? [{ debugName: "showBack" }] : []));
    backDisabled = input(false, ...(ngDevMode ? [{ debugName: "backDisabled" }] : []));
    backText = input(...(ngDevMode ? [undefined, { debugName: "backText" }] : []));
    back = output();
    displayTitle = computed(() => this.recordName() || this.title(), ...(ngDevMode ? [{ debugName: "displayTitle" }] : []));
    i18n = inject(ALAIN_I18N_TOKEN);
    labels = inject(GEEX_I18N);
    menus = inject(MenuService);
    router = inject(Router);
    route = inject(ActivatedRoute);
    titles = inject(TitleService);
    tabs = inject(ReuseTabService, { optional: true });
    path = "/" + this.route.snapshot.pathFromRoot.flatMap(route => route.url.map(segment => segment.path)).join("/");
    menuChanges = toSignal(this.menus.change);
    ancestors = computed(() => {
        this.menuChanges();
        const parent = this.parentUrl();
        return this.menus.getPathByUrl(parent || this.path, true)
            .filter(item => !item.hideInBreadcrumb && (item.i18n || item.text) && (!item.link || geexTabPath(item.link) !== this.path));
    }, ...(ngDevMode ? [{ debugName: "ancestors" }] : []));
    constructor() {
        effect(() => {
            const title = this.displayTitle();
            // A slow response from a detached page must not rename the active tab.
            this.router.navigationReload();
            if (!isRouteActive(this.router, this.route))
                return;
            if (this.tabs)
                tabPageType(this.route.snapshot).set(this.pageType());
            if (!title)
                return;
            this.titles.setTitle(title);
            if (this.tabs)
                this.tabs.title = title;
        });
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexPageHeaderComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: GeexPageHeaderComponent, isStandalone: true, selector: "geex-page-header", inputs: { title: { classPropertyName: "title", publicName: "title", isSignal: true, isRequired: true, transformFunction: null }, pageType: { classPropertyName: "pageType", publicName: "pageType", isSignal: true, isRequired: false, transformFunction: null }, parentUrl: { classPropertyName: "parentUrl", publicName: "parentUrl", isSignal: true, isRequired: false, transformFunction: null }, recordName: { classPropertyName: "recordName", publicName: "recordName", isSignal: true, isRequired: false, transformFunction: null }, recordUrl: { classPropertyName: "recordUrl", publicName: "recordUrl", isSignal: true, isRequired: false, transformFunction: null }, tags: { classPropertyName: "tags", publicName: "tags", isSignal: true, isRequired: false, transformFunction: null }, action: { classPropertyName: "action", publicName: "action", isSignal: true, isRequired: false, transformFunction: null }, info: { classPropertyName: "info", publicName: "info", isSignal: true, isRequired: false, transformFunction: null }, tab: { classPropertyName: "tab", publicName: "tab", isSignal: true, isRequired: false, transformFunction: null }, showBack: { classPropertyName: "showBack", publicName: "showBack", isSignal: true, isRequired: false, transformFunction: null }, backDisabled: { classPropertyName: "backDisabled", publicName: "backDisabled", isSignal: true, isRequired: false, transformFunction: null }, backText: { classPropertyName: "backText", publicName: "backText", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { back: "back" }, ngImport: i0, template: `
    <page-header class="geex-header" [title]="heading" [action]="action() || showBack() ? actions : null"
      [tab]="tab() ? tabs : null" [autoBreadcrumb]="false" [autoTitle]="false" [syncTitle]="false">
      @if (info()) {
        <div class="geex-page-info" data-geex-region="页头.信息栏"><ng-container [ngTemplateOutlet]="info()" /></div>
      }
      <ng-content />
    </page-header>
    <ng-template #heading>
      <span class="geex-page-heading" data-geex-region="页头.标题栏">
        @if (ancestors().length || recordName()) {
          <nz-breadcrumb data-geex-region="页头.面包屑" [nzSeparator]="separator">
            @for (item of ancestors(); track $index) {
              <nz-breadcrumb-item>
                @if (item.link) {
                  <a [routerLink]="item.link">{{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}</a>
                } @else {
                  {{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}
                }
              </nz-breadcrumb-item>
            }
            @if (recordName()) {
              <nz-breadcrumb-item>{{ title() }}</nz-breadcrumb-item>
            }
          </nz-breadcrumb>
          <ng-container [ngTemplateOutlet]="separator" />
        }
        <span class="geex-page-title" data-geex-region="页头.标题栏.标题文本" [title]="displayTitle()">
          @if (recordName() && recordUrl(); as url) {
            <a [routerLink]="url">{{ displayTitle() }}</a>
          } @else {
            {{ displayTitle() }}
          }
        </span>
        @if (tags()) {
          <span data-geex-region="页头.标题栏.标签文本"><ng-container [ngTemplateOutlet]="tags()" /></span>
        }
      </span>
    </ng-template>
    <ng-template #separator><i nz-icon nzType="right" class="geex-path-separator"></i></ng-template>
    <ng-template #actions>
      <div class="geex-page-actions" data-geex-region="页头.标题栏.交互区域">
        <ng-container [ngTemplateOutlet]="action()" />
        @if (showBack()) {
          <button type="button" nz-button nzType="text" data-geex-region="页头.返回按钮" [disabled]="backDisabled()" (click)="back.emit()">
            <i nz-icon nzType="arrow-left"></i>{{ backText() || labels.Geex.back }}
          </button>
        }
      </div>
    </ng-template>
    <ng-template #tabs><div class="geex-page-tabs" data-geex-region="页头.Tab栏"><ng-container [ngTemplateOutlet]="tab()" /></div></ng-template>
  `, isInline: true, styles: ["geex-page-header{--bleed: var(--geex-header-bleed, 0px);display:block;margin:0 calc(-1 * var(--bleed)) var(--geex-panel-gap, 12px);border-bottom:1px solid var(--geex-line, #dfe5f1);background:#fff}geex-page-header .geex-header .page-header{margin:0;padding:var(--geex-header-padding, 8px) calc(var(--bleed) + var(--geex-card-inset, 16px) + 1px);border:0}geex-page-header .page-header__desc{margin:0}@media(min-width:961px)and (min-height:600px){geex-page-header{position:sticky;top:var(--geex-sticky-top, auto);z-index:5}@supports (animation-timeline: scroll(root)){@media(prefers-reduced-motion:no-preference){.alain-default__fixed geex-page-header{animation:geex-header-shadow linear both;animation-timeline:scroll(root);animation-range:0px 12px}}}}@keyframes geex-header-shadow{0%{box-shadow:none}to{box-shadow:0 3px 7px #1929570e,0 1px 1px #19295705}}geex-page-header .geex-header .page-header:has(.geex-page-tabs){padding-bottom:0}geex-page-header .page-header__main,geex-page-header .page-header__title,geex-page-header .page-header__desc{min-width:0}geex-page-header .page-header__row{display:flex;align-items:center;flex-wrap:wrap;gap:8px 12px}geex-page-header .page-header__title{flex:1 1 260px;margin:0;font-size:18px;line-height:28px}geex-page-header .page-header__action{flex:0 1 auto;margin:0 0 0 auto;min-width:0}geex-page-header .page-header__action .ant-btn{margin-bottom:0}geex-page-header .geex-page-heading,geex-page-header .geex-page-actions,geex-page-header .geex-page-info{display:flex;align-items:center;gap:6px 8px}geex-page-header .geex-page-actions{flex-wrap:wrap;justify-content:flex-end}geex-page-header .geex-page-actions .ant-btn-text:last-child{padding-inline-end:0}geex-page-header .geex-page-info{color:#475670;margin-top:var(--geex-header-gap, 6px);flex-wrap:wrap;column-gap:28px}geex-page-header .geex-page-info>span+span{position:relative}geex-page-header .geex-page-info>span+span:before{content:\"\";position:absolute;inset-inline-start:-14px;top:calc(50% - 5.5px);height:11px;border-inline-start:1px solid #d8dfed}geex-page-header .geex-page-heading .ant-breadcrumb{margin:0;font-size:12px;font-weight:400;color:var(--geex-secondary, inherit)}geex-page-header .ant-breadcrumb-link,geex-page-header .ant-breadcrumb-link a:not(:hover,:focus){color:var(--geex-secondary, inherit)}geex-page-header .geex-page-heading .ant-breadcrumb ol{flex-wrap:nowrap;white-space:nowrap}geex-page-header .geex-page-title a:not(:hover):not(:focus){color:inherit}geex-page-header .geex-path-separator{color:#8c9bb4;opacity:.85;font-size:10px}geex-page-header .geex-page-title{max-width:100%;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:3em;font-weight:600}geex-page-header .geex-page-tabs{margin:4px 0 0}geex-page-header .geex-page-tabs .ant-tabs{margin:0}geex-page-header .geex-page-tabs .ant-tabs-nav{margin:0 0 -1px}geex-page-header .geex-page-tabs .ant-tabs-nav .ant-tabs-tab{padding:5px 0 6px;line-height:20px;font-size:12px}geex-page-header .geex-page-tabs .ant-tabs-tab+.ant-tabs-tab{margin-inline-start:22px}geex-page-header .geex-page-tabs .ant-tabs-ink-bar{height:3px;border-radius:3px 3px 0 0}geex-page-header .geex-page-tabs .ant-tabs-tab-active .ant-tabs-tab-btn{font-weight:600;text-shadow:none;color:var(--geex-link, inherit)}geex-page-header .geex-page-tabs .ant-tabs-nav:before{border:0}geex-page-header .geex-page-tabs .ant-tabs-tab-btn{padding:0;line-height:inherit}geex-page-header .geex-page-tabs .ant-tabs-content-holder{display:none}geex-page-header .geex-page-filters:not(:empty){margin-top:var(--geex-header-gap, 6px)}geex-page-header .geex-page-filters .ant-form-inline{gap:8px 12px;align-items:center}geex-page-header .geex-page-filters .ant-form-inline .ant-form-item{margin:0}geex-page-header .geex-page-filters .ant-form-item-control-input{min-height:28px}geex-page-header .geex-page-filters .ant-form-item-label>label{height:28px}geex-page-header .geex-page-filters .ant-form-item-control{align-self:center}@media(max-width:640px){geex-page-header .geex-page-heading{flex-wrap:wrap}geex-page-header .geex-header .page-header__title{flex-basis:180px}geex-page-header .geex-page-filters .ant-form-item{min-width:0;max-width:100%}geex-page-header .geex-page-heading .ant-breadcrumb{max-width:calc(100% - 20px);overflow:auto}}\n"], dependencies: [{ kind: "directive", type: NgTemplateOutlet, selector: "[ngTemplateOutlet]", inputs: ["ngTemplateOutletContext", "ngTemplateOutlet", "ngTemplateOutletInjector"] }, { kind: "ngmodule", type: PageHeaderModule }, { kind: "component", type: i1.PageHeaderComponent, selector: "page-header", inputs: ["title", "titleSub", "loading", "wide", "home", "homeLink", "homeI18n", "autoBreadcrumb", "autoTitle", "syncTitle", "fixed", "fixedOffsetTop", "breadcrumb", "recursiveBreadcrumb", "logo", "action", "content", "extra", "tab"], exportAs: ["pageHeader"] }, { kind: "directive", type: RouterLink, selector: "[routerLink]", inputs: ["target", "queryParams", "fragment", "queryParamsHandling", "state", "info", "relativeTo", "preserveFragment", "skipLocationChange", "replaceUrl", "routerLink"] }, { kind: "ngmodule", type: NzBreadCrumbModule }, { kind: "component", type: i2.NzBreadCrumbComponent, selector: "nz-breadcrumb", inputs: ["nzAutoGenerate", "nzSeparator", "nzRouteLabel", "nzRouteLabelFn", "nzRouteFn"], exportAs: ["nzBreadcrumb"] }, { kind: "component", type: i2.NzBreadCrumbItemComponent, selector: "nz-breadcrumb-item", inputs: ["nzOverlay"], exportAs: ["nzBreadcrumbItem"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "ngmodule", type: NzIconModule }, { kind: "directive", type: i6.NzIconDirective, selector: "nz-icon,[nz-icon]", inputs: ["nzSpin", "nzRotate", "nzType", "nzTheme", "nzTwotoneColor", "nzIconfont"], exportAs: ["nzIcon"] }], encapsulation: i0.ViewEncapsulation.None });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexPageHeaderComponent, decorators: [{
            type: Component,
            args: [{ selector: "geex-page-header", standalone: true, imports: [NgTemplateOutlet, PageHeaderModule, RouterLink, NzBreadCrumbModule, NzButtonModule, NzIconModule], encapsulation: ViewEncapsulation.None, template: `
    <page-header class="geex-header" [title]="heading" [action]="action() || showBack() ? actions : null"
      [tab]="tab() ? tabs : null" [autoBreadcrumb]="false" [autoTitle]="false" [syncTitle]="false">
      @if (info()) {
        <div class="geex-page-info" data-geex-region="页头.信息栏"><ng-container [ngTemplateOutlet]="info()" /></div>
      }
      <ng-content />
    </page-header>
    <ng-template #heading>
      <span class="geex-page-heading" data-geex-region="页头.标题栏">
        @if (ancestors().length || recordName()) {
          <nz-breadcrumb data-geex-region="页头.面包屑" [nzSeparator]="separator">
            @for (item of ancestors(); track $index) {
              <nz-breadcrumb-item>
                @if (item.link) {
                  <a [routerLink]="item.link">{{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}</a>
                } @else {
                  {{ item.i18n ? i18n.fanyi(item.i18n) : item.text }}
                }
              </nz-breadcrumb-item>
            }
            @if (recordName()) {
              <nz-breadcrumb-item>{{ title() }}</nz-breadcrumb-item>
            }
          </nz-breadcrumb>
          <ng-container [ngTemplateOutlet]="separator" />
        }
        <span class="geex-page-title" data-geex-region="页头.标题栏.标题文本" [title]="displayTitle()">
          @if (recordName() && recordUrl(); as url) {
            <a [routerLink]="url">{{ displayTitle() }}</a>
          } @else {
            {{ displayTitle() }}
          }
        </span>
        @if (tags()) {
          <span data-geex-region="页头.标题栏.标签文本"><ng-container [ngTemplateOutlet]="tags()" /></span>
        }
      </span>
    </ng-template>
    <ng-template #separator><i nz-icon nzType="right" class="geex-path-separator"></i></ng-template>
    <ng-template #actions>
      <div class="geex-page-actions" data-geex-region="页头.标题栏.交互区域">
        <ng-container [ngTemplateOutlet]="action()" />
        @if (showBack()) {
          <button type="button" nz-button nzType="text" data-geex-region="页头.返回按钮" [disabled]="backDisabled()" (click)="back.emit()">
            <i nz-icon nzType="arrow-left"></i>{{ backText() || labels.Geex.back }}
          </button>
        }
      </div>
    </ng-template>
    <ng-template #tabs><div class="geex-page-tabs" data-geex-region="页头.Tab栏"><ng-container [ngTemplateOutlet]="tab()" /></div></ng-template>
  `, styles: ["geex-page-header{--bleed: var(--geex-header-bleed, 0px);display:block;margin:0 calc(-1 * var(--bleed)) var(--geex-panel-gap, 12px);border-bottom:1px solid var(--geex-line, #dfe5f1);background:#fff}geex-page-header .geex-header .page-header{margin:0;padding:var(--geex-header-padding, 8px) calc(var(--bleed) + var(--geex-card-inset, 16px) + 1px);border:0}geex-page-header .page-header__desc{margin:0}@media(min-width:961px)and (min-height:600px){geex-page-header{position:sticky;top:var(--geex-sticky-top, auto);z-index:5}@supports (animation-timeline: scroll(root)){@media(prefers-reduced-motion:no-preference){.alain-default__fixed geex-page-header{animation:geex-header-shadow linear both;animation-timeline:scroll(root);animation-range:0px 12px}}}}@keyframes geex-header-shadow{0%{box-shadow:none}to{box-shadow:0 3px 7px #1929570e,0 1px 1px #19295705}}geex-page-header .geex-header .page-header:has(.geex-page-tabs){padding-bottom:0}geex-page-header .page-header__main,geex-page-header .page-header__title,geex-page-header .page-header__desc{min-width:0}geex-page-header .page-header__row{display:flex;align-items:center;flex-wrap:wrap;gap:8px 12px}geex-page-header .page-header__title{flex:1 1 260px;margin:0;font-size:18px;line-height:28px}geex-page-header .page-header__action{flex:0 1 auto;margin:0 0 0 auto;min-width:0}geex-page-header .page-header__action .ant-btn{margin-bottom:0}geex-page-header .geex-page-heading,geex-page-header .geex-page-actions,geex-page-header .geex-page-info{display:flex;align-items:center;gap:6px 8px}geex-page-header .geex-page-actions{flex-wrap:wrap;justify-content:flex-end}geex-page-header .geex-page-actions .ant-btn-text:last-child{padding-inline-end:0}geex-page-header .geex-page-info{color:#475670;margin-top:var(--geex-header-gap, 6px);flex-wrap:wrap;column-gap:28px}geex-page-header .geex-page-info>span+span{position:relative}geex-page-header .geex-page-info>span+span:before{content:\"\";position:absolute;inset-inline-start:-14px;top:calc(50% - 5.5px);height:11px;border-inline-start:1px solid #d8dfed}geex-page-header .geex-page-heading .ant-breadcrumb{margin:0;font-size:12px;font-weight:400;color:var(--geex-secondary, inherit)}geex-page-header .ant-breadcrumb-link,geex-page-header .ant-breadcrumb-link a:not(:hover,:focus){color:var(--geex-secondary, inherit)}geex-page-header .geex-page-heading .ant-breadcrumb ol{flex-wrap:nowrap;white-space:nowrap}geex-page-header .geex-page-title a:not(:hover):not(:focus){color:inherit}geex-page-header .geex-path-separator{color:#8c9bb4;opacity:.85;font-size:10px}geex-page-header .geex-page-title{max-width:100%;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:3em;font-weight:600}geex-page-header .geex-page-tabs{margin:4px 0 0}geex-page-header .geex-page-tabs .ant-tabs{margin:0}geex-page-header .geex-page-tabs .ant-tabs-nav{margin:0 0 -1px}geex-page-header .geex-page-tabs .ant-tabs-nav .ant-tabs-tab{padding:5px 0 6px;line-height:20px;font-size:12px}geex-page-header .geex-page-tabs .ant-tabs-tab+.ant-tabs-tab{margin-inline-start:22px}geex-page-header .geex-page-tabs .ant-tabs-ink-bar{height:3px;border-radius:3px 3px 0 0}geex-page-header .geex-page-tabs .ant-tabs-tab-active .ant-tabs-tab-btn{font-weight:600;text-shadow:none;color:var(--geex-link, inherit)}geex-page-header .geex-page-tabs .ant-tabs-nav:before{border:0}geex-page-header .geex-page-tabs .ant-tabs-tab-btn{padding:0;line-height:inherit}geex-page-header .geex-page-tabs .ant-tabs-content-holder{display:none}geex-page-header .geex-page-filters:not(:empty){margin-top:var(--geex-header-gap, 6px)}geex-page-header .geex-page-filters .ant-form-inline{gap:8px 12px;align-items:center}geex-page-header .geex-page-filters .ant-form-inline .ant-form-item{margin:0}geex-page-header .geex-page-filters .ant-form-item-control-input{min-height:28px}geex-page-header .geex-page-filters .ant-form-item-label>label{height:28px}geex-page-header .geex-page-filters .ant-form-item-control{align-self:center}@media(max-width:640px){geex-page-header .geex-page-heading{flex-wrap:wrap}geex-page-header .geex-header .page-header__title{flex-basis:180px}geex-page-header .geex-page-filters .ant-form-item{min-width:0;max-width:100%}geex-page-header .geex-page-heading .ant-breadcrumb{max-width:calc(100% - 20px);overflow:auto}}\n"] }]
        }], ctorParameters: () => [], propDecorators: { title: [{ type: i0.Input, args: [{ isSignal: true, alias: "title", required: true }] }], pageType: [{ type: i0.Input, args: [{ isSignal: true, alias: "pageType", required: false }] }], parentUrl: [{ type: i0.Input, args: [{ isSignal: true, alias: "parentUrl", required: false }] }], recordName: [{ type: i0.Input, args: [{ isSignal: true, alias: "recordName", required: false }] }], recordUrl: [{ type: i0.Input, args: [{ isSignal: true, alias: "recordUrl", required: false }] }], tags: [{ type: i0.Input, args: [{ isSignal: true, alias: "tags", required: false }] }], action: [{ type: i0.Input, args: [{ isSignal: true, alias: "action", required: false }] }], info: [{ type: i0.Input, args: [{ isSignal: true, alias: "info", required: false }] }], tab: [{ type: i0.Input, args: [{ isSignal: true, alias: "tab", required: false }] }], showBack: [{ type: i0.Input, args: [{ isSignal: true, alias: "showBack", required: false }] }], backDisabled: [{ type: i0.Input, args: [{ isSignal: true, alias: "backDisabled", required: false }] }], backText: [{ type: i0.Input, args: [{ isSignal: true, alias: "backText", required: false }] }], back: [{ type: i0.Output, args: ["back"] }] } });

/** Reserve space once on hosts without live resize notifications. */
function observeBlockSize(element, apply) {
    if (typeof ResizeObserver !== "function") {
        apply(element.offsetHeight);
        return () => { };
    }
    const observer = new ResizeObserver(([entry]) => {
        apply(entry.borderBoxSize?.[0]?.blockSize ?? element.offsetHeight);
    });
    observer.observe(element, { box: "border-box" });
    return () => observer.disconnect();
}

class EditPageLayoutComponent extends GeexPageLayout {
    I18N = inject(GEEX_I18N);
    get labels() {
        return this.I18N.Common?.action;
    }
    recordName = input(...(ngDevMode ? [undefined, { debugName: "recordName" }] : []));
    recordUrl = input(...(ngDevMode ? [undefined, { debugName: "recordUrl" }] : []));
    showBack = input(true, ...(ngDevMode ? [{ debugName: "showBack" }] : []));
    loading = input(false, ...(ngDevMode ? [{ debugName: "loading" }] : []));
    form = input.required(...(ngDevMode ? [{ debugName: "form" }] : []));
    saveAction = input.required(...(ngDevMode ? [{ debugName: "saveAction" }] : []));
    // A route guard can run before Angular propagates a parent template's next boolean value.
    busy = input(...(ngDevMode ? [undefined, { debugName: "busy" }] : []));
    conflict = input(...(ngDevMode ? [undefined, { debugName: "conflict" }] : []));
    submitting = signal(false, ...(ngDevMode ? [{ debugName: "submitting" }] : []));
    saving = computed(() => this.submitting() || !!this.busy()?.() || !!this.conflict()?.refreshing(), ...(ngDevMode ? [{ debugName: "saving" }] : []));
    disabled = input(false, ...(ngDevMode ? [{ debugName: "disabled" }] : []));
    disabledHint = input(...(ngDevMode ? [undefined, { debugName: "disabledHint" }] : []));
    showSave = input(true, ...(ngDevMode ? [{ debugName: "showSave" }] : []));
    backText = input(...(ngDevMode ? [undefined, { debugName: "backText" }] : []));
    saveText = input(...(ngDevMode ? [undefined, { debugName: "saveText" }] : []));
    fixedActions = input(true, ...(ngDevMode ? [{ debugName: "fixedActions" }] : []));
    back = output();
    saved = output();
    lifetime = inject(DestroyRef);
    get canSave() {
        return this.showSave() && !this.loading() && !this.disabled() && !this.saving() && this.form().valid;
    }
    async submit() {
        if (this.lifetime.destroyed || this.saving() || this.loading())
            return;
        const form = this.form();
        const conflict = this.conflict();
        if (conflict?.has(form)) {
            await conflict.retry(form);
            return;
        }
        if (!this.canSave)
            return;
        this.submitting.set(true);
        try {
            // A save action may request a preview or confirmation before it reaches mutation.run().
            const review = reviewMutationLayout(this);
            if (review) {
                await review;
                return;
            }
            if (!await this.saveAction()(form) || this.lifetime.destroyed || this.form() !== form)
                return;
            acceptForm(form);
        }
        finally {
            this.submitting.set(false);
        }
        // The route guard must see a pristine form and a completed request before navigation.
        this.saved.emit();
    }
    footer = viewChild("footer", ...(ngDevMode ? [{ debugName: "footer", read: (ElementRef) }] : [{ read: (ElementRef) }]));
    constructor() {
        super();
        const host = inject(ElementRef).nativeElement;
        afterRenderEffect(onCleanup => {
            const footer = this.footer()?.nativeElement;
            if (!footer)
                return;
            // Projected business actions can wrap as the viewport or the record state changes.
            const stop = observeBlockSize(footer, height => {
                host.style.paddingBlockEnd = `${height}px`;
            });
            onCleanup(() => {
                stop();
                host.style.removeProperty("padding-block-end");
            });
        });
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: EditPageLayoutComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: EditPageLayoutComponent, isStandalone: true, selector: "edit-page-layout", inputs: { recordName: { classPropertyName: "recordName", publicName: "recordName", isSignal: true, isRequired: false, transformFunction: null }, recordUrl: { classPropertyName: "recordUrl", publicName: "recordUrl", isSignal: true, isRequired: false, transformFunction: null }, showBack: { classPropertyName: "showBack", publicName: "showBack", isSignal: true, isRequired: false, transformFunction: null }, loading: { classPropertyName: "loading", publicName: "loading", isSignal: true, isRequired: false, transformFunction: null }, form: { classPropertyName: "form", publicName: "form", isSignal: true, isRequired: true, transformFunction: null }, saveAction: { classPropertyName: "saveAction", publicName: "saveAction", isSignal: true, isRequired: true, transformFunction: null }, busy: { classPropertyName: "busy", publicName: "busy", isSignal: true, isRequired: false, transformFunction: null }, conflict: { classPropertyName: "conflict", publicName: "conflict", isSignal: true, isRequired: false, transformFunction: null }, disabled: { classPropertyName: "disabled", publicName: "disabled", isSignal: true, isRequired: false, transformFunction: null }, disabledHint: { classPropertyName: "disabledHint", publicName: "disabledHint", isSignal: true, isRequired: false, transformFunction: null }, showSave: { classPropertyName: "showSave", publicName: "showSave", isSignal: true, isRequired: false, transformFunction: null }, backText: { classPropertyName: "backText", publicName: "backText", isSignal: true, isRequired: false, transformFunction: null }, saveText: { classPropertyName: "saveText", publicName: "saveText", isSignal: true, isRequired: false, transformFunction: null }, fixedActions: { classPropertyName: "fixedActions", publicName: "fixedActions", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { back: "back", saved: "saved" }, viewQueries: [{ propertyName: "footer", first: true, predicate: ["footer"], descendants: true, read: ElementRef, isSignal: true }], usesInheritance: true, ngImport: i0, template: `
    <geex-page-header [attr.inert]="saving() ? '' : null" [title]="title()" [parentUrl]="parentUrl()" [recordName]="recordName()" [recordUrl]="recordUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [pageType]="recordName() === null ? 'create' : 'edit'"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backDisabled]="saving()"
      [backText]="backText() ?? labels?.back" (back)="back.emit()" />
    <nz-card nzSize="small" [nzLoading]="loading()" data-geex-region="页体.主要内容区域">
      <nz-spin [nzSpinning]="saving()">
        <div [attr.inert]="saving() ? '' : null"><ng-content /></div>
      </nz-spin>
      @if (!fixedActions()) {
        <ng-container [ngTemplateOutlet]="actions" />
      }
    </nz-card>
    @if (fixedActions()) {
      <footer-toolbar #footer data-geex-region="页脚.操作栏">
        <ng-container [ngTemplateOutlet]="actions" />
      </footer-toolbar>
    }
    <ng-template #actions>
      <div class="geex-edit-actions" [attr.data-geex-region]="fixedActions() ? null : '页体.操作栏'">
        <div class="geex-edit-extra" [attr.inert]="saving() ? '' : null"><ng-content select="[editActions]" /></div>
        @if (showSave()) {
          <div class="geex-edit-buttons">
            @if (conflict()?.has(form())) {
              <button nz-button type="button" [disabled]="saving() || loading()" (click)="conflict()?.retry(form())">
                <i nz-icon nzType="reload"></i>{{ I18N.Geex.mutation.refreshData }}
              </button>
            }
            <span nz-tooltip [nzTooltipTitle]="disabledHint()">
              <button nz-button type="button" nzType="primary" [disabled]="!canSave"
                      [nzLoading]="saving()" (click)="submit()">
                <i nz-icon nzType="save"></i>{{ saveText() ?? labels?.save ?? I18N.Geex.save }}
              </button>
            </span>
            @if (showBack()) {
              <button nz-button type="button" [disabled]="saving()" (click)="back.emit()">
                <i nz-icon nzType="close"></i>{{ labels?.cancel ?? I18N.Geex.cancel }}
              </button>
            }
          </div>
        }
      </div>
    </ng-template>
  `, isInline: true, styles: ["edit-page-layout{display:block}edit-page-layout .geex-edit-actions,edit-page-layout .geex-edit-extra,edit-page-layout .geex-edit-buttons{display:flex;justify-content:flex-end;align-items:center;gap:8px}edit-page-layout .geex-edit-actions{--divider-spacing: 10px;flex-wrap:wrap;column-gap:calc(2 * var(--divider-spacing));overflow:clip;overflow-clip-margin:4px}edit-page-layout .geex-edit-extra{position:relative;flex-wrap:wrap}edit-page-layout .geex-edit-extra:has(+.geex-edit-buttons):after{content:\"\";position:absolute;inset-inline-end:calc(-1 * var(--divider-spacing));block-size:1em;border-inline-start:1px solid currentColor;opacity:.22;pointer-events:none}edit-page-layout>nz-card .geex-edit-actions{margin-top:12px}edit-page-layout .geex-edit-extra:empty,edit-page-layout .geex-edit-actions:has(>.geex-edit-extra:only-child:empty),edit-page-layout>footer-toolbar:has(.geex-edit-extra:only-child:empty){display:none}edit-page-layout>footer-toolbar.footer-toolbar{align-items:center;height:auto;min-height:48px;padding-inline:var(--geex-edge, 12px);border-top:1px solid var(--geex-line, #e3e8f2);box-shadow:none;padding-block:8px calc(8px + env(safe-area-inset-bottom));line-height:normal}edit-page-layout .footer-toolbar__right{min-width:0}edit-page-layout .geex-edit-buttons .ant-btn{min-width:72px}.footer-toolbar__body .alain-default__content:has(edit-page-layout>footer-toolbar){margin-bottom:0}.alain-default__collapsed .alain-default__content:has(edit-page-layout>footer-toolbar){transform:none}.alain-default__collapsed edit-page-layout .footer-toolbar__left{margin-left:0}\n"], dependencies: [{ kind: "directive", type: NgTemplateOutlet, selector: "[ngTemplateOutlet]", inputs: ["ngTemplateOutletContext", "ngTemplateOutlet", "ngTemplateOutletInjector"] }, { kind: "component", type: GeexPageHeaderComponent, selector: "geex-page-header", inputs: ["title", "pageType", "parentUrl", "recordName", "recordUrl", "tags", "action", "info", "tab", "showBack", "backDisabled", "backText"], outputs: ["back"] }, { kind: "ngmodule", type: FooterToolbarModule }, { kind: "component", type: i1$2.FooterToolbarComponent, selector: "footer-toolbar", inputs: ["errorCollect", "extra"], exportAs: ["footerToolbar"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "directive", type: i3.NzWaveDirective, selector: "[nz-wave],button[nz-button]:not([nzType=\"link\"]):not([nzType=\"text\"])", inputs: ["nzWaveExtraNode"], exportAs: ["nzWave"] }, { kind: "ngmodule", type: NzCardModule }, { kind: "component", type: i5.NzCardComponent, selector: "nz-card", inputs: ["nzBordered", "nzLoading", "nzHoverable", "nzBodyStyle", "nzCover", "nzActions", "nzType", "nzSize", "nzTitle", "nzExtra"], exportAs: ["nzCard"] }, { kind: "ngmodule", type: NzIconModule }, { kind: "directive", type: i6.NzIconDirective, selector: "nz-icon,[nz-icon]", inputs: ["nzSpin", "nzRotate", "nzType", "nzTheme", "nzTwotoneColor", "nzIconfont"], exportAs: ["nzIcon"] }, { kind: "ngmodule", type: NzSpinModule }, { kind: "component", type: i7.NzSpinComponent, selector: "nz-spin", inputs: ["nzIndicator", "nzSize", "nzTip", "nzDelay", "nzSimple", "nzSpinning"], exportAs: ["nzSpin"] }, { kind: "ngmodule", type: NzToolTipModule }, { kind: "directive", type: i8.NzTooltipDirective, selector: "[nz-tooltip]", inputs: ["nzTooltipTitle", "nzTooltipTitleContext", "nz-tooltip", "nzTooltipTrigger", "nzTooltipPlacement", "nzTooltipOrigin", "nzTooltipVisible", "nzTooltipMouseEnterDelay", "nzTooltipMouseLeaveDelay", "nzTooltipOverlayClassName", "nzTooltipOverlayStyle", "nzTooltipArrowPointAtCenter", "cdkConnectedOverlayPush", "nzTooltipColor"], outputs: ["nzTooltipVisibleChange"], exportAs: ["nzTooltip"] }], encapsulation: i0.ViewEncapsulation.None });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: EditPageLayoutComponent, decorators: [{
            type: Component,
            args: [{ selector: "edit-page-layout", standalone: true, imports: [NgTemplateOutlet, GeexPageHeaderComponent, FooterToolbarModule, NzButtonModule, NzCardModule, NzIconModule, NzSpinModule, NzToolTipModule], encapsulation: ViewEncapsulation.None, template: `
    <geex-page-header [attr.inert]="saving() ? '' : null" [title]="title()" [parentUrl]="parentUrl()" [recordName]="recordName()" [recordUrl]="recordUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [pageType]="recordName() === null ? 'create' : 'edit'"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backDisabled]="saving()"
      [backText]="backText() ?? labels?.back" (back)="back.emit()" />
    <nz-card nzSize="small" [nzLoading]="loading()" data-geex-region="页体.主要内容区域">
      <nz-spin [nzSpinning]="saving()">
        <div [attr.inert]="saving() ? '' : null"><ng-content /></div>
      </nz-spin>
      @if (!fixedActions()) {
        <ng-container [ngTemplateOutlet]="actions" />
      }
    </nz-card>
    @if (fixedActions()) {
      <footer-toolbar #footer data-geex-region="页脚.操作栏">
        <ng-container [ngTemplateOutlet]="actions" />
      </footer-toolbar>
    }
    <ng-template #actions>
      <div class="geex-edit-actions" [attr.data-geex-region]="fixedActions() ? null : '页体.操作栏'">
        <div class="geex-edit-extra" [attr.inert]="saving() ? '' : null"><ng-content select="[editActions]" /></div>
        @if (showSave()) {
          <div class="geex-edit-buttons">
            @if (conflict()?.has(form())) {
              <button nz-button type="button" [disabled]="saving() || loading()" (click)="conflict()?.retry(form())">
                <i nz-icon nzType="reload"></i>{{ I18N.Geex.mutation.refreshData }}
              </button>
            }
            <span nz-tooltip [nzTooltipTitle]="disabledHint()">
              <button nz-button type="button" nzType="primary" [disabled]="!canSave"
                      [nzLoading]="saving()" (click)="submit()">
                <i nz-icon nzType="save"></i>{{ saveText() ?? labels?.save ?? I18N.Geex.save }}
              </button>
            </span>
            @if (showBack()) {
              <button nz-button type="button" [disabled]="saving()" (click)="back.emit()">
                <i nz-icon nzType="close"></i>{{ labels?.cancel ?? I18N.Geex.cancel }}
              </button>
            }
          </div>
        }
      </div>
    </ng-template>
  `, styles: ["edit-page-layout{display:block}edit-page-layout .geex-edit-actions,edit-page-layout .geex-edit-extra,edit-page-layout .geex-edit-buttons{display:flex;justify-content:flex-end;align-items:center;gap:8px}edit-page-layout .geex-edit-actions{--divider-spacing: 10px;flex-wrap:wrap;column-gap:calc(2 * var(--divider-spacing));overflow:clip;overflow-clip-margin:4px}edit-page-layout .geex-edit-extra{position:relative;flex-wrap:wrap}edit-page-layout .geex-edit-extra:has(+.geex-edit-buttons):after{content:\"\";position:absolute;inset-inline-end:calc(-1 * var(--divider-spacing));block-size:1em;border-inline-start:1px solid currentColor;opacity:.22;pointer-events:none}edit-page-layout>nz-card .geex-edit-actions{margin-top:12px}edit-page-layout .geex-edit-extra:empty,edit-page-layout .geex-edit-actions:has(>.geex-edit-extra:only-child:empty),edit-page-layout>footer-toolbar:has(.geex-edit-extra:only-child:empty){display:none}edit-page-layout>footer-toolbar.footer-toolbar{align-items:center;height:auto;min-height:48px;padding-inline:var(--geex-edge, 12px);border-top:1px solid var(--geex-line, #e3e8f2);box-shadow:none;padding-block:8px calc(8px + env(safe-area-inset-bottom));line-height:normal}edit-page-layout .footer-toolbar__right{min-width:0}edit-page-layout .geex-edit-buttons .ant-btn{min-width:72px}.footer-toolbar__body .alain-default__content:has(edit-page-layout>footer-toolbar){margin-bottom:0}.alain-default__collapsed .alain-default__content:has(edit-page-layout>footer-toolbar){transform:none}.alain-default__collapsed edit-page-layout .footer-toolbar__left{margin-left:0}\n"] }]
        }], ctorParameters: () => [], propDecorators: { recordName: [{ type: i0.Input, args: [{ isSignal: true, alias: "recordName", required: false }] }], recordUrl: [{ type: i0.Input, args: [{ isSignal: true, alias: "recordUrl", required: false }] }], showBack: [{ type: i0.Input, args: [{ isSignal: true, alias: "showBack", required: false }] }], loading: [{ type: i0.Input, args: [{ isSignal: true, alias: "loading", required: false }] }], form: [{ type: i0.Input, args: [{ isSignal: true, alias: "form", required: true }] }], saveAction: [{ type: i0.Input, args: [{ isSignal: true, alias: "saveAction", required: true }] }], busy: [{ type: i0.Input, args: [{ isSignal: true, alias: "busy", required: false }] }], conflict: [{ type: i0.Input, args: [{ isSignal: true, alias: "conflict", required: false }] }], disabled: [{ type: i0.Input, args: [{ isSignal: true, alias: "disabled", required: false }] }], disabledHint: [{ type: i0.Input, args: [{ isSignal: true, alias: "disabledHint", required: false }] }], showSave: [{ type: i0.Input, args: [{ isSignal: true, alias: "showSave", required: false }] }], backText: [{ type: i0.Input, args: [{ isSignal: true, alias: "backText", required: false }] }], saveText: [{ type: i0.Input, args: [{ isSignal: true, alias: "saveText", required: false }] }], fixedActions: [{ type: i0.Input, args: [{ isSignal: true, alias: "fixedActions", required: false }] }], back: [{ type: i0.Output, args: ["back"] }], saved: [{ type: i0.Output, args: ["saved"] }], footer: [{ type: i0.ViewChild, args: ["footer", { ...{ read: (ElementRef) }, isSignal: true }] }] } });

class RoutedEditComponent extends RoutedComponent {
    editConflict = new GeexEditConflict();
    entity;
    // Conflict recovery can replace the form without a navigation or a change to the page title.
    currentForm = signal(undefined, ...(ngDevMode ? [{ debugName: "currentForm" }] : []));
    get entityForm() {
        return this.currentForm();
    }
    set entityForm(form) {
        if (this.currentForm() !== form)
            resetMutationDraft(this.mutation);
        this.currentForm.set(form);
    }
    layout = viewChild(EditPageLayoutComponent, ...(ngDevMode ? [{ debugName: "layout" }] : []));
    lists = inject(ListInvalidation);
    originKey;
    canLeave = injectGeexCanLeave(this, () => this.unsavedConfirmTitle);
    constructor() {
        super();
        effect(onCleanup => {
            const layout = this.layout();
            if (layout)
                onCleanup(bindMutationLayout(layout, this.mutation));
        });
    }
    beforeOnRouted() {
        // Upload and template editors reuse the same form across route loads.
        resetMutationDraft(this.mutation);
        // history.state belongs to a different tab if the request finishes in the background.
        this.originKey = this.lists.originKey;
    }
    bindForm(form) {
        this.editConflict.reset();
        acceptForm(form);
        this.entityForm = form;
    }
    awaitingCommit;
    editReview;
    changeBusy() {
        return super.changeBusy() || this.saving || this.editConflict.refreshing();
    }
    async checkDataChange(current = () => true) {
        const review = this.editReview;
        const detail = this.entity;
        const form = this.entityForm;
        if (!review || !form || !detail?.id || this.editConflict.has(form))
            return;
        const params = this.params();
        const latest = await review.read(detail.id);
        if (!current() || params !== this.params() || this.entity !== detail || form !== this.entityForm ||
            this.saving || this.mutation.pending() || this.editConflict.has(form))
            return;
        if (latest?.id === detail.id && typeof latest.revision === "string") {
            if (latest.revision === detail.revision || this.acceptCommitted(latest))
                return;
            if (latest.revision && !form.dirty) {
                review.apply(latest);
                return;
            }
        }
        await this.rejectEdit(detail, review.read, review.apply, latest);
    }
    /** The mutation detail is materialized before commit. A notification or the next edit can verify it. */
    rememberSaved(detail) {
        this.entity = detail;
        this.awaitingCommit = detail;
    }
    acceptCommitted(latest) {
        const detail = this.awaitingCommit;
        if (!detail || detail !== this.entity || !latest)
            return false;
        if (!latest.revision)
            throw new Error("Missing committed revision");
        if (!isEqual(latest, { ...detail, revision: latest.revision }))
            return false;
        this.entity = latest;
        this.awaitingCommit = undefined;
        return true;
    }
    /** An edit can fail because a related record is missing while the original target is still current. */
    reviewEditFailure(form) {
        const detail = this.entity;
        const review = this.editReview;
        if (!detail || !review || form !== this.entityForm || !(this.mutation.conflicted || this.mutation.notFound))
            return Promise.resolve(false);
        const missing = this.mutation.notFound;
        return this.rejectEdit(detail, async (id) => {
            const latest = await review.read(id);
            if (missing && latest?.id === id && latest.revision === detail.revision &&
                this.entity === detail && this.entityForm === form)
                this.editConflict.reset();
            return latest;
        }, review.apply);
    }
    async rejectEdit(detail, read, apply, initial) {
        const form = this.entityForm;
        if (!form)
            return false;
        const params = this.params();
        const review = this.editReview;
        let edits = {};
        let snapshot;
        return this.editConflict.reject(form, {
            current: () => params === this.params() && form === this.entityForm && detail === this.entity,
            confirm: () => this.mutation.confirmRefresh(),
            review: review && (async (latest) => {
                snapshot = form.getRawValue();
                edits = form.getChanges(review.project);
                const fields = review.labels();
                const keys = Object.keys(edits);
                const allowed = review.allow(latest) && keys.length > 0 && keys.every(key => Object.hasOwn(fields, key));
                const rows = Object.entries(fields).flatMap(([key, label]) => {
                    const baseline = detail[key];
                    const value = latest[key];
                    const changed = Object.hasOwn(edits, key);
                    return changed || !isEqual(baseline, value)
                        ? [{ label, baseline, latest: value, draft: edits[key], changed }] : [];
                });
                const decision = await this.mutation.reviewChanges(rows, allowed);
                if (!isEqual(snapshot, form.getRawValue()) || (decision === "overwrite" && (!allowed || !review.allow(latest))))
                    return "keep";
                return decision;
            }),
            read: async () => {
                const current = initial ?? await read(detail.id);
                initial = undefined;
                if (current?.id === detail.id && typeof current.revision === "string" && (!detail.revision || current.revision))
                    return current;
                this.msgSrv.error(current === null ? this.I18N.Geex.http.status[404] : this.I18N.Geex.editLoadFailed);
                return;
            },
            apply: (latest, overwrite) => {
                apply(latest);
                if (overwrite && this.entityForm) {
                    // bindForm captured the compared baseline. Preserve only explicitly reviewed edits.
                    this.entityForm.patchValue(edits);
                    this.entityForm.markAsDirty();
                }
            },
        });
    }
    async revisionForEdit(detail, read, changed) {
        if (detail !== this.entity)
            return;
        if (detail !== this.awaitingCommit)
            return detail.revision;
        const form = this.entityForm;
        let current;
        try {
            current = await read(detail.id);
        }
        catch {
            return;
        }
        if (detail !== this.entity || form !== this.entityForm)
            return;
        if (!current?.revision || current.id !== detail.id) {
            this.msgSrv.error(this.I18N.Geex.editLoadFailed);
            return;
        }
        if (this.acceptCommitted(current))
            return current.revision;
        await changed(current);
        return;
    }
    get dirty() {
        return (this.layout()?.form() ?? this.entityForm)?.dirty ?? false;
    }
    get saving() {
        return this.layout()?.saving() ?? false;
    }
    get unsavedConfirmTitle() {
        return undefined;
    }
    listPermission;
    get fallbackUrl() {
        if (this.listPermission !== undefined && !this.can(this.listPermission))
            return "/";
        const tree = this.router.createUrlTree([this.params().id ? "../../" : "../"], { relativeTo: this.route });
        return this.router.serializeUrl(tree);
    }
    async close(refreshOrigin = false) {
        await this.tabs.closeCurrent({ source: this.route, fallbackUrl: this.fallbackUrl, refreshOrigin });
    }
    invalidateOrigin() {
        if (this.originKey)
            this.lists.saved.next(this.originKey);
    }
    async onSaved() {
        this.invalidateOrigin();
        const navigation = this.router.currentNavigation();
        if (navigation) {
            // Detachment finishes during navigation. Closing earlier would interrupt the user's switch.
            const result = await firstValueFrom(this.router.events.pipe(filter(event => (event instanceof NavigationEnd || event instanceof NavigationCancel ||
                event instanceof NavigationError || event instanceof NavigationSkipped) && event.id === navigation.id)));
            if (!(result instanceof NavigationEnd) || isRouteActive(this.router, this.route))
                return;
        }
        await this.close(true);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedEditComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.2.0", version: "20.3.26", type: RoutedEditComponent, isStandalone: true, selector: "ng-component", viewQueries: [{ propertyName: "layout", first: true, predicate: EditPageLayoutComponent, descendants: true, isSignal: true }], usesInheritance: true, ngImport: i0, template: "", isInline: true });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: RoutedEditComponent, decorators: [{
            type: Component,
            args: [{ template: "", standalone: true }]
        }], ctorParameters: () => [], propDecorators: { layout: [{ type: i0.ViewChild, args: [i0.forwardRef(() => EditPageLayoutComponent), { isSignal: true }] }] } });

/**
 * Base for components opened inside nz-modal.
 * NzModalRef is required; only use for modal-hosted components.
 */
class ModalComponentBase {
    static formOptions = formOptions;
    injector = inject(Injector);
    modalLabels = inject(GEEX_I18N).Geex;
    dialogs = inject(NzModalService);
    title = this.modalLabels.create;
    loading = false;
    checks = signal(0, ...(ngDevMode ? [{ debugName: "checks" }] : []));
    nzModalRef = inject(NzModalRef);
    constructor() {
        this.nzModalRef.afterClose.pipe(take(1)).subscribe(result => this.afterClose(result));
    }
    watchChanges(types, busy, check) {
        this.injector.get(GeexDataChanges).watch(this.injector.get(DestroyRef), {
            types, modal: this.nzModalRef, active: () => this.dialogs.openModals.includes(this.nzModalRef), busy,
            check: async (current) => {
                this.checks.update(count => count + 1);
                try {
                    await check(current);
                }
                finally {
                    this.checks.update(count => count - 1);
                }
            },
        });
    }
    /** Configure the native footer once ModalHelper has supplied the record. */
    configureForm(options) {
        this.title = options.title;
        const disabled = () => this.checks() > 0 || options.saving() || options.disabled();
        const cancel = registerModalForm(this.nzModalRef, {
            dirty: options.dirty,
            saving: options.saving,
            confirm: () => confirmDiscard(this.dialogs, this.modalLabels.editDraft, this.title),
        });
        // The child form initializes while Angular is checking its parent NzModalContainer.
        afterNextRender(() => this.nzModalRef.updateConfig({
            nzTitle: options.titleTemplate ?? escape(this.title),
            nzFooter: [
                { label: this.modalLabels.cancel, disabled: options.saving, onClick: () => this.nzModalRef.triggerCancel() },
                { label: options.saveText ?? this.modalLabels.save, type: "primary", autoLoading: false, loading: options.saving,
                    disabled, onClick: () => this.nzModalRef.triggerOk() },
            ],
            nzOnOk: async () => {
                if (!disabled())
                    await submitModalForm(this.nzModalRef, options.save);
                // Only the component knows whether the business operation was confirmed and can close with its result.
                return false;
            },
            nzOnCancel: cancel,
        }), { injector: this.injector });
    }
    success(result = true) {
        this.nzModalRef.close(result || undefined);
    }
    close(_$event) {
        this.nzModalRef.close();
    }
    /** Hook after modal closes; override for cleanup / analytics. */
    afterClose(_result) { }
}

// SF rebuilds from formData on a language event. Keep Delon's locale validation
// active, and let this form's text input update its mounted widgets instead.
function formLocale() {
    const app = inject(ALAIN_I18N_TOKEN, { skipSelf: true });
    return {
        change: app.change.pipe(take(0)),
        get defaultLang() { return app.defaultLang; },
        get currentLang() { return app.currentLang; },
        getLangs: () => app.getLangs(),
        use: (lang, data) => app.use(lang, data),
        fanyi: (key, params) => app.fanyi(key, params),
    };
}
class GeexFieldTextDirective {
    sf = inject(SFComponent);
    geexFieldText = input.required(...(ngDevMode ? [{ debugName: "geexFieldText" }] : []));
    applied;
    root;
    ngDoCheck() {
        const labels = this.geexFieldText();
        const root = this.sf.rootProperty;
        if (!root || (this.root === root && this.applied === labels))
            return;
        this.root = root;
        this.applied = labels;
        for (const [name, text] of Object.entries(labels)) {
            const field = this.sf.getProperty("/" + name);
            if (!field)
                continue;
            field.schema.title = text.title;
            if ("placeholder" in text)
                field.ui.placeholder = text.placeholder;
            if ("description" in text) {
                field.schema.description = text.description;
                // Delon 20 renders a separate HTML value in sf-item-wrap. Our contract is plain text.
                field.ui["_description"] = escape(text.description);
            }
            // Reformat visible messages against the new locale without running
            // validators or exposing errors on untouched controls.
            if (field.widget?.showError && field.errors?.length)
                field.setErrors(field.errors);
            field.widget?.detectChanges(true);
        }
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexFieldTextDirective, deps: [], target: i0.ɵɵFactoryTarget.Directive });
    static ɵdir = i0.ɵɵngDeclareDirective({ minVersion: "17.1.0", version: "20.3.26", type: GeexFieldTextDirective, isStandalone: true, selector: "sf[geexFieldText]", inputs: { geexFieldText: { classPropertyName: "geexFieldText", publicName: "geexFieldText", isSignal: true, isRequired: true, transformFunction: null } }, providers: [{ provide: ALAIN_I18N_TOKEN, useFactory: formLocale }], ngImport: i0 });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexFieldTextDirective, decorators: [{
            type: Directive,
            args: [{
                    standalone: true,
                    selector: "sf[geexFieldText]",
                    providers: [{ provide: ALAIN_I18N_TOKEN, useFactory: formLocale }],
                }]
        }], propDecorators: { geexFieldText: [{ type: i0.Input, args: [{ isSignal: true, alias: "geexFieldText", required: true }] }] } });

class TreeTableComponentBase {
    mapOfExpandedData = {};
    I18N = inject(GEEX_I18N);
    getNodeKey(node) {
        return node["key"];
    }
    getNodeChildren(node) {
        return node["children"];
    }
    collapse(array, data, $event) {
        if (!$event) {
            const children = this.getNodeChildren(data);
            if (children) {
                children.forEach(d => {
                    const target = array.find(a => this.getNodeKey(a) === this.getNodeKey(d));
                    target["expand"] = false;
                    this.collapse(array, target, false);
                });
            }
        }
    }
    convertTreeToList(root) {
        const stack = [];
        const array = [];
        const hashMap = {};
        stack.push({ ...root, level: 0, expand: false });
        while (stack.length !== 0) {
            const node = stack.pop();
            this.visitNode(node, hashMap, array);
            const children = this.getNodeChildren(node);
            if (children) {
                for (let i = children.length - 1; i >= 0; i--) {
                    stack.push({
                        ...children[i],
                        level: (node["level"] ?? 0) + 1,
                        expand: false,
                        parent: node,
                    });
                }
            }
        }
        return array;
    }
    visitNode(node, hashMap, array) {
        const key = this.getNodeKey(node);
        if (!hashMap[key]) {
            hashMap[key] = true;
            array.push(node);
        }
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: TreeTableComponentBase, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "14.0.0", version: "20.3.26", type: TreeTableComponentBase, isStandalone: true, selector: "ng-component", ngImport: i0, template: "", isInline: true });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: TreeTableComponentBase, decorators: [{
            type: Component,
            args: [{
                    template: "",
                    standalone: true,
                }]
        }] });

class GeexRouter extends Router {
    constructor(injector) {
        super();
        let previousUrl = this.url;
        this.events.pipe(takeUntilDestroyed(injector.get(DestroyRef))).subscribe(event => {
            if (event instanceof NavigationStart)
                previousUrl = this.url;
            if (event instanceof RoutesRecognized) {
                const routes = [event.state.root];
                while (routes.length) {
                    const route = routes.shift();
                    const config = route.routeConfig;
                    if (config?.canDeactivate?.length && config.runGuardsAndResolvers === undefined) {
                        config.runGuardsAndResolvers = "always";
                    }
                    routes.push(...route.children);
                }
            }
            if (event instanceof NavigationEnd) {
                this.navigationReload.set({ ...event, ...this.getCurrentNavigation() });
                if (this.getCurrentNavigation()?.extras.closeCurrentTab) {
                    const tabs = injector.get(ReuseTabService);
                    if (tabs.get(previousUrl) && tabs.index(previousUrl) !== tabs.index(event.urlAfterRedirects))
                        tabs.close(previousUrl, true);
                }
            }
        });
    }
    createUrlTree(commands, navigationExtras = {}) {
        if (navigationExtras.queryParams) {
            const processedParams = {};
            for (const key in navigationExtras.queryParams) {
                const value = navigationExtras.queryParams[key];
                try {
                    processedParams[key] = exports$1.encode(value);
                }
                catch (error) {
                    console.warn(error);
                    processedParams[key] = value;
                }
            }
            navigationExtras = { ...navigationExtras, queryParams: processedParams };
        }
        return super.createUrlTree(commands, navigationExtras);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexRouter, deps: [{ token: i0.Injector }], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexRouter });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexRouter, decorators: [{
            type: Injectable
        }], ctorParameters: () => [{ type: i0.Injector }] });

function isTabPage(route) {
    const config = route?.routeConfig;
    return !!config && !!route.component && route.outlet === PRIMARY_OUTLET &&
        !config.children && !config.loadChildren && config.redirectTo == null;
}
class GeexReuseTabStrategy extends ReuseTabStrategy {
    outlets = inject(ChildrenOutletContexts);
    shouldReuseRoute(future, curr) {
        if (!future || !curr) {
            return false;
        }
        return super.shouldReuseRoute(future, curr);
    }
    shouldDetach(route) {
        if (!isTabPage(route) || !super.shouldDetach(route))
            return false;
        // A componentless group reuses its parent's outlet. Only the mounted leaf
        // can detach, even for an empty path or an outlet rendered conditionally.
        let contexts = this.outlets;
        for (const part of route.pathFromRoot) {
            if (!part.routeConfig || !part.component)
                continue;
            const context = contexts.getContext(part.outlet);
            if (!context)
                return false;
            if (part === route) {
                const outlet = context.outlet;
                return !!outlet?.isActivated && outlet.activatedRoute?.snapshot === route;
            }
            contexts = context.children;
        }
        return false;
    }
    retrieve(route) {
        return isTabPage(route) ? super.retrieve(route) : null;
    }
    shouldAttach(route) {
        return isTabPage(route) && super.shouldAttach(route);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabStrategy, deps: null, target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabStrategy });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabStrategy, decorators: [{
            type: Injectable
        }] });

class GeexReuseTabService extends ReuseTabService {
    context = inject(Injector);
    policy = inject(GeexTabPolicy);
    cache = inject(REUSE_TAB_CACHED_MANAGER);
    active;
    listening = false;
    constructor() {
        super();
        this.change.pipe(takeUntilDestroyed()).subscribe(event => {
            if (event?.active !== "title" || !event.url || !event.title)
                return;
            const item = this.get(event.url);
            if (item)
                item.title = event.title;
        });
    }
    get curUrl() {
        return this.context.get(Router).url;
    }
    getUrl(route) {
        return route.getResolvedUrl();
    }
    key(url, snapshot) {
        return this.policy.key(url, snapshot);
    }
    index(url) {
        return this.items.findIndex((item) => {
            const policy = item.tabPolicy ?? this.policy.resolve(item.url, item._snapshot);
            return geexTabKey(url, policy) === (item.tabKey ?? geexTabKey(item.url, policy));
        });
    }
    get(url) {
        return url ? this.items[this.index(url)] ?? null : null;
    }
    saveCache(snapshot, handle, pos) {
        const url = this.getUrl(snapshot);
        const existing = this.get(url);
        if (existing && existing.url !== url && this.cache) {
            for (const values of [this.cache.title, this.cache.closable]) {
                if (Object.prototype.hasOwnProperty.call(values, existing.url)) {
                    values[url] = values[existing.url];
                    delete values[existing.url];
                }
            }
        }
        // Delon evicts the first closable tab at its cache limit without running route guards.
        const protectedItems = this.items.filter(entry => {
            const editor = cachedEditor(entry._handle);
            return entry.closable && editor && (editor.saving || editor.dirty);
        });
        try {
            for (const entry of protectedItems)
                entry.closable = false;
            super.saveCache(snapshot, handle, pos);
        }
        finally {
            for (const entry of protectedItems)
                entry.closable = true;
        }
        const item = this.get(url);
        item.tabPolicy = this.policy.resolve(url, snapshot);
        item.tabKey = geexTabKey(url, item.tabPolicy);
    }
    can(route) {
        const url = this.getUrl(route);
        if (this.policy.resolve(url, route).reuse === "none")
            return false;
        // Geex removes a tab after navigation. Delon's last closed URL can refer to an editor opened again.
        return this.mode === ReuseTabMatchMode.URL ? !this.isExclude(url) : super.can(route);
    }
    shouldAttach(route) {
        if (!route.routeConfig || route.routeConfig.children || route.routeConfig.loadChildren)
            return false;
        return this.policy.resolve(this.getUrl(route), route).reuse !== "none" && !!this.get(this.getUrl(route))?._handle;
    }
    retrieve(route) {
        return this.shouldAttach(route) ? super.retrieve(route) : null;
    }
    shouldReuseRoute(future, current) {
        if (future.routeConfig !== current.routeConfig)
            return false;
        // Angular visits the component-bearing root before it can compare any tab's leaf routes.
        if (!future.routeConfig || !future.component || future.routeConfig.children || future.routeConfig.loadChildren)
            return true;
        const policy = this.policy.resolve(this.getUrl(future), future);
        return policy.reuse !== "none" && geexTabKey(this.getUrl(future), policy) === geexTabKey(this.getUrl(current), policy);
    }
    init() {
        if (!this.listening) {
            this.listening = true;
            this.context.get(Router).events.pipe(takeUntilDestroyed(this.context.get(DestroyRef))).subscribe(event => {
                if (event instanceof NavigationEnd) {
                    this.synchronize();
                }
                else if (event instanceof NavigationCancel || event instanceof NavigationError) {
                    this.refresh();
                }
            });
        }
        super.init();
    }
    synchronize() {
        const router = this.context.get(Router);
        const url = router.url;
        if (this.isExclude(url)) {
            if (this.active?.policy.reuse === "none")
                super.close(this.active.url, true);
            this.active = undefined;
            return;
        }
        const snapshot = router.routerState.snapshot.root;
        const policy = this.policy.resolve(url, snapshot);
        const key = geexTabKey(url, policy);
        const previous = this.active;
        this.saveCache(snapshot, null);
        this.active = { url, key, policy };
        if (previous?.policy.reuse === "none" && previous.key !== key)
            super.close(previous.url, true);
        this.refresh();
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabService, deps: [], target: i0.ɵɵFactoryTarget.Injectable });
    static ɵprov = i0.ɵɵngDeclareInjectable({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabService });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexReuseTabService, decorators: [{
            type: Injectable
        }], ctorParameters: () => [] });

/** Technical names used while inspecting a development build. */
function pageRegion(target) {
    if (target.closest("td, th, .ant-table-row, .ant-table-placeholder"))
        return;
    if (target.closest("reuse-tab"))
        return "多页签";
    if (target.closest(".geex-form-modal")) {
        if (target.closest(".ant-modal-close"))
            return "弹窗.页头.关闭按钮";
        if (target.closest(".ant-modal-header"))
            return "弹窗.页头.标题栏.标题文本";
        if (target.closest(".ant-modal-footer"))
            return "弹窗.页脚.操作栏";
        return "弹窗.页体.表单区域";
    }
    const slot = target.closest("[data-geex-region]")?.getAttribute("data-geex-region");
    if (slot === "页体.主要内容区域" || slot === "页体.右侧浮动内容区域") {
        const card = target.closest("nz-card");
        if (card) {
            const part = target.closest(".ant-card-head-title") ? "标题文本" :
                target.closest(".ant-card-extra .ant-tag") ? "标签文本" :
                    target.closest(".ant-card-extra") ? "交互区域" : "内容区域";
            return `${slot}.卡片.${part}`;
        }
    }
    return slot ?? (target.closest("geex-page-header") ? "页头" : undefined);
}
function inspectPageRegions(doc) {
    let restore;
    const clear = () => { restore?.(); restore = undefined; };
    const hover = (event) => {
        clear();
        if (!event.altKey || !(event.target instanceof HTMLElement))
            return;
        const target = event.target;
        const name = pageRegion(target);
        if (!name)
            return;
        const original = target.getAttribute("title");
        target.title = name;
        restore = () => {
            if (target.title !== name)
                return;
            if (original == null)
                target.removeAttribute("title");
            else
                target.title = original;
        };
    };
    doc.addEventListener("mouseover", hover);
    doc.addEventListener("mouseout", clear);
    doc.addEventListener("keyup", clear);
    return () => {
        clear();
        doc.removeEventListener("mouseover", hover);
        doc.removeEventListener("mouseout", clear);
        doc.removeEventListener("keyup", clear);
    };
}

function iconName(value) {
    return typeof value === "string" ? value.trim() || undefined : undefined;
}
class GeexTabMenuDirective {
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabMenuDirective, deps: [], target: i0.ɵɵFactoryTarget.Directive });
    static ɵdir = i0.ɵɵngDeclareDirective({ minVersion: "14.0.0", version: "20.3.26", type: GeexTabMenuDirective, isStandalone: true, selector: "layout-default-nav[geexTabMenu]", providers: [{ provide: Router, useFactory: () => {
                    const router = inject(Router, { skipSelf: true });
                    const tabs = inject(GeexTabService);
                    return new Proxy(router, { get(target, property) {
                            if (property === "navigateByUrl")
                                return tabs.openMenu.bind(tabs);
                            const value = Reflect.get(target, property, target);
                            return typeof value === "function" ? value.bind(target) : value;
                        } });
                } }], ngImport: i0 });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabMenuDirective, decorators: [{
            type: Directive,
            args: [{
                    selector: "layout-default-nav[geexTabMenu]",
                    standalone: true,
                    providers: [{ provide: Router, useFactory: () => {
                                const router = inject(Router, { skipSelf: true });
                                const tabs = inject(GeexTabService);
                                return new Proxy(router, { get(target, property) {
                                        if (property === "navigateByUrl")
                                            return tabs.openMenu.bind(tabs);
                                        const value = Reflect.get(target, property, target);
                                        return typeof value === "function" ? value.bind(target) : value;
                                    } });
                            } }],
                }]
        }] });
class GeexTabsDirective {
    host = inject(ReuseTabComponent);
    router = inject(Router);
    reuse = inject(ReuseTabService);
    tabs = inject(GeexTabService);
    policy = inject(GeexTabPolicy);
    // Delon can refresh menu entries in place and emit the same array.
    menuChanges = toSignal(inject(MenuService).change, { equal: () => false });
    originalClose;
    originalContextMenu = this.host.contextMenuChange;
    originalTo = this.host._to;
    constructor() {
        if (isDevMode()) {
            const doc = inject(DOCUMENT);
            const dispose = inject(NgZone).runOutsideAngular(() => inspectPageRegions(doc));
            inject(DestroyRef).onDestroy(dispose);
        }
    }
    route(item) {
        const snapshot = item.url === this.router.url ? this.router.routerState.snapshot.root : this.reuse.get(item.url)?._snapshot;
        return snapshot && this.reuse.getTruthRoute(snapshot);
    }
    prefixIcon(item) {
        const prefixIcon = this.route(item)?.data["prefixIcon"];
        if (prefixIcon !== undefined)
            return iconName(prefixIcon);
        this.menuChanges();
        const path = this.policy.menuPath(item.url, true);
        const icon = path.at(-1)?.icon ?? path.at(-2)?.icon;
        return typeof icon === "object" && icon?.type === "icon" ? iconName(icon.value) : undefined;
    }
    suffixIcon(item) {
        const route = this.route(item);
        if (!route)
            return undefined;
        const suffixIcon = route.data["suffixIcon"];
        if (suffixIcon !== undefined)
            return iconName(suffixIcon);
        const type = tabPageType(route)();
        return type && pageTypeIcons[type];
    }
    ngOnInit() {
        this.originalClose = this.host.canClose;
        this.host.canClose = options => from((async () => {
            if (this.originalClose && !await firstValueFrom(this.originalClose(options)))
                return false;
            if (await this.tabs.close(options.item.url, options.includeNonCloseable))
                this.host.close.emit(options.item);
            return false;
        })());
        this.host._to = (index, callback) => {
            const item = this.host.list[index];
            if (!item)
                return;
            void this.tabs.activate(item.url).then(success => {
                if (!success)
                    return;
                this.host.item = item;
                this.host.change.emit(item);
                callback?.();
            });
        };
        this.host.contextMenuChange = event => {
            if (event.type !== "closeOther" && event.type !== "closeRight") {
                this.originalContextMenu.call(this.host, event);
                return;
            }
            void this.tabs.closeOthers(event.item.url, event.type === "closeRight", event.includeNonCloseable)
                .then(success => { if (success)
                this.host.close.emit(null); });
        };
    }
    ngOnDestroy() {
        this.host.canClose = this.originalClose;
        this.host.contextMenuChange = this.originalContextMenu;
        this.host._to = this.originalTo;
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabsDirective, deps: [], target: i0.ɵɵFactoryTarget.Directive });
    static ɵdir = i0.ɵɵngDeclareDirective({ minVersion: "14.0.0", version: "20.3.26", type: GeexTabsDirective, isStandalone: true, selector: "reuse-tab[geexTabs]", exportAs: ["geexTabs"], ngImport: i0 });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexTabsDirective, decorators: [{
            type: Directive,
            args: [{ selector: "reuse-tab[geexTabs]", exportAs: "geexTabs", standalone: true }]
        }], ctorParameters: () => [] });

/**
 * Delon-coupled Core providers (Router subclass + ReuseTab + optional AppPermission).
 */
function provideGeexDelonBase(options = {}) {
    return [
        ...(options.appPermission ? [{ provide: GEEX_APP_PERMISSION, useValue: options.appPermission }] : []),
        provideReuseTabConfig({ mode: ReuseTabMatchMode.URL, ...options.reuseTab }),
        { provide: GEEX_TAB_DEFAULTS, useValue: { menu: "path", other: "full", ...options.reuseTab?.defaults } },
        { provide: ReuseTabService, useClass: GeexReuseTabService },
        { provide: Router, useClass: options.router ?? GeexRouter },
        { provide: RouteReuseStrategy, useClass: options.reuseStrategy ?? GeexReuseTabStrategy },
        importProvidersFrom(AlainThemeModule.forRoot(), DelonFormModule.forRoot()),
    ];
}

/** Receive ST's resolved columns so ACL, visibility and column order match the displayed table. */
function listSheet(columns, rows, labels) {
    const fields = columns.filter(col => col.exported !== false && !col.buttons?.length && col.type !== "checkbox" && col.type !== "radio" &&
        (col.index || col.format || col.exportValue));
    const header = fields.map(col => typeof col.title === "string" ? col.title : col.title?.text ?? "");
    const body = rows.map((row, index) => fields.map(col => {
        if (col.exportValue)
            return col.exportValue(row);
        if (col.format)
            return String(col.format(row, col, index) ?? "");
        const value = deepGet(row, Array.isArray(col.index) ? col.index : String(col.index));
        if (value == null)
            return "";
        if (col.type === "enum")
            return col.enum?.[value] ?? "";
        if (col.type === "badge" || col.type === "tag")
            return col[col.type]?.[value]?.text ?? "";
        if (col.type === "yn")
            return value === (col.yn?.truth ?? true) ? labels.yes : labels.no;
        if (col.type === "date")
            return formatDate(value, col.dateFormat ?? "yyyy-MM-dd HH:mm", "en-US");
        if (Array.isArray(value))
            return value.join(", ");
        return typeof value === "number" ? value : String(value);
    }));
    return [header, ...body];
}

/** Delon's XlsxService checks the global before falling back to its CDN. */
async function loadXlsx() {
    const runtime = globalThis;
    return runtime.XLSX ??= await import('xlsx');
}

const centeredColumnTypes = new Set(["checkbox", "radio", "yn", "badge", "tag", "enum"]);
const textColumnMaxWidth = 280;
function estimateColumnWidth(column) {
    if (column.buttons)
        return 144;
    if (column.type === "checkbox" || column.type === "radio")
        return 32;
    if (column.type === "date")
        return 168;
    if (column.type === "number" || column.type === "currency")
        return 144;
    if (column.type === "yn" || column.type === "no")
        return 96;
    if (centeredColumnTypes.has(column.type))
        return 128;
    return column.index === "id" ? 224 : 180;
}
function measureRenderedColumnWidths(host, columns, visible) {
    const table = host.querySelector(".geex-list-panel st");
    if (!table || !visible.length || columns.some(column => column.children))
        return;
    const headers = table.querySelectorAll(".ant-table-thead > tr:first-child > th:not(.ant-table-cell-scrollbar)");
    if (headers.length !== visible.length)
        return;
    const widths = new Map();
    const automatic = [];
    for (const [index, { geexSourceIndex }] of visible.entries()) {
        if (geexSourceIndex == null || !columns[geexSourceIndex])
            return;
        widths.set(geexSourceIndex, undefined);
        if (columns[geexSourceIndex].width == null)
            automatic.push(index);
    }
    if (!automatic.length)
        return widths;
    const rows = Array.from(table.querySelectorAll(".ant-table-tbody > tr.ant-table-row"));
    // Size all cells in their original CSS context in one layout pass, including projected content.
    table.classList.add("geex-measure-columns");
    try {
        for (const index of automatic) {
            const source = visible[index].geexSourceIndex;
            const column = columns[source];
            const header = Math.ceil(headers[index].getBoundingClientRect().width);
            if (!header)
                return; // A cached tab may be hidden until its next resize.
            let width = header;
            for (const row of rows) {
                const cell = row.children[index];
                if (cell)
                    width = Math.max(width, Math.ceil(cell.getBoundingClientRect().width));
            }
            if (!rows.length && !column.buttons)
                width = Math.max(width, estimateColumnWidth(column));
            if (!column.buttons && !column.type && !column.render && !column.cell) {
                width = Math.min(width, Math.max(header, textColumnMaxWidth));
            }
            widths.set(source, width);
        }
        return widths;
    }
    finally {
        table.classList.remove("geex-measure-columns");
    }
}

class ListPageLayoutComponent extends GeexPageLayout {
    I18N = inject(GEEX_I18N);
    host = inject((ElementRef));
    measurementRequest = signal(0, ...(ngDevMode ? [{ debugName: "measurementRequest" }] : []));
    measured = signal(undefined, ...(ngDevMode ? [{ debugName: "measured" }] : []));
    loading = input(false, ...(ngDevMode ? [{ debugName: "loading" }] : []));
    total = input(0, ...(ngDevMode ? [{ debugName: "total" }] : []));
    data = input([], ...(ngDevMode ? [{ debugName: "data" }] : []));
    columns = input([], ...(ngDevMode ? [{ debugName: "columns" }] : []));
    pi = input(1, ...(ngDevMode ? [{ debugName: "pi" }] : []));
    ps = input(10, ...(ngDevMode ? [{ debugName: "ps" }] : []));
    selection = input(new GeexListSelection(), ...(ngDevMode ? [{ debugName: "selection" }] : []));
    selectedCount = computed(() => this.selection().rows().length, ...(ngDevMode ? [{ debugName: "selectedCount" }] : []));
    canAct = computed(() => this.selectedCount() > 0 && !this.loading() && !this.selection().busy(), ...(ngDevMode ? [{ debugName: "canAct" }] : []));
    multiSort = input(true, ...(ngDevMode ? [{ debugName: "multiSort" }] : []));
    builtIn = viewChild(STComponent, ...(ngDevMode ? [{ debugName: "builtIn" }] : []));
    projected = contentChild(STComponent, ...(ngDevMode ? [{ debugName: "projected" }] : []));
    table = computed(() => this.projected() ?? this.builtIn(), ...(ngDevMode ? [{ debugName: "table" }] : []));
    messages = inject(NzMessageService);
    xlsx = inject(XlsxService);
    page = input(...(ngDevMode ? [undefined, { debugName: "page" }] : []));
    scroll = input({}, ...(ngDevMode ? [{ debugName: "scroll" }] : []));
    selectableColumns = computed(() => {
        const columns = this.columns();
        return columns.some(column => column.type === "checkbox")
            ? columns
            : [{ type: "checkbox", index: "checked", width: 32 }, ...columns];
    }, ...(ngDevMode ? [{ debugName: "selectableColumns" }] : []));
    renderedWidths = computed(() => {
        const measured = this.measured();
        return measured?.columns === this.selectableColumns() ? measured.widths : undefined;
    }, ...(ngDevMode ? [{ debugName: "renderedWidths" }] : []));
    tableColumns = computed(() => {
        const selectable = this.selectableColumns();
        return selectable.map((column, index) => {
            const result = { ...column, geexSourceIndex: index };
            if (!result.children)
                result.width ??= estimateColumnWidth(column);
            // Delon computes sticky offsets from a contiguous run of fixed columns.
            if (index === 0 && column.type === "checkbox" && selectable[1]?.fixed === "left")
                result.fixed ??= "left";
            if (!column.type && !column.buttons && !column.render && !column.cell && !column.children)
                result.safeType ??= "text";
            if (column.buttons || centeredColumnTypes.has(column.type))
                result.className ??= "text-center";
            return result;
        });
    }, ...(ngDevMode ? [{ debugName: "tableColumns" }] : []));
    // ST reruns formatters and row actions on a columns change. Only update the rendered colgroup.
    tableWidths = computed(() => {
        const measured = this.renderedWidths();
        if (!measured)
            return [];
        const columns = this.tableColumns();
        return Array.from(measured, ([index, pixels]) => {
            const width = pixels ?? columns[index].width;
            return typeof width === "number" ? width + "px" : width ?? "";
        });
    }, ...(ngDevMode ? [{ debugName: "tableWidths" }] : []));
    tableScroll = computed(() => {
        const scroll = this.scroll();
        if (scroll.x != null)
            return scroll;
        let total = 0;
        const measured = this.renderedWidths();
        for (const [index, column] of this.tableColumns().entries()) {
            if (measured && !measured.has(index))
                continue;
            const width = measured?.get(index) ?? column.width;
            if (column.children || width == null)
                return scroll;
            if (typeof width === "number")
                total += width;
            else if (/^\d+(?:\.\d+)?px$/.test(width))
                total += parseFloat(width);
            else
                return scroll;
        }
        return total ? { ...scroll, x: total + "px" } : scroll;
    }, ...(ngDevMode ? [{ debugName: "tableScroll" }] : []));
    trackRow = (_, row) => this.selection().key(row);
    tableRows = computed(() => {
        const { ids, key } = this.selection();
        const checked = ids();
        return this.data().map(row => ({ ...row, checked: checked.has(key(row)) }));
    }, ...(ngDevMode ? [{ debugName: "tableRows" }] : []));
    tableChange = output();
    refresh = output();
    onChange(event) {
        const page = this.table()?.list ?? this.data();
        if (event.type === "checkbox") {
            this.selection().checkEvent(page, event);
        }
        if (event.type === "loaded") {
            this.selection().show(page);
            // Front pagination can replace the visible rows without changing the input array.
            this.measurementRequest.update(n => n + 1);
        }
        this.tableChange.emit(event);
    }
    async selectAll() {
        if (this.loading() || this.selection().busy())
            return;
        try {
            await this.selection().selectAll(this.data(), this.total(), this.ps());
        }
        catch {
            this.messages.error(this.I18N.Geex.pickFailed);
        }
    }
    async exportSelected() {
        if (!this.canAct())
            return;
        try {
            const filename = this.title() + ".xlsx";
            const data = listSheet(this.table()._columns, this.selection().rows(), this.I18N.Geex);
            await loadXlsx();
            if (!this.canAct())
                return;
            await this.xlsx.export({ filename, sheets: [{ data }] });
        }
        catch {
            this.messages.error(this.I18N.Geex.exportFailed);
        }
    }
    get selectionMessageText() {
        const selection = this.selection();
        const labels = this.I18N.Geex;
        const summary = selection.summary(labels);
        return selection.removedCount
            ? summary + ". " + labels.selectionRemoved.replace("{count}", String(selection.removedCount))
            : summary;
    }
    get refreshLabel() {
        return this.I18N.Common?.list?.refresh ?? this.I18N.Geex.refresh;
    }
    constructor() {
        super();
        afterRenderEffect(onCleanup => {
            if (typeof ResizeObserver !== "function")
                return;
            const host = this.host.nativeElement;
            const sizes = new Map();
            const observer = new ResizeObserver(entries => {
                let changed = false;
                for (const { target, contentRect: { width } } of entries) {
                    if (sizes.has(target) && sizes.get(target) !== width)
                        changed = true;
                    sizes.set(target, width);
                }
                if (changed)
                    this.measurementRequest.update(n => n + 1);
            });
            observer.observe(host);
            observer.observe(host.ownerDocument.documentElement);
            onCleanup(() => observer.disconnect());
        });
        afterRenderEffect(() => {
            this.measurementRequest();
            if (this.loading())
                return;
            const columns = this.selectableColumns();
            const table = this.table();
            if (!table)
                return;
            const widths = measureRenderedColumnWidths(this.host.nativeElement, columns, table._columns);
            if (!widths)
                return;
            // ST's numeric offsets are based on the initial estimates. Let nz-table follow the actual colgroup.
            for (const column of table._columns) {
                if (column.fixed === "left")
                    column._left = true;
                if (column.fixed === "right")
                    column._right = true;
            }
            this.measured.update(previous => {
                if (previous?.columns === columns && previous.widths.size === widths.size &&
                    [...widths].every(([i, width]) => previous.widths.has(i) && previous.widths.get(i) === width))
                    return previous;
                return { columns, widths };
            });
        });
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ListPageLayoutComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.2.0", version: "20.3.26", type: ListPageLayoutComponent, isStandalone: true, selector: "list-page-layout", inputs: { loading: { classPropertyName: "loading", publicName: "loading", isSignal: true, isRequired: false, transformFunction: null }, total: { classPropertyName: "total", publicName: "total", isSignal: true, isRequired: false, transformFunction: null }, data: { classPropertyName: "data", publicName: "data", isSignal: true, isRequired: false, transformFunction: null }, columns: { classPropertyName: "columns", publicName: "columns", isSignal: true, isRequired: false, transformFunction: null }, pi: { classPropertyName: "pi", publicName: "pi", isSignal: true, isRequired: false, transformFunction: null }, ps: { classPropertyName: "ps", publicName: "ps", isSignal: true, isRequired: false, transformFunction: null }, selection: { classPropertyName: "selection", publicName: "selection", isSignal: true, isRequired: false, transformFunction: null }, multiSort: { classPropertyName: "multiSort", publicName: "multiSort", isSignal: true, isRequired: false, transformFunction: null }, page: { classPropertyName: "page", publicName: "page", isSignal: true, isRequired: false, transformFunction: null }, scroll: { classPropertyName: "scroll", publicName: "scroll", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { tableChange: "tableChange", refresh: "refresh" }, queries: [{ propertyName: "projected", first: true, predicate: STComponent, descendants: true, isSignal: true }], viewQueries: [{ propertyName: "builtIn", first: true, predicate: STComponent, descendants: true, isSignal: true }], usesInheritance: true, ngImport: i0, template: `
    <geex-page-header pageType="list" [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [action]="headerAction()"
      [tab]="headerTab()" [info]="headerInfo()">
      <div class="geex-page-filters" data-geex-region="页头.筛选栏"><ng-content select="[filters]" /></div>
    </geex-page-header>
    <section data-geex-region="页体">
      <nz-card nzSize="small" class="geex-list-panel" data-geex-region="页体.主要内容区域">
        <ng-content select="[listNotice]" />
        <nz-alert class="toolbar" data-geex-region="页体.工具栏" nzType="info" nzShowIcon
          [class.has-selection]="selectedCount() > 0" [nzMessage]="selectionMessage" [nzAction]="actions" />
        <ng-template #selectionMessage>
          <div class="selection-group">
            <ng-content select="[tableSummary]" />
            <div class="selection" data-geex-region="页体.工具栏.选择管理区域">
              <span role="status">{{ selectionMessageText }}</span>
              <button type="button" nz-button nzType="link" nzSize="small" nz-tooltip [nzTooltipTitle]="I18N.Geex.selectAllHint"
                [nzLoading]="selection().busy()" [disabled]="loading() || selection().busy() || !total() || selectedCount() === total()" (click)="selectAll()">
                {{ I18N.Geex.selectAll }}
              </button>
              <button type="button" nz-button nzType="link" nzSize="small" [disabled]="!selectedCount() && !selection().busy()" (click)="selection().clear()">
                {{ I18N.Geex.clearSelection }}
              </button>
            </div>
            <div class="selected-actions" [attr.inert]="canAct() ? null : ''" data-geex-region="页体.工具栏.已选项操作区域">
              <ng-content select="[selectedActions]" />
              <button type="button" nz-button nzType="link" nzSize="small" [disabled]="!canAct()" (click)="exportSelected()">
                <i nz-icon nzType="download"></i>{{ I18N.Geex.export }}
              </button>
            </div>
          </div>
        </ng-template>
        <ng-template #actions>
          <div class="table-actions" data-geex-region="页体.工具栏.全表操作区域">
            <ng-content select="[tableActions]" />
            <button type="button" nz-button nzType="text" nzSize="small" [disabled]="loading()" (click)="refresh.emit()">
              <i nz-icon nzType="reload"></i>{{ refreshLabel }}
            </button>
          </div>
        </ng-template>
        <ng-content select="st,nz-table">
          <st size="small"
            [attr.inert]="selection().busy() ? '' : null"
            [responsive]="false" [widthMode]="{ type: 'strict', strictBehavior: 'truncate' }"
            [scroll]="tableScroll()"
            [multiSort]="multiSort()"
            [loading]="loading()"
            [total]="total()"
            [page]="page() ?? { total: I18N.Geex.pagination }"
            [data]="tableRows()"
            [trackBy]="trackRow"
            [pi]="pi()"
            [ps]="ps()"
            [columns]="tableColumns()"
            [widthConfig]="tableWidths()"
            (change)="onChange($event)"
          />
        </ng-content>
      </nz-card>
      <ng-content select="[listExtra]" />
    </section>
  `, isInline: true, styles: ["list-page-layout{display:block;min-width:0;--geex-card-inset: 12px}list-page-layout st.geex-measure-columns :is(.ant-table-thead>tr,.ant-table-tbody>tr.ant-table-row){display:flex}list-page-layout st.geex-measure-columns :is(.ant-table-thead>tr,.ant-table-tbody>tr.ant-table-row)>:is(th,td){flex:none;width:max-content!important;min-width:max-content;max-width:none;white-space:nowrap}list-page-layout .ant-table-thead th.ant-table-column-has-sorters{transition-property:background-color}list-page-layout th.text-center .ant-table-column-sorters{display:grid;grid-template-columns:1fr auto 1fr}list-page-layout th.text-center .ant-table-column-title{grid-column:2}list-page-layout th.text-center .ant-table-column-sorter{justify-self:end}list-page-layout .geex-list-panel.ant-card>.ant-card-body{padding:9px var(--geex-card-inset) 6px;container-type:inline-size}list-page-layout .ant-table-tbody>tr>td.text-truncate st-td>span[title]>br{display:none}list-page-layout .ant-table-pagination>ul{display:flex;flex-wrap:wrap;align-items:center;justify-content:inherit;max-width:100%;row-gap:4px}@container (width < 420px){list-page-layout .ant-table-pagination .ant-pagination-total-text{flex-basis:100%;margin-inline-end:0;text-align:end}}@container (width < 900px){list-page-layout .ant-table-cell-fix-right{position:relative!important;inset:auto!important;z-index:auto}list-page-layout .ant-table-cell-fix-right-first:after{display:none}}@container (width < 680px){list-page-layout .ant-table-cell-fix-left{position:relative!important;inset:auto!important;z-index:auto}list-page-layout .ant-table-cell-fix-left-last:after{display:none}}list-page-layout .toolbar{display:block;margin-bottom:8px}list-page-layout .toolbar .ant-alert{padding:3px 9px;min-height:32px}list-page-layout .toolbar .selection-group,list-page-layout .toolbar .selection,list-page-layout .toolbar .table-actions,list-page-layout .toolbar .selected-actions{display:flex;align-items:center;gap:4px 6px;flex-wrap:wrap}list-page-layout .toolbar .selection{white-space:nowrap;column-gap:8px;font-variant-numeric:tabular-nums}list-page-layout .toolbar .selection button{padding-inline:3px}list-page-layout .toolbar .selected-actions:empty{display:none}list-page-layout .toolbar .selected-actions[inert]>:not(:disabled){opacity:.5}list-page-layout .toolbar .ant-alert-action{margin-inline-start:auto}@media(max-width:767px){list-page-layout st.st__width-strict .ant-table-content>table{table-layout:fixed!important}list-page-layout .toolbar .ant-alert{flex-wrap:wrap;gap:4px}list-page-layout .toolbar .ant-alert-content{flex:1 1 min-content}}\n"], dependencies: [{ kind: "component", type: GeexPageHeaderComponent, selector: "geex-page-header", inputs: ["title", "pageType", "parentUrl", "recordName", "recordUrl", "tags", "action", "info", "tab", "showBack", "backDisabled", "backText"], outputs: ["back"] }, { kind: "ngmodule", type: STModule }, { kind: "component", type: i1$3.STComponent, selector: "st", inputs: ["req", "res", "page", "data", "delay", "columns", "contextmenu", "ps", "pi", "total", "loading", "loadingDelay", "loadingIndicator", "bordered", "size", "scroll", "drag", "singleSort", "multiSort", "rowClassName", "clickRowClassName", "widthMode", "widthConfig", "resizable", "header", "showHeader", "footer", "bodyHeader", "body", "expandRowByClick", "expandAccordion", "expand", "expandIcon", "noResult", "responsive", "responsiveHideHeaderFooter", "virtualScroll", "virtualItemSize", "virtualMaxBufferPx", "virtualMinBufferPx", "customRequest", "virtualForTrackBy", "trackBy"], outputs: ["error", "change"], exportAs: ["st"] }, { kind: "ngmodule", type: NzAlertModule }, { kind: "component", type: i2$2.NzAlertComponent, selector: "nz-alert", inputs: ["nzAction", "nzCloseText", "nzIconType", "nzMessage", "nzDescription", "nzType", "nzCloseable", "nzShowIcon", "nzBanner", "nzNoAnimation", "nzIcon"], outputs: ["nzOnClose"], exportAs: ["nzAlert"] }, { kind: "ngmodule", type: NzCardModule }, { kind: "component", type: i5.NzCardComponent, selector: "nz-card", inputs: ["nzBordered", "nzLoading", "nzHoverable", "nzBodyStyle", "nzCover", "nzActions", "nzType", "nzSize", "nzTitle", "nzExtra"], exportAs: ["nzCard"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "ngmodule", type: NzIconModule }, { kind: "directive", type: i6.NzIconDirective, selector: "nz-icon,[nz-icon]", inputs: ["nzSpin", "nzRotate", "nzType", "nzTheme", "nzTwotoneColor", "nzIconfont"], exportAs: ["nzIcon"] }, { kind: "ngmodule", type: NzToolTipModule }, { kind: "directive", type: i8.NzTooltipDirective, selector: "[nz-tooltip]", inputs: ["nzTooltipTitle", "nzTooltipTitleContext", "nz-tooltip", "nzTooltipTrigger", "nzTooltipPlacement", "nzTooltipOrigin", "nzTooltipVisible", "nzTooltipMouseEnterDelay", "nzTooltipMouseLeaveDelay", "nzTooltipOverlayClassName", "nzTooltipOverlayStyle", "nzTooltipArrowPointAtCenter", "cdkConnectedOverlayPush", "nzTooltipColor"], outputs: ["nzTooltipVisibleChange"], exportAs: ["nzTooltip"] }], encapsulation: i0.ViewEncapsulation.None });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ListPageLayoutComponent, decorators: [{
            type: Component,
            args: [{ selector: "list-page-layout", standalone: true, imports: [GeexPageHeaderComponent, STModule, NzAlertModule, NzCardModule, NzButtonModule, NzIconModule, NzToolTipModule], encapsulation: ViewEncapsulation.None, template: `
    <geex-page-header pageType="list" [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [action]="headerAction()"
      [tab]="headerTab()" [info]="headerInfo()">
      <div class="geex-page-filters" data-geex-region="页头.筛选栏"><ng-content select="[filters]" /></div>
    </geex-page-header>
    <section data-geex-region="页体">
      <nz-card nzSize="small" class="geex-list-panel" data-geex-region="页体.主要内容区域">
        <ng-content select="[listNotice]" />
        <nz-alert class="toolbar" data-geex-region="页体.工具栏" nzType="info" nzShowIcon
          [class.has-selection]="selectedCount() > 0" [nzMessage]="selectionMessage" [nzAction]="actions" />
        <ng-template #selectionMessage>
          <div class="selection-group">
            <ng-content select="[tableSummary]" />
            <div class="selection" data-geex-region="页体.工具栏.选择管理区域">
              <span role="status">{{ selectionMessageText }}</span>
              <button type="button" nz-button nzType="link" nzSize="small" nz-tooltip [nzTooltipTitle]="I18N.Geex.selectAllHint"
                [nzLoading]="selection().busy()" [disabled]="loading() || selection().busy() || !total() || selectedCount() === total()" (click)="selectAll()">
                {{ I18N.Geex.selectAll }}
              </button>
              <button type="button" nz-button nzType="link" nzSize="small" [disabled]="!selectedCount() && !selection().busy()" (click)="selection().clear()">
                {{ I18N.Geex.clearSelection }}
              </button>
            </div>
            <div class="selected-actions" [attr.inert]="canAct() ? null : ''" data-geex-region="页体.工具栏.已选项操作区域">
              <ng-content select="[selectedActions]" />
              <button type="button" nz-button nzType="link" nzSize="small" [disabled]="!canAct()" (click)="exportSelected()">
                <i nz-icon nzType="download"></i>{{ I18N.Geex.export }}
              </button>
            </div>
          </div>
        </ng-template>
        <ng-template #actions>
          <div class="table-actions" data-geex-region="页体.工具栏.全表操作区域">
            <ng-content select="[tableActions]" />
            <button type="button" nz-button nzType="text" nzSize="small" [disabled]="loading()" (click)="refresh.emit()">
              <i nz-icon nzType="reload"></i>{{ refreshLabel }}
            </button>
          </div>
        </ng-template>
        <ng-content select="st,nz-table">
          <st size="small"
            [attr.inert]="selection().busy() ? '' : null"
            [responsive]="false" [widthMode]="{ type: 'strict', strictBehavior: 'truncate' }"
            [scroll]="tableScroll()"
            [multiSort]="multiSort()"
            [loading]="loading()"
            [total]="total()"
            [page]="page() ?? { total: I18N.Geex.pagination }"
            [data]="tableRows()"
            [trackBy]="trackRow"
            [pi]="pi()"
            [ps]="ps()"
            [columns]="tableColumns()"
            [widthConfig]="tableWidths()"
            (change)="onChange($event)"
          />
        </ng-content>
      </nz-card>
      <ng-content select="[listExtra]" />
    </section>
  `, styles: ["list-page-layout{display:block;min-width:0;--geex-card-inset: 12px}list-page-layout st.geex-measure-columns :is(.ant-table-thead>tr,.ant-table-tbody>tr.ant-table-row){display:flex}list-page-layout st.geex-measure-columns :is(.ant-table-thead>tr,.ant-table-tbody>tr.ant-table-row)>:is(th,td){flex:none;width:max-content!important;min-width:max-content;max-width:none;white-space:nowrap}list-page-layout .ant-table-thead th.ant-table-column-has-sorters{transition-property:background-color}list-page-layout th.text-center .ant-table-column-sorters{display:grid;grid-template-columns:1fr auto 1fr}list-page-layout th.text-center .ant-table-column-title{grid-column:2}list-page-layout th.text-center .ant-table-column-sorter{justify-self:end}list-page-layout .geex-list-panel.ant-card>.ant-card-body{padding:9px var(--geex-card-inset) 6px;container-type:inline-size}list-page-layout .ant-table-tbody>tr>td.text-truncate st-td>span[title]>br{display:none}list-page-layout .ant-table-pagination>ul{display:flex;flex-wrap:wrap;align-items:center;justify-content:inherit;max-width:100%;row-gap:4px}@container (width < 420px){list-page-layout .ant-table-pagination .ant-pagination-total-text{flex-basis:100%;margin-inline-end:0;text-align:end}}@container (width < 900px){list-page-layout .ant-table-cell-fix-right{position:relative!important;inset:auto!important;z-index:auto}list-page-layout .ant-table-cell-fix-right-first:after{display:none}}@container (width < 680px){list-page-layout .ant-table-cell-fix-left{position:relative!important;inset:auto!important;z-index:auto}list-page-layout .ant-table-cell-fix-left-last:after{display:none}}list-page-layout .toolbar{display:block;margin-bottom:8px}list-page-layout .toolbar .ant-alert{padding:3px 9px;min-height:32px}list-page-layout .toolbar .selection-group,list-page-layout .toolbar .selection,list-page-layout .toolbar .table-actions,list-page-layout .toolbar .selected-actions{display:flex;align-items:center;gap:4px 6px;flex-wrap:wrap}list-page-layout .toolbar .selection{white-space:nowrap;column-gap:8px;font-variant-numeric:tabular-nums}list-page-layout .toolbar .selection button{padding-inline:3px}list-page-layout .toolbar .selected-actions:empty{display:none}list-page-layout .toolbar .selected-actions[inert]>:not(:disabled){opacity:.5}list-page-layout .toolbar .ant-alert-action{margin-inline-start:auto}@media(max-width:767px){list-page-layout st.st__width-strict .ant-table-content>table{table-layout:fixed!important}list-page-layout .toolbar .ant-alert{flex-wrap:wrap;gap:4px}list-page-layout .toolbar .ant-alert-content{flex:1 1 min-content}}\n"] }]
        }], ctorParameters: () => [], propDecorators: { loading: [{ type: i0.Input, args: [{ isSignal: true, alias: "loading", required: false }] }], total: [{ type: i0.Input, args: [{ isSignal: true, alias: "total", required: false }] }], data: [{ type: i0.Input, args: [{ isSignal: true, alias: "data", required: false }] }], columns: [{ type: i0.Input, args: [{ isSignal: true, alias: "columns", required: false }] }], pi: [{ type: i0.Input, args: [{ isSignal: true, alias: "pi", required: false }] }], ps: [{ type: i0.Input, args: [{ isSignal: true, alias: "ps", required: false }] }], selection: [{ type: i0.Input, args: [{ isSignal: true, alias: "selection", required: false }] }], multiSort: [{ type: i0.Input, args: [{ isSignal: true, alias: "multiSort", required: false }] }], builtIn: [{ type: i0.ViewChild, args: [i0.forwardRef(() => STComponent), { isSignal: true }] }], projected: [{ type: i0.ContentChild, args: [i0.forwardRef(() => STComponent), { isSignal: true }] }], page: [{ type: i0.Input, args: [{ isSignal: true, alias: "page", required: false }] }], scroll: [{ type: i0.Input, args: [{ isSignal: true, alias: "scroll", required: false }] }], tableChange: [{ type: i0.Output, args: ["tableChange"] }], refresh: [{ type: i0.Output, args: ["refresh"] }] } });

class EditLoadErrorComponent {
    labels = inject(GEEX_I18N).Geex;
    showBack = input(true, ...(ngDevMode ? [{ debugName: "showBack" }] : []));
    retry = output();
    back = output();
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: EditLoadErrorComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: EditLoadErrorComponent, isStandalone: true, selector: "geex-edit-load-error", inputs: { showBack: { classPropertyName: "showBack", publicName: "showBack", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { retry: "retry", back: "back" }, ngImport: i0, template: `
    <nz-alert nzType="warning" nzShowIcon [nzMessage]="labels.editLoadFailed" [nzAction]="actions" />
    <ng-template #actions>
      <button type="button" nz-button nzType="link" (click)="retry.emit()">{{ labels.refresh }}</button>
      @if (showBack()) {
        <button type="button" nz-button nzType="link" (click)="back.emit()">{{ labels.back }}</button>
      }
    </ng-template>
  `, isInline: true, dependencies: [{ kind: "ngmodule", type: NzAlertModule }, { kind: "component", type: i2$2.NzAlertComponent, selector: "nz-alert", inputs: ["nzAction", "nzCloseText", "nzIconType", "nzMessage", "nzDescription", "nzType", "nzCloseable", "nzShowIcon", "nzBanner", "nzNoAnimation", "nzIcon"], outputs: ["nzOnClose"], exportAs: ["nzAlert"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: EditLoadErrorComponent, decorators: [{
            type: Component,
            args: [{
                    selector: "geex-edit-load-error",
                    standalone: true,
                    imports: [NzAlertModule, NzButtonModule],
                    template: `
    <nz-alert nzType="warning" nzShowIcon [nzMessage]="labels.editLoadFailed" [nzAction]="actions" />
    <ng-template #actions>
      <button type="button" nz-button nzType="link" (click)="retry.emit()">{{ labels.refresh }}</button>
      @if (showBack()) {
        <button type="button" nz-button nzType="link" (click)="back.emit()">{{ labels.back }}</button>
      }
    </ng-template>
  `,
                }]
        }], propDecorators: { showBack: [{ type: i0.Input, args: [{ isSignal: true, alias: "showBack", required: false }] }], retry: [{ type: i0.Output, args: ["retry"] }], back: [{ type: i0.Output, args: ["back"] }] } });

class GeexExceptionPageComponent {
    illustration = input.required(...(ngDevMode ? [{ debugName: "illustration" }] : []));
    heading = input.required(...(ngDevMode ? [{ debugName: "heading" }] : []));
    description = input.required(...(ngDevMode ? [{ debugName: "description" }] : []));
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexExceptionPageComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.1.0", version: "20.3.26", type: GeexExceptionPageComponent, isStandalone: true, selector: "geex-exception-page", inputs: { illustration: { classPropertyName: "illustration", publicName: "illustration", isSignal: true, isRequired: true, transformFunction: null }, heading: { classPropertyName: "heading", publicName: "heading", isSignal: true, isRequired: true, transformFunction: null }, description: { classPropertyName: "description", publicName: "description", isSignal: true, isRequired: true, transformFunction: null } }, ngImport: i0, template: `
    <nz-result [nzStatus]="illustration()">
      <div nz-result-title>
        <h1>{{ heading() }}</h1>
      </div>
      <div nz-result-subtitle>
        {{ description() }}
        <ng-content select="[context]" />
      </div>
      <div nz-result-extra>
        <div class="actions"><ng-content /></div>
      </div>
    </nz-result>
  `, isInline: true, styles: [":host{display:grid;min-height:100dvh;place-items:center;overflow-wrap:anywhere}nz-result{width:min(100%,40rem);min-width:0;padding:32px 16px}h1{margin:0 0 6px;font-size:24px;line-height:1.4;color:inherit;font-weight:600}.actions{display:flex;justify-content:center;gap:12px;flex-wrap:wrap;margin:0}\n"], dependencies: [{ kind: "ngmodule", type: NzResultModule }, { kind: "component", type: i1$4.NzResultComponent, selector: "nz-result", inputs: ["nzIcon", "nzTitle", "nzStatus", "nzSubTitle", "nzExtra"], exportAs: ["nzResult"] }, { kind: "directive", type: i1$4.NzResultExtraDirective, selector: "div[nz-result-extra]", exportAs: ["nzResultExtra"] }, { kind: "directive", type: i1$4.NzResultSubtitleDirective, selector: "div[nz-result-subtitle]", exportAs: ["nzResultSubtitle"] }, { kind: "directive", type: i1$4.NzResultTitleDirective, selector: "div[nz-result-title]", exportAs: ["nzResultTitle"] }], changeDetection: i0.ChangeDetectionStrategy.OnPush });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexExceptionPageComponent, decorators: [{
            type: Component,
            args: [{ selector: "geex-exception-page", standalone: true, imports: [NzResultModule], changeDetection: ChangeDetectionStrategy.OnPush, template: `
    <nz-result [nzStatus]="illustration()">
      <div nz-result-title>
        <h1>{{ heading() }}</h1>
      </div>
      <div nz-result-subtitle>
        {{ description() }}
        <ng-content select="[context]" />
      </div>
      <div nz-result-extra>
        <div class="actions"><ng-content /></div>
      </div>
    </nz-result>
  `, styles: [":host{display:grid;min-height:100dvh;place-items:center;overflow-wrap:anywhere}nz-result{width:min(100%,40rem);min-width:0;padding:32px 16px}h1{margin:0 0 6px;font-size:24px;line-height:1.4;color:inherit;font-weight:600}.actions{display:flex;justify-content:center;gap:12px;flex-wrap:wrap;margin:0}\n"] }]
        }], propDecorators: { illustration: [{ type: i0.Input, args: [{ isSignal: true, alias: "illustration", required: true }] }], heading: [{ type: i0.Input, args: [{ isSignal: true, alias: "heading", required: true }] }], description: [{ type: i0.Input, args: [{ isSignal: true, alias: "description", required: true }] }] } });

const GEEX_EXCEPTION_403_PROFILE_PATH = new InjectionToken("GEEX_EXCEPTION_403_PROFILE_PATH", {
    providedIn: "root",
    factory: () => "/identity/me",
});
const GEEX_EXCEPTION_403_PROFILE_LABEL = new InjectionToken("GEEX_EXCEPTION_403_PROFILE_LABEL");
const GEEX_EXCEPTION_LOGIN_PATH = new InjectionToken("GEEX_EXCEPTION_LOGIN_PATH", {
    providedIn: "root",
    factory: () => "/authentication/login",
});

class ForbiddenPage {
    oauth = inject(OAuthService);
    signedIn = this.oauth.hasValidAccessToken() && inject(Geex).authentication?.user() != null;
    profilePath = inject(GEEX_EXCEPTION_403_PROFILE_PATH);
    profileLabel = inject(GEEX_EXCEPTION_403_PROFILE_LABEL, { optional: true });
    i18n = inject(GEEX_I18N);
    get labels() { return this.i18n.Geex.exception; }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ForbiddenPage, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: ForbiddenPage, isStandalone: true, selector: "ng-component", ngImport: i0, template: `
    <geex-exception-page illustration="403" [heading]="labels.forbidden" [description]="labels.forbiddenHint">
      @if (signedIn) {
        <a nz-button nzType="primary" [routerLink]="profilePath">{{ profileLabel ?? labels.profile }}</a>
      }
      <button type="button" nz-button [nzType]="signedIn ? 'default' : 'primary'" (click)="oauth.logOut()">
        {{ labels.switchAccount }}
      </button>
    </geex-exception-page>
  `, isInline: true, dependencies: [{ kind: "component", type: GeexExceptionPageComponent, selector: "geex-exception-page", inputs: ["illustration", "heading", "description"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "directive", type: i3.NzWaveDirective, selector: "[nz-wave],button[nz-button]:not([nzType=\"link\"]):not([nzType=\"text\"])", inputs: ["nzWaveExtraNode"], exportAs: ["nzWave"] }, { kind: "directive", type: RouterLink, selector: "[routerLink]", inputs: ["target", "queryParams", "fragment", "queryParamsHandling", "state", "info", "relativeTo", "preserveFragment", "skipLocationChange", "replaceUrl", "routerLink"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ForbiddenPage, decorators: [{
            type: Component,
            args: [{
                    imports: [GeexExceptionPageComponent, NzButtonModule, RouterLink],
                    template: `
    <geex-exception-page illustration="403" [heading]="labels.forbidden" [description]="labels.forbiddenHint">
      @if (signedIn) {
        <a nz-button nzType="primary" [routerLink]="profilePath">{{ profileLabel ?? labels.profile }}</a>
      }
      <button type="button" nz-button [nzType]="signedIn ? 'default' : 'primary'" (click)="oauth.logOut()">
        {{ labels.switchAccount }}
      </button>
    </geex-exception-page>
  `,
                }]
        }] });
class NotFoundPage {
    i18n = inject(GEEX_I18N);
    get labels() { return this.i18n.Geex.exception; }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: NotFoundPage, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "14.0.0", version: "20.3.26", type: NotFoundPage, isStandalone: true, selector: "ng-component", ngImport: i0, template: `
    <geex-exception-page illustration="404" [heading]="labels.notFound" [description]="labels.notFoundHint">
      <a nz-button nzType="primary" routerLink="/">{{ labels.home }}</a>
    </geex-exception-page>
  `, isInline: true, dependencies: [{ kind: "component", type: GeexExceptionPageComponent, selector: "geex-exception-page", inputs: ["illustration", "heading", "description"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "directive", type: RouterLink, selector: "[routerLink]", inputs: ["target", "queryParams", "fragment", "queryParamsHandling", "state", "info", "relativeTo", "preserveFragment", "skipLocationChange", "replaceUrl", "routerLink"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: NotFoundPage, decorators: [{
            type: Component,
            args: [{
                    imports: [GeexExceptionPageComponent, NzButtonModule, RouterLink],
                    template: `
    <geex-exception-page illustration="404" [heading]="labels.notFound" [description]="labels.notFoundHint">
      <a nz-button nzType="primary" routerLink="/">{{ labels.home }}</a>
    </geex-exception-page>
  `,
                }]
        }] });
class ServerErrorPage {
    i18n = inject(GEEX_I18N);
    get labels() { return this.i18n.Geex.exception; }
    retryUrl = inject(GeexStartupService).startupRetryUrl;
    // The failure may precede session initialization. Both actions need a fresh bootstrap.
    retry(target) {
        location.replace(target);
    }
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ServerErrorPage, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: ServerErrorPage, isStandalone: true, selector: "ng-component", ngImport: i0, template: `
    <geex-exception-page illustration="500" [heading]="labels.serverError" [description]="labels.serverErrorHint">
      @if (retryUrl) {
        <button type="button" nz-button nzType="primary" (click)="retry(retryUrl)">{{ labels.retry }}</button>
      }
      <a nz-button [nzType]="retryUrl ? 'default' : 'primary'" href="/">{{ labels.home }}</a>
    </geex-exception-page>
  `, isInline: true, dependencies: [{ kind: "component", type: GeexExceptionPageComponent, selector: "geex-exception-page", inputs: ["illustration", "heading", "description"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "directive", type: i3.NzWaveDirective, selector: "[nz-wave],button[nz-button]:not([nzType=\"link\"]):not([nzType=\"text\"])", inputs: ["nzWaveExtraNode"], exportAs: ["nzWave"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: ServerErrorPage, decorators: [{
            type: Component,
            args: [{
                    imports: [GeexExceptionPageComponent, NzButtonModule],
                    template: `
    <geex-exception-page illustration="500" [heading]="labels.serverError" [description]="labels.serverErrorHint">
      @if (retryUrl) {
        <button type="button" nz-button nzType="primary" (click)="retry(retryUrl)">{{ labels.retry }}</button>
      }
      <a nz-button [nzType]="retryUrl ? 'default' : 'primary'" href="/">{{ labels.home }}</a>
    </geex-exception-page>
  `,
                }]
        }] });
const geexExceptionRoutes = [
    { path: "403", component: ForbiddenPage },
    { path: "404", component: NotFoundPage },
    { path: "500", component: ServerErrorPage },
];

class DetailPageLayoutComponent extends GeexPageLayout {
    heading = viewChild.required(GeexPageHeaderComponent, { read: (ElementRef) });
    constructor() {
        super();
        const host = inject(ElementRef).nativeElement;
        const destroy = inject(DestroyRef);
        // The title, actions and metadata can wrap independently of the viewport.
        afterNextRender(() => {
            destroy.onDestroy(observeBlockSize(this.heading().nativeElement, height => {
                host.style.setProperty("--geex-header-height", `${height}px`);
            }));
        });
    }
    showBack = input(true, ...(ngDevMode ? [{ debugName: "showBack" }] : []));
    backText = input(...(ngDevMode ? [undefined, { debugName: "backText" }] : []));
    back = output();
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: DetailPageLayoutComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.2.0", version: "20.3.26", type: DetailPageLayoutComponent, isStandalone: true, selector: "detail-page-layout", inputs: { showBack: { classPropertyName: "showBack", publicName: "showBack", isSignal: true, isRequired: false, transformFunction: null }, backText: { classPropertyName: "backText", publicName: "backText", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { back: "back" }, viewQueries: [{ propertyName: "heading", first: true, predicate: GeexPageHeaderComponent, descendants: true, read: ElementRef, isSignal: true }], usesInheritance: true, ngImport: i0, template: `
    <geex-page-header pageType="detail" [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backText]="backText()" (back)="back.emit()" />
    <div class="detail" data-geex-region="页体">
      <div class="main" data-geex-region="页体.主要内容区域"><ng-content /></div>
      <aside data-geex-region="页体.右侧浮动内容区域"><ng-content select="[sidebar]" /></aside>
    </div>
  `, isInline: true, styles: [":host{display:block}.detail{--gap: var(--geex-panel-gap, 12px);--side-top: var(--geex-sticky-top, var(--gap));display:flex;gap:var(--gap);align-items:flex-start}.main{flex:1;min-width:0;overflow-wrap:anywhere}aside{width:clamp(248px,24%,320px);position:sticky;top:var(--side-top);max-height:calc(100dvh - var(--side-top) - var(--gap));overflow:auto;overflow-wrap:anywhere}@media(min-width:961px)and (min-height:600px){.detail{--side-top: calc(var(--geex-sticky-top, 0px) + var(--geex-header-height, 0px) + var(--gap))}}aside:empty{display:none}@media(max-width:960px){.detail{display:block}aside{width:auto;position:static;margin-top:var(--gap);max-height:none}}\n"], dependencies: [{ kind: "component", type: GeexPageHeaderComponent, selector: "geex-page-header", inputs: ["title", "pageType", "parentUrl", "recordName", "recordUrl", "tags", "action", "info", "tab", "showBack", "backDisabled", "backText"], outputs: ["back"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: DetailPageLayoutComponent, decorators: [{
            type: Component,
            args: [{ selector: "detail-page-layout", standalone: true, imports: [GeexPageHeaderComponent], template: `
    <geex-page-header pageType="detail" [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backText]="backText()" (back)="back.emit()" />
    <div class="detail" data-geex-region="页体">
      <div class="main" data-geex-region="页体.主要内容区域"><ng-content /></div>
      <aside data-geex-region="页体.右侧浮动内容区域"><ng-content select="[sidebar]" /></aside>
    </div>
  `, styles: [":host{display:block}.detail{--gap: var(--geex-panel-gap, 12px);--side-top: var(--geex-sticky-top, var(--gap));display:flex;gap:var(--gap);align-items:flex-start}.main{flex:1;min-width:0;overflow-wrap:anywhere}aside{width:clamp(248px,24%,320px);position:sticky;top:var(--side-top);max-height:calc(100dvh - var(--side-top) - var(--gap));overflow:auto;overflow-wrap:anywhere}@media(min-width:961px)and (min-height:600px){.detail{--side-top: calc(var(--geex-sticky-top, 0px) + var(--geex-header-height, 0px) + var(--gap))}}aside:empty{display:none}@media(max-width:960px){.detail{display:block}aside{width:auto;position:static;margin-top:var(--gap);max-height:none}}\n"] }]
        }], ctorParameters: () => [], propDecorators: { heading: [{ type: i0.ViewChild, args: [i0.forwardRef(() => GeexPageHeaderComponent), { ...{ read: (ElementRef) }, isSignal: true }] }], showBack: [{ type: i0.Input, args: [{ isSignal: true, alias: "showBack", required: false }] }], backText: [{ type: i0.Input, args: [{ isSignal: true, alias: "backText", required: false }] }], back: [{ type: i0.Output, args: ["back"] }] } });

/** Place inside the owning inline form so both rows share submission and reset. */
class GeexFilterBarComponent {
    resetFilters = output();
    summary = input([], ...(ngDevMode ? [{ debugName: "summary" }] : []));
    labels = inject(GEEX_I18N);
    expanded = signal(false, ...(ngDevMode ? [{ debugName: "expanded" }] : []));
    extended = contentChild("extendedFilters", ...(ngDevMode ? [{ debugName: "extended" }] : []));
    static ɵfac = i0.ɵɵngDeclareFactory({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexFilterBarComponent, deps: [], target: i0.ɵɵFactoryTarget.Component });
    static ɵcmp = i0.ɵɵngDeclareComponent({ minVersion: "17.0.0", version: "20.3.26", type: GeexFilterBarComponent, isStandalone: true, selector: "geex-filter-bar", inputs: { summary: { classPropertyName: "summary", publicName: "summary", isSignal: true, isRequired: false, transformFunction: null } }, outputs: { resetFilters: "resetFilters" }, queries: [{ propertyName: "extended", first: true, predicate: ["extendedFilters"], descendants: true, isSignal: true }], ngImport: i0, template: `
    <ng-content />
    <div class="actions" data-geex-region="页头.筛选栏.交互区域">
      <ng-content select="[filterActions]">
        <button nz-button nzType="primary" type="submit"><i nz-icon nzType="search"></i>{{ labels.Geex.query }}</button>
        <button nz-button type="button" (click)="resetFilters.emit()">{{ labels.Geex.resetFilters }}</button>
      </ng-content>
      @if (extended()) {
        <button nz-button nzType="link" type="button" nz-tooltip [nzTooltipTitle]="expanded() ? null : summary().join(' / ') || null"
          [attr.aria-expanded]="expanded()" (click)="expanded.set(!expanded())">
          {{ expanded() ? labels.Geex.collapseFilters : labels.Geex.expandFilters }}
          @if (!expanded() && summary().length) {
            ({{ labels.Geex.activeFilters.replace('{count}', '' + summary().length) }})
          }
          <i nz-icon [nzType]="expanded() ? 'up' : 'down'"></i>
        </button>
      }
    </div>
    @if (extended()) {
      <div class="extended" data-geex-region="页头.筛选栏.扩展筛选栏" [hidden]="!expanded()">
        <ng-container [ngTemplateOutlet]="extended()" />
      </div>
    }
  `, isInline: true, styles: [":host,.extended,.actions{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px}:host{width:100%;min-width:0}.extended{flex-basis:100%}.extended[hidden]{display:none}.actions{gap:8px}\n"], dependencies: [{ kind: "directive", type: NgTemplateOutlet, selector: "[ngTemplateOutlet]", inputs: ["ngTemplateOutletContext", "ngTemplateOutlet", "ngTemplateOutletInjector"] }, { kind: "ngmodule", type: NzButtonModule }, { kind: "component", type: i1$1.NzButtonComponent, selector: "button[nz-button], a[nz-button]", inputs: ["nzBlock", "nzGhost", "nzSearch", "nzLoading", "nzDanger", "disabled", "tabIndex", "nzType", "nzShape", "nzSize"], exportAs: ["nzButton"] }, { kind: "directive", type: i2$1.ɵNzTransitionPatchDirective, selector: "[nz-button], [nz-icon], nz-icon, [nz-menu-item], [nz-submenu], nz-select-top-control, nz-select-placeholder, nz-input-group", inputs: ["hidden"] }, { kind: "directive", type: i3.NzWaveDirective, selector: "[nz-wave],button[nz-button]:not([nzType=\"link\"]):not([nzType=\"text\"])", inputs: ["nzWaveExtraNode"], exportAs: ["nzWave"] }, { kind: "ngmodule", type: NzIconModule }, { kind: "directive", type: i6.NzIconDirective, selector: "nz-icon,[nz-icon]", inputs: ["nzSpin", "nzRotate", "nzType", "nzTheme", "nzTwotoneColor", "nzIconfont"], exportAs: ["nzIcon"] }, { kind: "ngmodule", type: NzToolTipModule }, { kind: "directive", type: i8.NzTooltipDirective, selector: "[nz-tooltip]", inputs: ["nzTooltipTitle", "nzTooltipTitleContext", "nz-tooltip", "nzTooltipTrigger", "nzTooltipPlacement", "nzTooltipOrigin", "nzTooltipVisible", "nzTooltipMouseEnterDelay", "nzTooltipMouseLeaveDelay", "nzTooltipOverlayClassName", "nzTooltipOverlayStyle", "nzTooltipArrowPointAtCenter", "cdkConnectedOverlayPush", "nzTooltipColor"], outputs: ["nzTooltipVisibleChange"], exportAs: ["nzTooltip"] }] });
}
i0.ɵɵngDeclareClassMetadata({ minVersion: "12.0.0", version: "20.3.26", ngImport: i0, type: GeexFilterBarComponent, decorators: [{
            type: Component,
            args: [{ selector: "geex-filter-bar", standalone: true, imports: [NgTemplateOutlet, NzButtonModule, NzIconModule, NzToolTipModule], template: `
    <ng-content />
    <div class="actions" data-geex-region="页头.筛选栏.交互区域">
      <ng-content select="[filterActions]">
        <button nz-button nzType="primary" type="submit"><i nz-icon nzType="search"></i>{{ labels.Geex.query }}</button>
        <button nz-button type="button" (click)="resetFilters.emit()">{{ labels.Geex.resetFilters }}</button>
      </ng-content>
      @if (extended()) {
        <button nz-button nzType="link" type="button" nz-tooltip [nzTooltipTitle]="expanded() ? null : summary().join(' / ') || null"
          [attr.aria-expanded]="expanded()" (click)="expanded.set(!expanded())">
          {{ expanded() ? labels.Geex.collapseFilters : labels.Geex.expandFilters }}
          @if (!expanded() && summary().length) {
            ({{ labels.Geex.activeFilters.replace('{count}', '' + summary().length) }})
          }
          <i nz-icon [nzType]="expanded() ? 'up' : 'down'"></i>
        </button>
      }
    </div>
    @if (extended()) {
      <div class="extended" data-geex-region="页头.筛选栏.扩展筛选栏" [hidden]="!expanded()">
        <ng-container [ngTemplateOutlet]="extended()" />
      </div>
    }
  `, styles: [":host,.extended,.actions{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px}:host{width:100%;min-width:0}.extended{flex-basis:100%}.extended[hidden]{display:none}.actions{gap:8px}\n"] }]
        }], propDecorators: { resetFilters: [{ type: i0.Output, args: ["resetFilters"] }], summary: [{ type: i0.Input, args: [{ isSignal: true, alias: "summary", required: false }] }], extended: [{ type: i0.ContentChild, args: ["extendedFilters", { isSignal: true }] }] } });

function matching(items, predicate) {
    return new List(predicate ? items.filter(predicate) : items);
}
function orDefault(query) {
    return function (input, fallback) {
        if (typeof input === "function") {
            const matches = matching(this, input);
            return matches.any() ? matches[query]() : fallback;
        }
        if (this.length)
            return new List(this)[query]();
        return input === undefined ? fallback : input;
    };
}
Array.prototype.first = function first(predicate) {
    return matching(this, predicate).first();
};
Array.prototype.last = function last(predicate) {
    return matching(this, predicate).last();
};
Array.prototype.single = function single(predicate) {
    return matching(this, predicate).single();
};
Array.prototype.firstOrDefault = orDefault("first");
Array.prototype.lastOrDefault = orDefault("last");
Array.prototype.singleOrDefault = orDefault("single");
// A sort result owns its comparator. Separate branches must not reorder each other or their input.
const sortRules = new WeakMap();
function byKey(key, direction) {
    return (left, right) => {
        const a = key(left);
        const b = key(right);
        return a < b ? -direction : a > b ? direction : 0;
    };
}
function ordered(items, compare, secondary = false) {
    const previous = secondary ? sortRules.get(items) : undefined;
    const rule = previous ? (a, b) => previous(a, b) || compare(a, b) : compare;
    const result = items.slice().sort(rule);
    sortRules.set(result, rule);
    return result;
}
Array.prototype.orderBy = function orderBy(key, comparer) {
    return ordered(this, comparer ?? byKey(key, 1));
};
Array.prototype.orderByDescending = function orderByDescending(key, comparer) {
    return ordered(this, comparer ?? byKey(key, -1));
};
Array.prototype.thenBy = function thenBy(key) {
    return ordered(this, byKey(key, 1), true);
};
Array.prototype.thenByDescending = function thenByDescending(key) {
    return ordered(this, byKey(key, -1), true);
};
Array.prototype.add = function add(element) {
    this.push(element);
};
Array.prototype.clear = function clear() {
    this.length = 0;
};
Array.prototype.addRange = function addRange(elements) {
    new List(this).addRange(elements);
};
Array.prototype.aggregate = function aggregate(accumulator, initialValue) {
    return new List(this).aggregate(accumulator, initialValue);
};
Array.prototype.all = function all(predicate) {
    return this.every(predicate);
};
Array.prototype.any = function any(predicate) {
    return this !== undefined && (predicate ? this.some(predicate) : this.length > 0);
};
Array.prototype.sum = function sum(transform) {
    return this.reduce((total, value, index) => total + (transform ? transform(value, index, this) : Number(value)), 0);
};
Array.prototype.average = function average(transform) {
    return this.sum(transform) / this.length;
};
Array.prototype.contains = function contains(element) {
    return new List(this).contains(element);
};
Array.prototype.count = function count(predicate) {
    return predicate ? this.filter(predicate).length : this.length;
};
Array.prototype.defaultIfEmpty = function defaultIfEmpty(defaultValue) {
    return new List(this).defaultIfEmpty(defaultValue).toArray();
};
Array.prototype.distinct = function distinct() {
    return new List(this).distinct().toArray();
};
Array.prototype.distinctBy = function distinctBy(keySelector) {
    return new List(this).distinctBy(keySelector).toArray();
};
Array.prototype.elementAt = function elementAt(index) {
    return new List(this).elementAt(index);
};
Array.prototype.elementAtOrDefault = function elementAtOrDefault(index) {
    return this?.[index];
};
Array.prototype.except = function except(source) {
    return new List(this).except(new List(source)).toArray();
};
Array.prototype.groupBy = function groupBy(grouper, mapper) {
    return new List(this).groupBy(grouper, mapper);
};
Array.prototype.groupJoin = function groupJoin(list, key1, key2, result) {
    return new List(this).groupJoin(list, key1, key2, result).toArray();
};
Array.prototype.insert = function insert(index, element) {
    return new List(this).insert(index, element);
};
Array.prototype.intersect = function intersect(source) {
    return new List(this).intersect(new List(source)).toArray();
};
Array.prototype.linqJoin = function linqJoin(list, key1, key2, result) {
    return new List(this).join(list, key1, key2, result).toArray();
};
Array.prototype.max = function max(selector) {
    const list = new List(this);
    return selector ? list.max(selector) : list.max();
};
Array.prototype.min = function min(selector) {
    const list = new List(this);
    return selector ? list.min(selector) : list.min();
};
Array.prototype.ofType = function ofType($type) {
    return new List(this).ofType($type);
};
Array.prototype.remove = function remove(element) {
    return new List(this).remove(element);
};
Array.prototype.removeAll = function removeAll(predicate) {
    return new List(this).removeAll(predicate).toArray();
};
Array.prototype.removeAt = function removeAt(index) {
    new List(this).removeAt(index);
};
Array.prototype.selectMany = function selectMany(selector) {
    return this.flatMap(selector);
};
Array.prototype.sequenceEqual = function sequenceEqual(list) {
    if (this.length !== list?.length)
        return false;
    for (let i = 0; i < this.length; i++) {
        if (this[i] !== list[i])
            return false;
    }
    return true;
};
Array.prototype.skip = function skip(amount) {
    return new List(this).skip(amount).toArray();
};
Array.prototype.skipWhile = function skipWhile(predicate) {
    return new List(this).skipWhile(predicate).toArray();
};
Array.prototype.take = function take(amount) {
    return new List(this).take(amount).toArray();
};
Array.prototype.takeWhile = function takeWhile(predicate) {
    return new List(this).takeWhile(predicate).toArray();
};
Array.prototype.toLookup = function toLookup(keySelector, elementSelector) {
    return new List(this).toLookup(keySelector, elementSelector);
};
Array.prototype.union = function union(list) {
    return new List(this).union(new List(list)).toArray();
};
Array.prototype.where = function where(predicate) {
    return this.filter(predicate);
};
Array.prototype.toArray = function toArray() {
    return this;
};
Array.prototype.zip = function zip(list, result) {
    return new List(this).zip(new List(list), result).toArray();
};

String.prototype.contains = function (value) {
    return this.indexOf(value) >= 0;
};

function deepSignal(initialValue, options) {
    const result = toDeepSignal(signal(initialValue, options));
    return result;
}
function toDeepSignal(source) {
    const value = untracked(() => source());
    if (!isRecord$1(value)) {
        return source;
    }
    if ("set" in source && typeof source.set === "function") {
        return new Proxy(source, {
            get(target, prop) {
                if (!(prop in value) && prop in target) {
                    return target[prop];
                }
                if (isSignal(target[prop])) {
                    Object.defineProperty(target, prop, {
                        value: computed(() => target()[prop]),
                        configurable: true,
                    });
                }
                if (target[prop] == undefined) {
                    return signal(target[prop]);
                }
                return toDeepSignal(target[prop]);
            },
            set(target, prop, value) {
                if (isSignal(target[prop])) {
                    target[prop].set(value);
                }
                else {
                    target[prop] = value;
                }
                return true;
            },
        });
    }
    return new Proxy(signal, {
        get(target, prop) {
            if (!(prop in value) && prop in target) {
                return target[prop];
            }
            if (!isSignal(target[prop])) {
                Object.defineProperty(target, prop, {
                    value: computed(() => target()[prop]),
                    configurable: true,
                });
            }
            return toDeepSignal(target[prop]);
        },
    });
}
function isRecord$1(value) {
    return value?.constructor === Object;
}
function toDebounced(sourceSignal, debounceTimeInMs = 0) {
    const debounceSignal = signal(sourceSignal(), ...(ngDevMode ? [{ debugName: "debounceSignal" }] : []));
    effect(onCleanup => {
        const value = sourceSignal();
        const timeout = setTimeout(() => debounceSignal.set(value), debounceTimeInMs);
        onCleanup(() => clearTimeout(timeout));
    }, {});
    return debounceSignal;
}
const signal1 = signal(null, ...(ngDevMode ? [{ debugName: "signal1" }] : []));
const signalProto = Object.getPrototypeOf(signal1);
signalProto["toDebounced"] = function (debounceTimeInMs = 0) {
    return toDebounced(this, debounceTimeInMs);
};
signalProto["toDeepSignal"] = function () {
    return toDeepSignal(this);
};
function toObservable(sourceSignal) {
    return of(sourceSignal());
}
signalProto["toObservable"] = function () {
    return toObservable(this);
};
function computedAsync(computation) {
    const resultSignal = signal(null, ...(ngDevMode ? [{ debugName: "resultSignal" }] : []));
    effect(async () => {
        const result = computation();
        const unwrappedResult = await (isObservable(result) ? firstValueFrom(result, { defaultValue: null }) : result);
        resultSignal.set(unwrappedResult);
    }, {});
    return resultSignal.asReadonly();
}

Observable.prototype.lastValuePromise = function () {
    return lastValueFrom(this);
};
Observable.prototype.firstValuePromise = function () {
    return firstValueFrom(this);
};
Observable.prototype.toSignal = function (options) {
    if (options?.deep) {
        return toSignal(this, options).toDeepSignal();
    }
    return toSignal(this, options);
};
Observable.prototype.pipeMap = function (project) {
    return this.pipe(map$1(project));
};
Observable.prototype.pipeSwitchMap = function (project) {
    return this.pipe(switchMap(project));
};
Observable.prototype.pipeFilter = function (predicate) {
    return this.pipe(filter(predicate));
};

function getResolvedUrl() {
    return this["_routerState"].url;
}
function getConfiguredUrl() {
    return `/${this.pathFromRoot
        .filter(v => v.routeConfig)
        .map(v => v.routeConfig.path)
        .where(x => x != "")
        .join("/")}`;
}
function getDeepestRouteConfig() {
    let currentRoute = this;
    while (currentRoute.firstChild) {
        currentRoute = currentRoute.firstChild;
    }
    return currentRoute.routeConfig;
}
ActivatedRouteSnapshot.prototype.getResolvedUrl = getResolvedUrl;
ActivatedRouteSnapshot.prototype.getConfiguredUrl = getConfiguredUrl;
ActivatedRouteSnapshot.prototype.getDeepestRouteConfig = getDeepestRouteConfig;
Object.defineProperty(Router.prototype, "navigationReload", {
    value: signal(undefined),
    writable: false,
});
function transformObjectToForm(fb, obj, options) {
    if (obj instanceof Object && !(obj instanceof Date)) {
        const result = {};
        for (const key in obj) {
            if (obj.hasOwnProperty(key)) {
                if (obj[key] instanceof AbstractControl) {
                    result[key] = obj[key];
                    continue;
                }
                if (obj[key] instanceof Object && !(obj[key] instanceof Array)) {
                    result[key] = transformObjectToForm(fb, obj[key], options);
                }
                else if (obj[key] instanceof Array) {
                    result[key] = fb.array(obj[key].map(item => transformObjectToForm(fb, item, options)), options);
                }
                else {
                    result[key] = new FormControl(obj[key], options);
                }
            }
        }
        return fb.group(result, options);
    }
    else {
        return obj;
    }
}
FormBuilder.prototype.build = function (controls, options) {
    return withChanges(transformObjectToForm(this, controls, options ?? {}));
};

function exportAll(opt) {
    return this.$exportData.firstValuePromise().then(x => this.export(deepCopy(x), opt));
}
STComponent.prototype.exportAll = exportAll;

if (!Object.hasOwnProperty("fromEntries")) {
    Object.fromEntries = function fromEntries(iterable) {
        return [...iterable].reduce((obj, [key, val]) => {
            obj[String(key)] = val;
            return obj;
        }, {});
    };
}
Date.prototype.add = function (value) {
    let result = this;
    if (value.years) {
        result = addYears(result, value.years);
    }
    if (value.months) {
        result = addMonths(result, value.months);
    }
    if (value.weeks) {
        result = addWeeks(result, value.weeks);
    }
    if (value.days) {
        result = addDays(result, value.days);
    }
    if (value.hours) {
        result = addHours(result, value.hours);
    }
    if (value.minutes) {
        result = addMinutes(result, value.minutes);
    }
    if (value.seconds) {
        result = addSeconds(result, value.seconds);
    }
    if (value.milliseconds) {
        result = addMilliseconds(result, value.milliseconds);
    }
    return result;
};
Date.prototype.format = function (format) {
    const yyyy = this.getFullYear().toString();
    format = format.replace(/yyyy/g, yyyy);
    const MM = (this.getMonth() + 1).toString();
    format = format.replace(/MM/g, MM[1] ? MM : `0${MM[0]}`);
    const dd = this.getDate().toString();
    format = format.replace(/dd/g, dd[1] ? dd : `0${dd[0]}`);
    const HH = this.getHours().toString();
    format = format.replace(/HH/g, HH[1] ? HH : `0${HH[0]}`);
    const mm = this.getMinutes().toString();
    format = format.replace(/mm/g, mm[1] ? mm : `0${mm[0]}`);
    const ss = this.getSeconds().toString();
    format = format.replace(/ss/g, ss[1] ? ss : `0${ss[0]}`);
    return format;
};
Date.prototype.getTotalMonth = function () {
    return this.getFullYear() * 12 + this.getMonth() + 1;
};
function extract(object, properties) {
    const result = {};
    for (const property of Object.keys(properties)) {
        result[property] = object[property];
    }
    return result;
}
window["extract"] = extract;
const legacyTrimEnd = String.prototype.trimEnd;
String.prototype.trimEnd = function trimEnd(strToTrim) {
    if (strToTrim == undefined) {
        return legacyTrimEnd.bind(this)();
    }
    return this.replace(new RegExp(`${strToTrim}$`), "");
};
Number.prototype.hasFlag = function hasFlag(...flags) {
    return flags.all(flag => flag !== undefined && (this.valueOf() & flag) == flag);
};
Number.prototype.hasNoFlag = function hasNoFlag(...flags) {
    return flags.all(flag => flag !== undefined && (this.valueOf() & flag) == 0);
};
const flatMapDeep = function (iteratee) {
    if (!this || this.length == 0) {
        return [];
    }
    return this.concat(_.flatten(this.map(iteratee).filter(x => x != undefined)).flatMapDeep(iteratee));
};
Array.prototype.flatMapDeep = flatMapDeep;
const range = (start, end) => Array.from({ length: end - start }, (v, k) => k + start);
Array.range = range;
function assertIsDefined(val) {
    if (val === undefined || val === null) {
        throw new Error(`Expected 'val' to be defined, but received ${val}`);
    }
}
function assertIsArray(val) {
    if (!Array.isArray(val)) {
        throw new Error(`Expected 'val' to be defined, but received ${val}`);
    }
}
function assert(_val) { }
function assertIsNotArray(val) {
    if (Array.isArray(val)) {
        throw new Error(`Expected 'val' to be defined, but received ${val}`);
    }
}
function deepProxy(obj, callback) {
    if (obj === null ||
        obj === undefined ||
        obj instanceof String ||
        obj instanceof Date ||
        obj instanceof Number ||
        obj instanceof Function) {
        return obj;
    }
    if (typeof obj === "object") {
        for (const key in obj) {
            if (typeof obj[key] === "object") {
                obj[key] = deepProxy(obj[key], callback);
            }
        }
    }
    return new Proxy(obj, {
        set: (target, key, value, receiver) => {
            if (typeof value === "object") {
                value = deepProxy(value, callback);
            }
            let cbType = target[key] == undefined ? "create" : "modify";
            if (target[key] === value) {
                cbType = "assignment";
            }
            if (!(Array.isArray(target) && key === "length")) {
                callback(cbType, { target, key, value });
            }
            return Reflect.set(target, key, value, receiver);
        },
        deleteProperty: (target, key) => {
            callback("delete", { target, key, value: undefined });
            return Reflect.deleteProperty(target, key);
        },
    });
}
function isRecord(value) {
    return typeof value === "object" && value !== null && !Array.isArray(value) && Object.keys(value).every(key => typeof key === "string");
}

/// <reference path="../shims.d.ts" />
function computeChecksumMd5() {
    return new Promise((resolve, reject) => {
        const chunkSize = 2097152;
        const spark = new SparkMD5.ArrayBuffer();
        const fileReader = new FileReader();
        let cursor = 0;
        fileReader.onerror = () => {
            reject("MD5 computation failed - error reading the file");
        };
        const processChunk = (chunkStart) => {
            const chunkEnd = Math.min(this.size, chunkStart + chunkSize);
            fileReader.readAsArrayBuffer(this.slice(chunkStart, chunkEnd));
        };
        fileReader.onload = (e) => {
            spark.append(e.target.result);
            cursor += chunkSize;
            if (cursor < this.size) {
                processChunk(cursor);
            }
            else {
                resolve(spark.end());
            }
        };
        processChunk(0);
    });
}
Blob.prototype.computeChecksumMd5 = computeChecksumMd5;

function provideGeexExtensions() {
    // side-effect imports above run when this module is loaded
}

const GEEX_MOBILE_PATH_SUFFIX = new InjectionToken("GEEX_MOBILE_PATH_SUFFIX", {
    providedIn: "root",
    factory: () => "/query",
});

/**
 * Expose package `geex` on globalThis/window via a live getter.
 * Must not copy the value at bind time — `geex` is only assigned inside `configGeex`.
 */
function bindGeexGlobal() {
    const bind = (target) => {
        Reflect.deleteProperty(target, "geex");
        Object.defineProperty(target, "geex", {
            configurable: true,
            enumerable: true,
            get: () => geex,
        });
    };
    if (typeof globalThis !== "undefined") {
        bind(globalThis);
    }
    if (typeof window !== "undefined") {
        bind(window);
    }
}

/**
 * Generated bundle index. Do not edit.
 */

export { BusinessComponentBase, DebuggerBlockerService, DetailPageLayoutComponent, EditLoadErrorComponent, EditPageLayoutComponent, ExtensionModule, GEEX_AFTER_LOGIN_NAVIGATE, GEEX_API_BASE_URL, GEEX_APOLLO_CACHE, GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS, GEEX_APP_MENU_SETTING, GEEX_APP_NAME_SETTING, GEEX_APP_PERMISSION, GEEX_BLOCK_DEBUGGER, GEEX_CANCEL_AUTHENTICATION_DOCUMENT, GEEX_DEFAULT_HTTP_STATUS_MESSAGES, GEEX_DEFAULT_MENUS, GEEX_EXCEPTION_403_PROFILE_LABEL, GEEX_EXCEPTION_403_PROFILE_PATH, GEEX_EXCEPTION_500_PATH, GEEX_EXCEPTION_LOGIN_PATH, GEEX_HTTP_STATUS_MESSAGES, GEEX_I18N, GEEX_I18N_PACKS, GEEX_I18N_SERVICE, GEEX_LOCALIZATION_DATA_SETTING, GEEX_LOCALIZATION_LANGUAGE_SETTING, GEEX_LOGIN_PATH, GEEX_MENU_CONTRIBUTIONS, GEEX_MOBILE_PATH_SUFFIX, GEEX_MODULE_CONTRIBUTIONS, GEEX_PROFILE_LABEL, GEEX_PROFILE_PATH, GEEX_SESSION_TERMINATED_COPY, GEEX_STARTUP_OPTIONS, GEEX_SUPER_ADMIN_USER_ID, GEEX_TAB_DEFAULTS, Geex, GeexAuthLogin, GeexAuthLogout, GeexDataChanges, GeexEditConflict, GeexExceptionPageComponent, GeexFieldTextDirective, GeexFilterBarComponent, GeexHttpInterceptor, GeexI18nService, GeexListSelection, GeexModuleActivation, GeexMutation, GeexOAuthStorage, GeexPageHeaderComponent, GeexReuseTabService, GeexReuseTabStrategy, GeexRouter, GeexStartupService, GeexSubscriptionConnection, GeexTabMenuDirective, GeexTabPolicy, GeexTabService, GeexTabsDirective, GeexTranslateLoader, I18N, ListPageLayoutComponent, ListPageParams, ModalComponentBase, RECONCILED_CREATE, RoutedComponent, RoutedEditComponent, RoutedListComponent, SILENT_REQUEST, SilentApollo, TreeTableComponentBase, applyEnvironmentOverrides, assert, assertIsArray, assertIsDefined, assertIsNotArray, bindGeexGlobal, canLeaveGeexEdit, canLeaveGeexForms, cancelAuthenticationMutation, changedFields, computedAsync, configGeex, confirmDiscard, createGeexGraphqlErrorLink, createGeexHttpApolloOptions, createGeexInMemoryCache, createGeexSilentContextLink, createGeexUploadHttpLink, createGeexUriLink, createGeexWsApolloOptions, createUiModule, deepProxy, deepSignal, extract, geex, geexApolloDefaultOptions, geexDefaultTypePolicies, geexExceptionRoutes, geexTabKey, geexTabPath, guardedSignal, injectGeexCanLeave, injectGeexListRefresh, isGeexConflict, isGeexSilentOperation, isRecord, isRouteActive, loadEnvironmentOverrides, loadXlsx, mergeGeexI18nPacks, moduleEnabledGuard, passwordDigest, provideGeexApollo, provideGeexApolloTypePolicies, provideGeexCommon, provideGeexDelonBase, provideGeexExtensions, provideGeexHttp, provideGeexI18n, provideGeexMenus, provideGeexModuleContribution, provideGeexStartup, registerModalForm, requireListPage, exports$1 as rison };
//# sourceMappingURL=geexcode-geex-angular.mjs.map
