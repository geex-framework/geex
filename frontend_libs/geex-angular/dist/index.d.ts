import * as _angular_core from '@angular/core';
import { WritableSignal, Signal, Injector, Provider, InjectionToken, EnvironmentProviders, DestroyRef, ChangeDetectorRef, TemplateRef, DoCheck, OnInit, OnDestroy, Type, ExtendedSignal, CreateSignalOptions } from '@angular/core';
import { HttpContextToken, HttpContext, HttpInterceptor, HttpRequest, HttpResponseBase, HttpHandler, HttpHeaders, HttpEvent } from '@angular/common/http';
import { InMemoryCache, TypePolicies, ApolloLink, ApolloClient, OperationVariables, TypedDocumentNode } from '@apollo/client';
import { ApolloBase, Apollo, TypedDocumentNode as TypedDocumentNode$1 } from 'apollo-angular';
import { HttpLink } from 'apollo-angular/http';
import * as rxjs from 'rxjs';
import { Observable, ObservableInput, ObservedValueOf } from 'rxjs';
import * as ng_zorro_antd_modal from 'ng-zorro-antd/modal';
import { ModalOptions, NzModalService, NzModalRef } from 'ng-zorro-antd/modal';
import { TypedFormGroup, AbstractControl, FormBuilder, FormGroup, FormControl, FormArray, AbstractControlOptions } from '@angular/forms';
import { AuthConfig, OAuthStorage, OAuthService } from 'angular-oauth2-oidc';
import { TranslateLoader, TranslationObject } from '@ngx-translate/core';
import * as _delon_theme from '@delon/theme';
import { AlainI18NService, ModalHelper, TitleService, Menu } from '@delon/theme';
import { DocumentNode } from 'graphql';
import { NzNotificationService } from 'ng-zorro-antd/notification';
import { CanMatchFn, Router, ActivatedRoute, NavigationExtras, UrlTree, CanDeactivateFn, Params, ActivatedRouteSnapshot, DetachedRouteHandle, RouteReuseStrategy, Routes, Data, Route, NavigationEnd } from '@angular/router';
import { ACLService, ACLCanType } from '@delon/acl';
import { NzMessageService } from 'ng-zorro-antd/message';
import { Location } from '@angular/common';
import { ReuseTabService, ReuseTabStrategy, ReuseTabCached, ReuseItem, provideReuseTabConfig } from '@delon/abc/reuse-tab';
import { LoadingService } from '@delon/abc/loading';
import { STChange, STData, STColumn, STPage, STExportOptions } from '@delon/abc/st';
import * as xlsx from 'xlsx';
import { NzExceptionStatusType } from 'ng-zorro-antd/result';
import { List } from 'linqts-camelcase';
import { ToSignalOptions } from '@angular/core/rxjs-interop';
import { Maybe } from 'graphql/jsutils/Maybe';

declare const ExtensionModule: Record<string, unknown>;
type ExtensionModule = typeof ExtensionModule;
type GeexModule<TExtension = any> = {
    init: (force?: boolean) => Promise<unknown>;
} & TExtension;
interface UiModule extends GeexModule<{
    fullScreen: WritableSignal<boolean>;
    isMobile: Signal<boolean | undefined>;
    activeRoutedComponent?: unknown;
}> {
}
interface GeexModuleMap {
    ui: UiModule;
    [name: string]: GeexModule<any>;
}
type GeexModules<TExtensionModules extends Record<string, GeexModule> = {}> = {
    init: (force?: boolean) => Promise<{
        [K in keyof (GeexModuleMap & TExtensionModules)]: unknown;
    }>;
} & GeexModuleMap & TExtensionModules;
declare function createUiModule(_injector: Injector): UiModule;

declare function provideGeexCommon<TExtensionModules extends Record<string, GeexModule> = {}>(overrides?: Partial<GeexModules>, extensions?: TExtensionModules): Provider[];

type SubscriptionConnectionState = "connecting" | "connected" | "disconnected";
declare class GeexSubscriptionConnection {
    private readonly state;
    readonly changes: rxjs.Observable<SubscriptionConnectionState>;
    update(state: SubscriptionConnectionState): void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexSubscriptionConnection, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexSubscriptionConnection>;
}

type GeexTypePolicies = TypePolicies | Record<string, unknown>;
type GeexApolloTypePolicyContribution = () => GeexTypePolicies;
declare const GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS: InjectionToken<readonly GeexApolloTypePolicyContribution[]>;
declare function provideGeexApolloTypePolicies(contribution: GeexApolloTypePolicyContribution): EnvironmentProviders;
interface GeexApolloCacheOptions {
    possibleTypes?: Record<string, string[]>;
    typePolicies?: GeexTypePolicies;
    /** When true (default), merge with geexDefaultTypePolicies(). */
    includeDefaults?: boolean;
}
interface GeexApolloLinkOptions {
    baseUrl: string;
    httpLinkInstance: ApolloLink;
    extraLinks?: ApolloLink[];
}
interface GeexGraphqlErrorHandler {
    handleGraphQLErrors(params: {
        graphQLErrors?: ReadonlyArray<{
            message?: string;
            extensions?: any;
        }>;
        operation?: any;
        response?: {
            data?: any;
        } | null;
    }): void;
    handleGraphQLNetworkError(networkError: unknown): void;
    buildCommonHeaders?(): {
        [name: string]: string;
    };
}
declare const geexApolloDefaultOptions: {
    query: {
        fetchPolicy: "no-cache";
        errorPolicy: "ignore";
    };
    mutate: {
        fetchPolicy: "no-cache";
        errorPolicy: "none";
    };
    watchQuery: {
        fetchPolicy: "cache-first";
        errorPolicy: "ignore";
    };
};
/** Core cache policies. Feature-specific policies are registered by extensions. */
declare function geexDefaultTypePolicies(): TypePolicies;
declare function createGeexInMemoryCache(options?: GeexApolloCacheOptions, contributions?: readonly GeexApolloTypePolicyContribution[]): InMemoryCache;
declare function createGeexUriLink(baseUrl: string): ApolloLink;
declare function createGeexHttpApolloOptions(options: GeexApolloLinkOptions & {
    cache: InMemoryCache;
}): ApolloClient.Options;
declare function isGeexSilentOperation(operation: {
    getContext: () => Record<string, unknown>;
}, silentToken?: HttpContextToken<boolean>): boolean;
declare function createGeexGraphqlErrorLink(handler: GeexGraphqlErrorHandler): ApolloLink;
declare function createGeexSilentContextLink(silentToken?: HttpContextToken<boolean>): ApolloLink;
declare function createGeexWsApolloOptions(options: {
    baseUrl?: string;
    url?: string;
    cache: InMemoryCache;
    connectionParams?: () => Promise<Record<string, string>> | Record<string, string>;
    retryAttempts?: number;
    onOpened?: () => void;
    connection?: GeexSubscriptionConnection;
    onError?: (err: unknown) => void;
}): ApolloClient.Options;
/**
 * HttpLink with multipart upload support.
 * Uses peer `extract-files` by default; overrides via options.
 */
declare function createGeexUploadHttpLink(httpLink: HttpLink, options?: {
    withCredentials?: boolean;
    extractFilesFn?: (body: any, isExtractable: (v: any) => boolean) => any;
    isExtractableFile?: (value: any) => boolean;
}): ApolloLink;
declare const SilentApollo: InjectionToken<ApolloBase>;
declare const GEEX_APOLLO_CACHE: InjectionToken<InMemoryCache>;
interface ProvideGeexApolloOptions {
    baseUrl: string;
    possibleTypes?: Record<string, string[]>;
    typePolicies?: GeexTypePolicies;
    includeDefaultTypePolicies?: boolean;
    /**
     * Default true: multipart upload via `extract-files`.
     * Ignored when `createHttpLinkInstance` is set.
     */
    enableUpload?: boolean;
    /** Override default HttpLink factory (upload or plain). */
    createHttpLinkInstance?: (httpLink: HttpLink) => ApolloLink;
    errorHandler?: GeexGraphqlErrorHandler;
}
declare function provideGeexApollo(options: ProvideGeexApolloOptions): Provider[];

interface GeexFieldChange {
    label: string;
    baseline: unknown;
    latest: unknown;
    draft: unknown;
    changed: boolean;
}

/** For operations that reconcile the original request themselves, including after a lost receipt. */
declare const RECONCILED_CREATE: {
    readonly geexReconciledCreate: true;
};
declare class MutationRequest {
    private readonly current;
    private httpContext?;
    constructor(current: () => boolean);
    get creating(): boolean;
    forCreate(): {
        httpContext: HttpContext;
    };
}

/** Loose entity / DTO shape used by page bases (host `Hint<T>`-compatible). */
type GeexHint<T> = T & Record<string, any>;
interface GeexTypedFormGroup<TValue> extends TypedFormGroup<TValue> {
    getChanges(): Partial<TValue>;
    /** Normalize both values using the same editable fields and API conversion. */
    getChanges<TResult extends object>(project: (value: TValue) => TResult): Partial<TResult>;
}

/** Compare only editable fields, after converting widget values to their API representation. */
declare function changedFields<T extends object>(original: Partial<T>, current: T): Partial<T>;

interface GeexConflict {
    reason?: "DuplicateValue" | "SelectionChanged" | "RevisionChanged";
    field?: string;
    message?: string;
}
/** Forward this to the SDK. Only the method issuing an ordinary create marks the HTTP request. */
type GeexMutationContext = Pick<MutationRequest, "forCreate">;
type Callback<T> = [
    execute: (context: GeexMutationContext) => Promise<T>,
    confirmed: (value: NonNullable<T>) => boolean
];
declare function isGeexConflict(error: unknown): boolean;
/** One instance per form or independent action. The caller defines what confirms the business operation. */
declare class GeexMutation {
    private readonly I18N;
    private readonly apollo;
    private readonly message;
    private readonly busy;
    readonly pending: _angular_core.Signal<boolean>;
    private rejection?;
    private readonly lifetime;
    private draft;
    constructor();
    private startDraft;
    private current;
    get unregisteredRequestNo(): string | undefined;
    get conflict(): Readonly<GeexConflict> | undefined;
    /** Only a rejected write can be refreshed safely. A timeout leaves the outcome unknown. */
    get conflicted(): boolean;
    /** A business object was missing. Only the caller can identify which object by rereading it. */
    get notFound(): boolean;
    run<TData, TVariables extends OperationVariables>(mutation: TypedDocumentNode<TData, TVariables>, variables: NoInfer<TVariables>, confirmed: (data: NonNullable<Apollo.MutateResult<TData>["data"]>) => boolean, context?: typeof RECONCILED_CREATE): Promise<NonNullable<Apollo.MutateResult<TData>["data"]> | undefined>;
    run<T>(...args: Callback<T>): Promise<NonNullable<T> | undefined>;
    private reviewPending;
    private attempt;
    private execute;
    private verifyCreation;
    private confirming;
    private readonly modal;
    private readonly injector;
    reviewChanges(rows: GeexFieldChange[], allow: boolean): Promise<"keep" | "refresh" | "overwrite">;
    confirmRefresh(content?: string): Promise<boolean>;
    openForm({ form, submit, afterSuccess, watch, review, ...options }: Pick<ModalOptions, "nzTitle" | "nzContent" | "nzOkText" | "nzCancelText"> & {
        form?: AbstractControl;
        /** A stale draft may be incomplete. In review mode only the refresh action can run. */
        review?: {
            required(): boolean;
            refresh(): Promise<boolean>;
        };
        watch?: {
            types: readonly string[];
            check(current: () => boolean): Promise<void>;
        };
        submit: () => Promise<boolean>;
        /** Navigation and list invalidation must wait until the form guard is released. */
        afterSuccess?: () => void | Promise<unknown>;
    }): ng_zorro_antd_modal.NzModalRef<any, any>;
    confirmBatch<T>(rows: ReadonlyArray<{
        id?: string;
    }>, document: TypedDocumentNode<T, {
        ids: string[];
    }>, confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean, title: string): Promise<boolean>;
    confirmAction(title: string, action: () => Promise<boolean>): Promise<boolean>;
    private batchIds;
}

interface ChangeListener {
    types: readonly string[];
    active(): boolean;
    busy(): boolean;
    check(current: () => boolean): Promise<void>;
    modal?: object;
}
/** Messages are hints. Only the page's authorized read can establish a new baseline. */
declare class GeexDataChanges {
    private readonly events;
    private readonly seen;
    private readonly router;
    private readonly dialogs;
    private readonly errors;
    private epoch;
    private cancelReview?;
    /** A decision belongs to exactly one dialog, editor and sign-in session. */
    beginReview(close: () => void): (() => boolean) | undefined;
    reset(): void;
    notify(type?: string, eventId?: string): void;
    watch(lifetime: DestroyRef, page: ChangeListener): () => void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexDataChanges, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexDataChanges>;
}

type Review<T> = (value: NonNullable<T>) => Promise<"keep" | "refresh" | "overwrite">;
type EditRecovery<T> = {
    current(): boolean;
    read(): Promise<T | null | undefined>;
    apply(value: NonNullable<T>, overwrite: boolean): void | Promise<void>;
} & ({
    review: Review<T>;
    confirm?: never;
} | {
    confirm(): Promise<boolean>;
    review?: Review<T>;
});
/** The failed baseline belongs to one editor instance, not to every mutation on the page. */
declare class GeexEditConflict {
    private readonly rejected;
    private readonly busy;
    readonly refreshing: _angular_core.Signal<boolean>;
    has(target?: object): boolean;
    reset(): void;
    reject<T>(target: object, action: EditRecovery<T>): Promise<false>;
    retry(target: object): Promise<false>;
}

type TenantIssue = "invalid" | "disabled" | "unavailable";
/** Startup-only orchestration. Module-owned keys live on their provideGeex* entrypoints. */
interface GeexStartupOptions {
    oauth: {
        getConfig: () => AuthConfig;
    };
    /** Forward host `environment.blockDebugger`. */
    blockDebugger?: boolean;
}
interface GeexSessionTerminatedCopy {
    title?: string;
    okText?: string;
}
interface GeexStartupI18nAdapter {
    merge(translations: object): void;
    use(lang: string): void;
}

declare const GEEX_STARTUP_OPTIONS: InjectionToken<GeexStartupOptions>;
declare const GEEX_EXCEPTION_500_PATH: InjectionToken<string>;
declare const GEEX_SESSION_TERMINATED_COPY: InjectionToken<GeexSessionTerminatedCopy>;

/**
 * Single bootstrap entry for app session.
 *
 * Confirm the deep-link tenant before exchanging a code or restoring a session.
 * A failed link can only display the tenant recovery page until the next page load.
 * Login pages must not call tryLogin/load for OIDC callbacks.
 * Password / WeChat token handoff uses initCodeFlow → IdP → this bootstrap again.
 */
declare class GeexStartupService {
    private readonly options;
    private readonly injector;
    private readonly geex;
    private readonly activation;
    private readonly oAuthService;
    private readonly login;
    private readonly aclService;
    private readonly settingsService;
    private readonly router;
    private readonly modalService;
    private readonly menuService;
    private readonly loginPath;
    private readonly afterLoginNavigate;
    private readonly superAdminUserId;
    private readonly exception500Url;
    private readonly I18N;
    private readonly sessionTerminatedCopy;
    private readonly defaultMenus;
    private readonly debuggerBlocker;
    private recovery?;
    /** Only the recovery route may match until a retry or an explicit selection reloads the app. */
    get tenantRecovery(): {
        code: string;
        issue: TenantIssue;
        retry(): void;
        finish(): void;
    } | undefined;
    get startupRetryUrl(): string | undefined;
    private retryTarget;
    private bootstrapPromise;
    private bootstrapped;
    private sessionWatchStarted;
    private autoLoginPending;
    /** Resolves to true if startup handed off to the issuer. Module initializers must finish before this resolves. */
    get pendingAutoLoginRedirect(): Promise<boolean> | null;
    /** APP_INITIALIZER entry. Safe to call concurrently; runs the bootstrap pipeline once. */
    load(): Promise<void>;
    private bootstrap;
    private tryOidcCodeCallback;
    /** Fill tokenEndpoint gaps after discovery (or when discovery is unreachable). */
    private ensureOAuthTokenEndpoint;
    private bindUiSession;
    /** The issuer owns the first guarded navigation while the current document is leaving. */
    consumeAutoLoginRedirect(): boolean;
    tryAutoOAuthLogin(): Promise<void>;
    private findMenuByLink;
    private findSystemConfigGroup;
    private resolveI18nAdapter;
    /** Safe read: guardedSignal throws before auth.init finishes. */
    private readAuthUser;
    /**
     * After OIDC, auth.init may have finished with a null user (token race) or still be settling.
     * Never throw EmptyError into bootstrap (that becomes the 500 page).
     */
    private resolveAuthUser;
    private confirmTenant;
    private recoverTenant;
    private ensureSessionWatch;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexStartupService, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexStartupService>;
}

declare function provideGeexStartup(options: GeexStartupOptions): Array<Provider | EnvironmentProviders>;

/** Per-language ngx-translate dictionaries keyed by locale code (e.g. `zh-cn`). */
declare const GEEX_I18N_PACKS: InjectionToken<Record<string, Record<string, unknown>>>;
/** Well-known setting names for post-login localization (aligned with SettingDefinition). */
declare const GEEX_LOCALIZATION_DATA_SETTING = "LocalizationData";
declare const GEEX_LOCALIZATION_LANGUAGE_SETTING = "LocalizationLanguage";

/**
 * Nested i18n dictionary typing.
 * Leaf values keep the source type (so Go-to-Definition can reach pack literals).
 * Nested objects expose a lookup method unless the pack defines its own "get" key.
 */
type LangObject<O = Record<string, any>> = O extends object ? O extends (...args: never[]) => unknown ? O : {
    [K in keyof O]: LangObject<O[K]>;
} & ("get" extends keyof O ? unknown : {
    get(x: string, notFoundValue?: string): string;
}) : O;

declare function mergeGeexI18nPacks<T extends Record<string, unknown>>(base: T, ...overlays: Array<Partial<T> | Record<string, unknown>>): T;

declare class GeexTranslateLoader implements TranslateLoader {
    private readonly packs;
    getTranslation(lang: string): Observable<TranslationObject>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexTranslateLoader, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexTranslateLoader>;
}

declare const geexI18nPacks: {
    "zh-cn": {
        Geex: {
            approvalStatus: {
                Default: string;
                Approved: string;
                Submitted: string;
            };
            systemConfig: string;
            create: string;
            save: string;
            back: string;
            refresh: string;
            editLoadFailed: string;
            exception: {
                forbidden: string;
                forbiddenHint: string;
                notFound: string;
                notFoundHint: string;
                serverError: string;
                serverErrorHint: string;
                profile: string;
                switchAccount: string;
                home: string;
                retry: string;
            };
            selectAll: string;
            selectAllHint: string;
            crossSelection: string;
            listPageFailed: string;
            pickFailed: string;
            selectionRemoved: string;
            export: string;
            exportFailed: string;
            query: string;
            resetFilters: string;
            activeFilters: string;
            yes: string;
            no: string;
            selection: string;
            clearSelection: string;
            expandFilters: string;
            collapseFilters: string;
            cancel: string;
            pagination: string;
            confirm: string;
            session: {
                changed: string;
                expired: string;
                logoutFailed: string;
            };
            mutation: {
                unconfirmed: string;
                checkCreate: string;
                verifyCreateTitle: string;
                verifyCreate: string;
                notCreated: string;
                conflictTitle: string;
                comparison: string;
                reviewOnly: string;
                overwrite: string;
                field: string;
                baseline: string;
                latest: string;
                draft: string;
                unchanged: string;
                changedAgain: string;
                conflictMessage: string;
                draftChanged: string;
                selectionChanged: string;
                keepDraft: string;
                refreshData: string;
                missingId: string;
                selectOne: string;
                confirmDelete: string;
                success: string;
            };
            http: {
                error: string;
                warning: string;
                graphqlError: string;
                graphqlPartial: string;
                unknown: string;
                status: {
                    200: string;
                    201: string;
                    202: string;
                    204: string;
                    400: string;
                    401: string;
                    403: string;
                    404: string;
                    406: string;
                    409: string;
                    410: string;
                    422: string;
                    500: string;
                    502: string;
                    503: string;
                    504: string;
                };
            };
            editDraft: {
                noChanges: string;
                saving: string;
                currentPage: string;
                unsavedTitle: string;
                discardWarning: string;
                keepEditing: string;
                discardChanges: string;
            };
        };
    };
    "en-us": {
        Geex: {
            approvalStatus: {
                Default: string;
                Approved: string;
                Submitted: string;
            };
            systemConfig: string;
            create: string;
            save: string;
            back: string;
            refresh: string;
            editLoadFailed: string;
            exception: {
                forbidden: string;
                forbiddenHint: string;
                notFound: string;
                notFoundHint: string;
                serverError: string;
                serverErrorHint: string;
                profile: string;
                switchAccount: string;
                home: string;
                retry: string;
            };
            selectAll: string;
            selectAllHint: string;
            crossSelection: string;
            listPageFailed: string;
            pickFailed: string;
            selectionRemoved: string;
            export: string;
            exportFailed: string;
            query: string;
            resetFilters: string;
            activeFilters: string;
            yes: string;
            no: string;
            selection: string;
            clearSelection: string;
            expandFilters: string;
            collapseFilters: string;
            cancel: string;
            pagination: string;
            confirm: string;
            session: {
                changed: string;
                expired: string;
                logoutFailed: string;
            };
            mutation: {
                unconfirmed: string;
                checkCreate: string;
                verifyCreateTitle: string;
                verifyCreate: string;
                notCreated: string;
                conflictTitle: string;
                comparison: string;
                reviewOnly: string;
                overwrite: string;
                field: string;
                baseline: string;
                latest: string;
                draft: string;
                unchanged: string;
                changedAgain: string;
                conflictMessage: string;
                draftChanged: string;
                selectionChanged: string;
                keepDraft: string;
                refreshData: string;
                missingId: string;
                selectOne: string;
                confirmDelete: string;
                success: string;
            };
            http: {
                error: string;
                warning: string;
                graphqlError: string;
                graphqlPartial: string;
                unknown: string;
                status: {
                    200: string;
                    201: string;
                    202: string;
                    204: string;
                    400: string;
                    401: string;
                    403: string;
                    404: string;
                    406: string;
                    409: string;
                    410: string;
                    422: string;
                    500: string;
                    502: string;
                    503: string;
                    504: string;
                };
            };
            editDraft: {
                noChanges: string;
                saving: string;
                currentPage: string;
                unsavedTitle: string;
                discardWarning: string;
                keepEditing: string;
                discardChanges: string;
            };
        };
    };
};

/**
 * Host-augmentable i18n dictionary shape.
 * Apps should `declare module "@geexcode/geex-angular" { interface GeexI18n extends ... {} }`
 * (typically in module-registry) so `inject(GEEX_I18N)` / `BusinessComponentBase.I18N` stay typed.
 */
interface GeexI18n extends LangObject<typeof geexI18nPacks["zh-cn"]> {
}
/**
 * Host provides AlainI18NService-compatible instance (e.g. `GeexI18nService`).
 */
declare const GEEX_I18N_SERVICE: InjectionToken<unknown>;
/**
 * Host-augmentable AppPermission map / enum object.
 * Apps should augment `GeexAppPermission` from generated `AppPermission`.
 */
interface GeexAppPermission {
}
/**
 * Typed kiwi/i18n dictionary (augment `GeexI18n` in the host app).
 */
declare const GEEX_I18N: InjectionToken<GeexI18n>;
/**
 * Typed AppPermission enum/map (augment `GeexAppPermission` in the host app).
 */
declare const GEEX_APP_PERMISSION: InjectionToken<GeexAppPermission>;

declare const I18N: GeexI18n;

/**
 * Alain + kiwi i18n runtime. Packs come from `GEEX_I18N_PACKS` (host zh-CN/en-US assembly).
 */
declare class GeexI18nService implements AlainI18NService {
    private _default;
    private change$;
    private kiwiLangs;
    private _langs;
    private readonly settings;
    private readonly nzI18nService;
    private readonly delonLocaleService;
    private readonly translate;
    private readonly packs;
    constructor();
    /** Current kiwi dictionary (also mirrored by module `I18N`). */
    get dictionary(): LangObject<any>;
    private getDefaultLang;
    private updateLangData;
    get change(): Observable<string>;
    merge(translations: object): void;
    use(lang: string): void;
    getLangs(): Array<{
        code: string;
        text: string;
        abbr: string;
    }>;
    fanyi(key: string, interpolateParams?: {}): any;
    get defaultLang(): string;
    get currentLang(): string;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexI18nService, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexI18nService>;
}

interface GeexI18nProvideOptions {
    fallbackLang?: string;
}
/**
 * Register kiwi packs + GeexI18nService + Alain/ngx-translate wiring.
 */
declare function provideGeexI18n(packs: Record<string, Record<string, unknown>>, options?: GeexI18nProvideOptions): Array<Provider | EnvironmentProviders>;

declare const GEEX_CANCEL_AUTHENTICATION_DOCUMENT: InjectionToken<DocumentNode>;
/** Header profile route (default `/identity/me`). */
declare const GEEX_PROFILE_PATH: InjectionToken<string>;
/** Header profile menu label override. */
declare const GEEX_PROFILE_LABEL: InjectionToken<string>;

declare class GeexAuthLogin {
    private readonly oauth;
    private readonly storage;
    /** Choose the storage scope before the OAuth client creates its nonce and PKCE verifier. */
    start(returnUrl: string, { token, remember }?: {
        token?: string;
        remember?: boolean;
    }): void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexAuthLogin, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexAuthLogin>;
}

declare const cancelAuthenticationMutation: DocumentNode;
declare class GeexAuthLogout {
    private readonly I18N;
    private readonly apollo;
    private readonly oauth;
    private readonly settings;
    private readonly acl;
    private readonly router;
    private readonly loginPath;
    private readonly afterLoginNavigate;
    private readonly cancelDocument;
    logout(): Promise<void>;
    /** Complete local and OIDC sign-out after the server has already revoked this session. */
    finishLogout(): Promise<void>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexAuthLogout, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexAuthLogout>;
}

/** Keep the PKCE verifier, callback state and tokens in the same storage across full-page redirects. */
declare class GeexOAuthStorage implements OAuthStorage {
    private readonly persistent;
    private readonly tab;
    constructor(persistent: OAuthStorage, tab: OAuthStorage);
    get remember(): boolean;
    set remember(value: boolean);
    private get active();
    getItem(key: string): string | null;
    setItem(key: string, value: string): void;
    removeItem(key: string): void;
}

/** Convert the exact user input once at the Identity / Authentication request boundary. */
declare function passwordDigest(value: string): string;

type GeexEnvironmentOverridesOptions = {
    url?: string;
    onInvalid?: (override: unknown, url: string) => void;
    onLoadError?: (error: unknown, url: string) => void;
};
/** Deep-set env from flat / dotted override keys. Host may pass typed `environment` objects. */
declare function applyEnvironmentOverrides(env: object, override: Record<string, unknown>): void;
/**
 * Loads `/assets/environment.override.js` (or options.url) and merges into env.
 * Missing / invalid override is non-fatal.
 */
declare function loadEnvironmentOverrides(env: object, options?: GeexEnvironmentOverridesOptions): Promise<void>;

declare global {
    interface Window {
        clearHistory(): void;
    }
    function clearHistory(): void;
}

/** Mark HTTP / GraphQL ops that should not show error UI. */
declare const SILENT_REQUEST: HttpContextToken<boolean>;
declare const GEEX_DEFAULT_HTTP_STATUS_MESSAGES: Record<number, string>;
/** Host overrides for individual status codes. */
declare const GEEX_HTTP_STATUS_MESSAGES: InjectionToken<Record<number, string>>;
/** Login route after 401 (default `/authentication/login`). */
declare const GEEX_LOGIN_PATH: InjectionToken<string>;
/** Called after navigating to login. Defaults to `window.clearHistory`. */
declare const GEEX_AFTER_LOGIN_NAVIGATE: InjectionToken<() => void>;
/** API base URL for relative HTTP requests (host `environment.api.baseUrl`). */
declare const GEEX_API_BASE_URL: InjectionToken<string>;

/**
 * Default Geex HTTP interceptor (localized messages, `/authentication/login`, tenant/Bearer headers).
 * Override via tokens or protected hooks; host may `extends` or provide callbacks.
 */
declare class GeexHttpInterceptor implements HttpInterceptor {
    protected injector: Injector;
    protected oauthService: OAuthService;
    protected modalSrv: NzModalService;
    private readonly I18N;
    private readonly appInit;
    private readonly exception500Url;
    protected statusMessages: Record<number, string>;
    protected loginPath: string;
    protected afterLoginNavigate: () => void;
    protected apiBaseUrl: string;
    private loginTrigger$;
    private loginModal$;
    constructor();
    protected get notification(): NzNotificationService;
    protected buildLoginConfirmOptions(): {
        nzTitle: string;
    };
    protected goTo(url: string): void;
    protected isSilentRequest(req: HttpRequest<any>): boolean;
    protected shouldAttachTenant(): boolean;
    private showNotification;
    protected notifyHttpError(status: number, text: string): void;
    protected onUnauthorized(): void;
    protected checkStatus(ev: HttpResponseBase, silent: boolean, verifyingCreate?: boolean): void;
    /** Status-branch template method; override for custom 200/403/exception routing. */
    protected handleHttpStatus(ev: HttpResponseBase, silent: boolean): void;
    protected handleData(ev: HttpResponseBase, _req: HttpRequest<any>, _next: HttpHandler): Observable<any>;
    buildCommonHeaders(headers?: HttpHeaders): {
        [name: string]: string;
    };
    handleGraphQLErrors(params: {
        graphQLErrors?: ReadonlyArray<{
            message?: string;
            locations?: any;
            path?: ReadonlyArray<string | number>;
            extensions?: any;
        }>;
        operation?: any;
        response?: {
            data?: any;
        } | null;
    }): void;
    handleGraphQLNetworkError(networkError: unknown): void;
    intercept(req: HttpRequest<any>, next: HttpHandler): Observable<HttpEvent<any>>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexHttpInterceptor, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexHttpInterceptor>;
}

interface GeexHttpProvideOptions {
    apiBaseUrl: string;
}
declare function provideGeexHttp(options: GeexHttpProvideOptions): Provider[];

/** Minimal menu shape shared by host Delon menus and extension plugins. */
interface GeexMenuItem {
    text?: string;
    link?: string;
    icon?: string | object | null;
    group?: boolean;
    hideInBreadcrumb?: boolean;
    open?: boolean;
    children?: GeexMenuItem[];
    [key: string]: unknown;
}
interface GeexMenuContributionContext {
    id: string;
}
/**
 * Multi-provider token for additive menu contributions.
 * Host should merge contributions into app menus with a single MenuService.add([...app, ...extras]).
 */
interface GeexMenuContribution {
    resolve(user: GeexMenuContributionContext): Promise<GeexMenuItem[]>;
}
declare const GEEX_MENU_CONTRIBUTIONS: InjectionToken<GeexMenuContribution[]>;
/** Host-composed default menus (e.g. from module-registry). */
declare const GEEX_DEFAULT_MENUS: InjectionToken<GeexMenuItem[]>;
declare function provideGeexMenus(menus: GeexMenuItem[]): Provider[];

interface GeexModuleContributionContext {
    readonly injector: Injector;
    readonly modules: Readonly<Record<string, GeexModule>>;
}
interface GeexModuleContribution {
    readonly createModules: (context: GeexModuleContributionContext) => Readonly<Record<string, GeexModule>>;
    /** Applied to the final menu, including saved settings and dynamically contributed entries. */
    readonly isMenuVisible?: (item: GeexMenuItem) => boolean;
}
declare const GEEX_MODULE_CONTRIBUTIONS: InjectionToken<readonly GeexModuleContribution[]>;
declare function provideGeexModuleContribution(contribution: GeexModuleContribution): EnvironmentProviders;

type GeexOverrides<TExtensionModules extends Record<string, GeexModule> = Record<string, GeexModule>> = Partial<Omit<GeexModules<TExtensionModules>, "init">>;
type GeexExtensions<TExtensionModules extends Record<string, GeexModule> = Record<string, GeexModule>> = Partial<TExtensionModules>;
declare let geex: GeexModules;
declare let Geex: InjectionToken<GeexModules>;
declare function configGeex<TExtensionModules extends Record<string, GeexModule> = Record<string, never>>(injector: Injector, overrides?: GeexOverrides<TExtensionModules>, contributions?: readonly GeexModuleContribution[]): void;

declare function guardedSignal<T>(innerSignal: WritableSignal<T>, isInitialized: () => boolean): WritableSignal<T>;
declare function guardedSignal<T>(innerSignal: Signal<T>, isInitialized: () => boolean): Signal<T>;

/** Returning false for a pathless child can leave its parent layout active with an empty outlet. */
declare function moduleEnabledGuard(enabled: () => boolean): CanMatchFn;
/** One discovery request per application, shared by bootstrap and extension initializers. */
declare class GeexModuleActivation {
    private readonly injector;
    private readonly active;
    private request?;
    constructor(injector: Injector);
    enabled(name: string): Signal<boolean>;
    load(): Promise<void>;
    private discover;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexModuleActivation, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexModuleActivation>;
}

/** Well-known setting names for post-login app/menu bind (aligned with SettingDefinition). */
declare const GEEX_APP_NAME_SETTING = "AppAppName";
declare const GEEX_APP_MENU_SETTING = "AppAppMenu";

/** When true, DebuggerBlockerService activates anti-devtools measures. */
declare const GEEX_BLOCK_DEBUGGER: InjectionToken<boolean>;

declare class DebuggerBlockerService {
    private readonly enabled;
    init(): void;
    private blockDebugger;
    private disableDevToolsShortcuts;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<DebuggerBlockerService, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<DebuggerBlockerService>;
}

interface IdentityClaims {
    nbf: number;
    exp: number;
    iss: string;
    aud: string;
    nonce: string;
    iat: number;
    at_hash: string;
    s_hash: string;
    sid: string;
    sub: string;
    auth_time: number;
    idp: string;
    amr: string[];
    picture: string;
    role: string;
    email: string;
    phone_number: string;
    name: string;
    nickname: string;
    __tenant: string;
    preferred_username: string;
    email_verified: boolean;
    login_provider: string;
}
declare module "angular-oauth2-oidc" {
    interface OAuthService {
        getIdentityClaims(this: this): IdentityClaims;
    }
}

declare abstract class BusinessComponentBase<TParam = any> {
    protected acl: ACLService;
    protected apollo: Apollo;
    readonly mutation: GeexMutation;
    protected i18n: unknown;
    protected modal: ModalHelper;
    protected msgSrv: NzMessageService;
    protected nzModalSrv: NzModalService;
    protected router: Router;
    params: WritableSignal<TParam>;
    I18N: GeexI18n;
    AppPermission: GeexAppPermission;
    can(permission: ACLCanType): boolean;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<BusinessComponentBase<any>, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<BusinessComponentBase<any>>;
}

interface EditPage {
    readonly dirty: boolean;
    readonly saving: boolean;
    canLeave(): Promise<boolean>;
}
/** Use this in a page field initializer. The page owns the draft and its saved baseline. */
declare function injectGeexCanLeave(page: Pick<EditPage, "dirty" | "saving">, title?: () => string | undefined): () => Promise<boolean>;
declare const canLeaveGeexEdit: CanDeactivateFn<EditPage>;
declare function isRouteActive(router: Router, source: ActivatedRoute): boolean;
/** Capture the original list while opening a composite page, before navigation can change history.state. */
declare function injectGeexListRefresh(): () => void;
interface GeexCloseTabOptions {
    fallbackUrl: string;
    refreshOrigin?: boolean;
    /** The page that initiated an asynchronous close. Its URL may already belong to a new instance. */
    source?: ActivatedRoute;
}
declare class GeexTabService {
    private readonly router;
    private readonly location;
    private readonly reuse;
    private readonly policy;
    private readonly origins;
    constructor();
    private currentKey;
    private contextFor;
    open(commands: any[], extras?: NavigationExtras): Promise<boolean>;
    activate(url: string): Promise<boolean>;
    private switchTo;
    openMenu(url: string | UrlTree): Promise<boolean>;
    closeCurrent(options: GeexCloseTabOptions): Promise<boolean>;
    close(url: string, includeNonCloseable?: boolean): Promise<boolean>;
    closeOthers(url: string, rightOnly: boolean, includeNonCloseable?: boolean): Promise<boolean>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexTabService, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexTabService>;
}

type ParamMappingValue<TValue> = {
    position: "pathParams" | "queryParams" | "fragment";
    default?: TValue;
    /** Preserve text for nullable query fields whose default does not indicate their type. */
    type?: string extends TValue ? "string" : never;
};
type RouteParamsMappings<TParams extends {}> = {
    [Key in keyof TParams]: ParamMappingValue<TParams[Key]>;
};
type RouteParams = {
    pathParams?: Params;
    queryParams?: Params;
    fragment?: string;
};
declare abstract class RoutedComponent<TParams extends {}> extends BusinessComponentBase<TParams> {
    abstract routeParamsMappings: RouteParamsMappings<TParams>;
    defaultParams: TParams;
    paramsForm: TypedFormGroup<TParams>;
    params: WritableSignal<TParams>;
    title: _angular_core.ExtendedWritableSignal<string | undefined>;
    protected cdr: ChangeDetectorRef;
    protected fb: FormBuilder;
    protected loading: _angular_core.ExtendedWritableSignal<boolean>;
    protected readonly routeLoadFailed: _angular_core.ExtendedWritableSignal<boolean>;
    protected loadingSrv: LoadingService;
    protected location: Location;
    protected reuseTabSrv: ReuseTabService;
    protected route: ActivatedRoute;
    protected titleSrv: TitleService;
    protected readonly tabs: GeexTabService;
    private readonly routeErrors;
    private loadId;
    protected loadedUrl?: string;
    private readonly changes;
    private readonly changeLifetime;
    protected readonly changeTypes: readonly string[];
    protected checkDataChange(_current: () => boolean): Promise<void>;
    protected changeBusy(): boolean;
    ngOnInit(): Promise<void>;
    constructor();
    protected retryRouteLoad(): Promise<void>;
    /** Full route-reload pipeline; override to replace navigation side effects. */
    protected handleRouteReload(): Promise<void>;
    protected onRouteLoadFailed(): void;
    protected syncParamsForm(params: TParams): void;
    protected beforeOnRouted(_params: TParams): void | Promise<void>;
    protected afterOnRouted(_params: TParams): void | Promise<void>;
    protected buildParamsForm(defaults: TParams): TypedFormGroup<TParams>;
    protected decodeQueryParam(raw: string, defaultValue?: unknown, type?: "string"): unknown;
    resolve({ pathParams, queryParams, fragment }: RouteParams): Promise<TParams>;
    refresh(): any;
    protected navigateWithParams(params: TParams): Promise<boolean>;
    reset(): void;
    abstract onRouted(params: TParams): void | Promise<void>;
    paramsToRouteParams(params: TParams): RouteParams;
    protected isEqualToDefault(value: any, defaultValue: any): boolean;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<RoutedComponent<any>, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<RoutedComponent<any>>;
}

/** The collection segment returned by an offset-paginated query. */
interface GeexListPage<T> {
    items?: readonly (T | null)[] | null;
    totalCount?: number | null;
}
/** Validate the entire response before using its count for navigation or batch selection. */
declare function requireListPage<T extends GeexListPage<unknown>>(page: T | null | undefined): T & {
    items: NonNullable<T["items"]>;
    totalCount: number;
};

type ListRow = {
    id?: string;
    revision?: unknown;
};
/** One selection per applied query. ST only reports the checked rows on the displayed page. */
declare class GeexListSelection<T extends {
    id?: string;
} = any> {
    private readonly loadPage?;
    readonly key: (row: T) => unknown;
    private readonly onChanged?;
    readonly rows: _angular_core.ExtendedWritableSignal<T[]>;
    readonly busy: _angular_core.ExtendedWritableSignal<boolean>;
    private readonly removed;
    get removedCount(): number;
    readonly ids: _angular_core.Signal<Set<unknown>>;
    private readonly visible;
    private readonly checkboxEvents;
    readonly acrossPages: _angular_core.Signal<boolean>;
    private scope?;
    private readonly rejected;
    /** Compare server fields only. ST may add local checkbox state to a displayed row. */
    static matches(row: object, latest: object | undefined): boolean;
    /** Rejected versions follow the selection across page and sort changes. */
    reject(rows: readonly ListRow[]): void;
    isRejected(rows: readonly ListRow[]): boolean;
    private isRejectedVersion;
    private revision;
    constructor(loadPage?: ((pi: number, ps: number) => Promise<GeexListPage<T>>) | undefined, key?: (row: T) => unknown, onChanged?: (() => Promise<unknown>) | undefined);
    summary(labels: {
        selection: string;
        crossSelection: string;
    }, targets?: readonly {
        id: string;
    }[]): string;
    apply(params: object): void;
    show(page: T[]): void;
    /** A refresh can replace a row on another page without changing totalCount. */
    refreshPage(page: T[], total: number, pi: number, ps: number, loadSelected?: (ids: string[]) => Promise<GeexListPage<T>>): Promise<number>;
    /** Refresh selected values without treating a local array as the displayed ST page. */
    reconcile(data: readonly T[], total?: number): void;
    private updateRows;
    /** Layout and page may receive the same ST event. Only the layout knows the visible slice for local paging. */
    checkEvent(page: T[], event: STChange): void;
    check(page: T[], checked: T[]): void;
    clear(): void;
    private cancel;
    /** Commit only a complete, unique result. Never expose partially loaded IDs to a batch command. */
    selectAll(data: T[], total: number, ps: number): Promise<void>;
    private collect;
}

type ReviewedRow = {
    id: string;
    revision: string;
};
type SortDirection = "ascend" | "descend";
type ListSort = Record<string, SortDirection>[];
declare class ListPageParams<T> {
    pi?: number;
    ps?: number;
    sort?: any;
}
/** pims 旧批量操作契约：按实体类型拼接 submit/approve 等审批变更（保留给既有业务页面）。 */
type BatchOperationName = "delete" | "approve" | "submit" | "unApprove" | "unSubmit";
declare abstract class RoutedListComponent<TParams extends ListPageParams<TDto>, TDto extends GeexHint<{
    id?: string;
}>> extends RoutedComponent<TParams> {
    data: _angular_core.ExtendedWritableSignal<GeexHint<TDto>[]>;
    abstract columns?: any;
    total: _angular_core.ExtendedWritableSignal<number>;
    readonly selection: GeexListSelection<GeexHint<TDto>>;
    readonly selectedData: _angular_core.WritableSignal<GeexHint<TDto>[]>;
    readonly allSelected: _angular_core.Signal<boolean>;
    constructor();
    protected loadPage?(params: TParams): Promise<GeexListPage<TDto>>;
    protected readonly pageConflict: GeexEditConflict;
    protected changeBusy(): boolean;
    protected checkDataChange(current?: () => boolean): Promise<void>;
    /** Recover the rejected snapshot directly. A navigation result cannot confirm that a guarded list was read. */
    protected rejectPage(rows: object): Promise<false>;
    /** Optional optimization for queries that can intersect the applied filters with a bounded set of IDs. */
    protected loadSelectedPage?(params: TParams, ids: string[]): Promise<GeexListPage<TDto>>;
    private selectedPageLoader;
    resolve(route: RouteParams): Promise<TParams>;
    protected sortDirection(key: string): SortDirection | undefined;
    /** Keep the unique tie-breaker in the offset query, separate from the user's sort in the URL. */
    protected pageSort(sort: ListSort | null | undefined, fallback?: ListSort): ListSort;
    protected syncParamsForm(params: TParams): void;
    protected beforeOnRouted(params: TParams): void;
    protected onRouteLoadFailed(): void;
    onRouted(params: TParams): Promise<void>;
    private applyPage;
    private displayPage;
    protected setPage(params: TParams, page: GeexListPage<TDto>): Promise<void>;
    /** Date-only pickers describe whole local days, including days that cross a clock change. */
    protected dateRangeFilter([start, end]: readonly Date[]): {
        gte?: Date;
        lt?: Date;
    };
    reset(): void;
    search(): void;
    refresh(): any;
    onAllChecked(value: boolean): void;
    onItemChecked(data: TDto, checked: boolean): void;
    tableChange(args: STChange): Promise<void>;
    protected onTableCheckbox(args: STChange): void;
    protected onTablePage(args: STChange): void;
    protected onTableSort(args: STChange): void;
    /** Freeze only reviewed IDs and versions. The caller owns the operation, its input and its success check. */
    protected reviewedOperation(rows: readonly ReviewedRow[], write: (targets: ReviewedRow[]) => Promise<boolean>, options?: {
        title?: string;
        success?: string;
    }): Promise<boolean>;
    protected batchOperation<T>(document: TypedDocumentNode$1<T, {
        ids: string[];
    }>, confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean, options: {
        rows?: TDto[];
        title: string;
    }): Promise<boolean>;
    protected batchOperation(operation: BatchOperationName, entityType: string, remark?: string): Promise<boolean>;
    private batchOperationDocument;
    private pimsBatchOperation;
    protected filterBatchIds(operation: BatchOperationName, selectedData: Array<GeexHint<TDto>>): {
        ids: any[];
        error?: string;
    };
    protected buildBatchMutation(operation: BatchOperationName, entityType: string): string;
    protected confirmBatch(operation: BatchOperationName, apiName: string, ids: any[], remark?: string): Promise<boolean>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<RoutedListComponent<any, any>, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<RoutedListComponent<any, any>, "ng-component", never, {}, {}, never, never, true, never>;
}

type Revisioned<T> = T & {
    id: string;
    revision: string;
};
declare abstract class RoutedEditComponent<TParams extends GeexHint<{
    id?: string;
}> = {
    id?: string;
}, TEntity extends GeexHint<{
    id?: string;
}> = {
    id?: string;
}, TEditSchema extends object = object> extends RoutedComponent<TParams> {
    readonly editConflict: GeexEditConflict;
    entity?: GeexHint<TEntity>;
    /** pims 旧契约：表单原始快照（用于脏检查与关闭时重置）。 */
    originalValue?: TEditSchema;
    private readonly currentForm;
    get entityForm(): GeexTypedFormGroup<TEditSchema> | undefined;
    set entityForm(form: GeexTypedFormGroup<TEditSchema> | undefined);
    private readonly layout;
    private readonly lists;
    private originKey?;
    readonly canLeave: () => Promise<boolean>;
    constructor();
    /** pims 旧契约：返回（reload 时关闭当前页签并回源刷新）。 */
    back(reload?: boolean): Promise<void>;
    protected beforeOnRouted(): void;
    protected bindForm(form: GeexTypedFormGroup<TEditSchema>): void;
    private awaitingCommit?;
    protected editReview?: {
        project: (value: TEditSchema) => Partial<TEditSchema>;
        read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>;
        apply: (item: Revisioned<TEntity>) => void;
        labels: () => Record<string, string>;
        allow: (item: Revisioned<TEntity>) => boolean;
    };
    protected changeBusy(): boolean;
    protected checkDataChange(current?: () => boolean): Promise<void>;
    /** The mutation detail is materialized before commit. A notification or the next edit can verify it. */
    protected rememberSaved(detail: Revisioned<TEntity>): void;
    protected acceptCommitted(latest: Revisioned<TEntity> | null | undefined): boolean;
    /** An edit can fail because a related record is missing while the original target is still current. */
    protected reviewEditFailure(form: GeexTypedFormGroup<TEditSchema>): Promise<false>;
    protected rejectEdit(detail: Revisioned<TEntity>, read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>, apply: (value: Revisioned<TEntity>) => void, initial?: Revisioned<TEntity> | null): Promise<false>;
    protected revisionForEdit(detail: Revisioned<TEntity>, read: (id: string) => Promise<Revisioned<TEntity> | null | undefined>, changed: (latest: Revisioned<TEntity>) => Promise<unknown>): Promise<string | undefined>;
    get dirty(): boolean;
    get saving(): boolean;
    protected get unsavedConfirmTitle(): string | undefined;
    protected readonly listPermission?: ACLCanType;
    protected get fallbackUrl(): string;
    close(refreshOrigin?: boolean): Promise<void>;
    protected invalidateOrigin(): void;
    protected onSaved(): Promise<void>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<RoutedEditComponent<any, any, any>, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<RoutedEditComponent<any, any, any>, "ng-component", never, {}, {}, never, never, true, never>;
}

/**
 * Base for components opened inside nz-modal.
 * NzModalRef is required; only use for modal-hosted components.
 */
declare abstract class ModalComponentBase {
    static readonly formOptions: {
        size: number;
        exact: boolean;
        modalOptions: {
            nzClassName: string;
            nzCentered: boolean;
            nzAutofocus: null;
            nzMaskClosable: boolean;
            nzCloseOnNavigation: boolean;
            nzClosable: boolean;
            nzBodyStyle: {
                padding: string;
            };
        };
    };
    private readonly injector;
    private readonly modalLabels;
    private readonly dialogs;
    title: string;
    loading: boolean;
    private readonly checks;
    protected nzModalRef: NzModalRef<any, any>;
    constructor();
    protected watchChanges(types: readonly string[], busy: () => boolean, check: (current: () => boolean) => Promise<void>): void;
    /** Configure the native footer once ModalHelper has supplied the record. */
    protected configureForm(options: {
        title: string;
        titleTemplate?: TemplateRef<object>;
        saveText?: string;
        dirty: () => boolean;
        saving: () => boolean;
        disabled: () => boolean;
        save: () => Promise<void>;
    }): void;
    success(result?: any): void;
    close(_$event?: MouseEvent): void;
    /** Hook after modal closes; override for cleanup / analytics. */
    protected afterClose(_result?: unknown): void;
}

interface FormLeavePolicy {
    saving(): boolean;
    dirty(): boolean;
    confirm(): Promise<boolean>;
}
declare function registerModalForm(dialog: NzModalRef, policy: FormLeavePolicy): () => Promise<false | undefined>;
declare function canLeaveGeexForms(): boolean | Promise<boolean>;
declare function confirmDiscard(modal: NzModalService, labels: GeexI18n["Geex"]["editDraft"], page: string, title?: string): Promise<boolean>;

interface GeexFieldText {
    readonly title: string;
    readonly placeholder?: string;
    readonly description?: string;
}
declare class GeexFieldTextDirective implements DoCheck {
    private readonly sf;
    readonly geexFieldText: _angular_core.InputSignal<Readonly<Record<string, GeexFieldText>>>;
    private applied?;
    private root?;
    ngDoCheck(): void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexFieldTextDirective, never>;
    static ɵdir: _angular_core.ɵɵDirectiveDeclaration<GeexFieldTextDirective, "sf[geexFieldText]", never, { "geexFieldText": { "alias": "geexFieldText"; "required": true; "isSignal": true; }; }, {}, never, never, true, never>;
}

declare abstract class TreeTableComponentBase<ITreeNode = any> {
    mapOfExpandedData: {
        [key: string]: ITreeNode[];
    };
    I18N: GeexI18n;
    protected getNodeKey(node: ITreeNode): string;
    protected getNodeChildren(node: ITreeNode): ITreeNode[] | undefined;
    collapse(array: ITreeNode[], data: ITreeNode, $event: boolean): void;
    convertTreeToList(root: ITreeNode): ITreeNode[];
    visitNode(node: ITreeNode, hashMap: {
        [key: string]: boolean;
    }, array: ITreeNode[]): void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<TreeTableComponentBase<any>, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<TreeTableComponentBase<any>, "ng-component", never, {}, {}, never, never, true, never>;
}

declare class GeexRouter extends Router {
    constructor(injector: Injector);
    createUrlTree(commands: any[], navigationExtras?: NavigationExtras): UrlTree;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexRouter, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexRouter>;
}

declare class GeexReuseTabStrategy extends ReuseTabStrategy {
    private readonly outlets;
    shouldReuseRoute(future: ActivatedRouteSnapshot, curr: ActivatedRouteSnapshot): boolean;
    shouldDetach(route: ActivatedRouteSnapshot): boolean;
    retrieve(route: ActivatedRouteSnapshot): DetachedRouteHandle | null;
    shouldAttach(route: ActivatedRouteSnapshot): boolean;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexReuseTabStrategy, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexReuseTabStrategy>;
}

type GeexTabReuse = "none" | "path" | "query" | "full";
type GeexTabOptions = {
    reuse: "none" | "path" | "full";
} | {
    reuse: "query";
    queryKeys?: readonly string[];
};
interface GeexTabDefaults {
    menu: GeexTabReuse;
    other: GeexTabReuse;
}
declare const GEEX_TAB_DEFAULTS: InjectionToken<GeexTabDefaults>;
declare function geexTabPath(url: string): string;
declare function geexTabKey(url: string, policy: GeexTabOptions): string;
declare class GeexTabPolicy {
    private readonly menus;
    private readonly defaults;
    menuPath(url: string): Menu[];
    resolve(url: string, snapshot?: ActivatedRouteSnapshot): GeexTabOptions;
    key(url: string, snapshot?: ActivatedRouteSnapshot): string;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexTabPolicy, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexTabPolicy>;
}
declare module "@angular/router" {
    interface RouteData {
        tab?: GeexTabOptions;
        pageIcon?: string | false;
    }
}

interface GeexTabCached extends ReuseTabCached {
    tabKey?: string;
    tabPolicy?: GeexTabOptions;
}
declare class GeexReuseTabService extends ReuseTabService {
    private readonly context;
    private readonly policy;
    private readonly cache;
    private active?;
    private listening;
    constructor();
    get curUrl(): string;
    getUrl(route: ActivatedRouteSnapshot): string;
    key(url: string, snapshot?: ActivatedRouteSnapshot): string;
    index(url: string): number;
    get(url?: string): GeexTabCached | null;
    saveCache(snapshot: ActivatedRouteSnapshot, handle: any, pos?: number): void;
    can(route: ActivatedRouteSnapshot): boolean;
    shouldAttach(route: ActivatedRouteSnapshot): boolean;
    retrieve(route: ActivatedRouteSnapshot): DetachedRouteHandle | null;
    shouldReuseRoute(future: ActivatedRouteSnapshot, current: ActivatedRouteSnapshot): boolean;
    init(): void;
    private synchronize;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexReuseTabService, never>;
    static ɵprov: _angular_core.ɵɵInjectableDeclaration<GeexReuseTabService>;
}

declare class GeexTabMenuDirective {
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexTabMenuDirective, never>;
    static ɵdir: _angular_core.ɵɵDirectiveDeclaration<GeexTabMenuDirective, "layout-default-nav[geexTabMenu]", never, {}, {}, never, never, true, never>;
}
declare class GeexTabsDirective implements OnInit, OnDestroy {
    private readonly host;
    private readonly router;
    private readonly reuse;
    private readonly tabs;
    private readonly policy;
    private readonly menuChanges;
    private originalClose?;
    private readonly originalContextMenu;
    private readonly originalTo;
    constructor();
    icon(item: ReuseItem): string | undefined;
    ngOnInit(): void;
    ngOnDestroy(): void;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexTabsDirective, never>;
    static ɵdir: _angular_core.ɵɵDirectiveDeclaration<GeexTabsDirective, "reuse-tab[geexTabs]", ["geexTabs"], {}, {}, never, never, true, never>;
}

type GeexReuseTabOptions = NonNullable<Parameters<typeof provideReuseTabConfig>[0]> & {
    defaults?: Partial<GeexTabDefaults>;
};
interface GeexDelonProvideOptions {
    router?: Type<Router>;
    reuseStrategy?: Type<RouteReuseStrategy>;
    appPermission?: GeexAppPermission;
    reuseTab?: GeexReuseTabOptions;
}
/**
 * Delon-coupled Core providers (Router subclass + ReuseTab + optional AppPermission).
 */
declare function provideGeexDelonBase(options?: GeexDelonProvideOptions): Array<Provider | EnvironmentProviders>;

declare abstract class GeexPageLayout {
    readonly title: _angular_core.InputSignal<string>;
    readonly parentUrl: _angular_core.InputSignal<string | undefined>;
    readonly headerTags: _angular_core.Signal<TemplateRef<void> | undefined>;
    readonly headerAction: _angular_core.Signal<TemplateRef<void> | undefined>;
    readonly headerInfo: _angular_core.Signal<TemplateRef<void> | undefined>;
    readonly headerTab: _angular_core.Signal<TemplateRef<void> | undefined>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexPageLayout, never>;
    static ɵdir: _angular_core.ɵɵDirectiveDeclaration<GeexPageLayout, never, never, { "title": { "alias": "title"; "required": true; "isSignal": true; }; "parentUrl": { "alias": "parentUrl"; "required": false; "isSignal": true; }; }, {}, ["headerTags", "headerAction", "headerInfo", "headerTab"], never, true, never>;
}
declare class GeexPageHeaderComponent {
    readonly title: _angular_core.InputSignal<string>;
    readonly parentUrl: _angular_core.InputSignal<string | undefined>;
    readonly recordName: _angular_core.InputSignal<string | null | undefined>;
    readonly recordUrl: _angular_core.InputSignal<string | undefined>;
    readonly tags: _angular_core.InputSignal<TemplateRef<void> | undefined>;
    readonly action: _angular_core.InputSignal<TemplateRef<void> | undefined>;
    readonly info: _angular_core.InputSignal<TemplateRef<void> | undefined>;
    readonly tab: _angular_core.InputSignal<TemplateRef<void> | undefined>;
    readonly showBack: _angular_core.InputSignal<boolean>;
    readonly backDisabled: _angular_core.InputSignal<boolean>;
    readonly backText: _angular_core.InputSignal<string | undefined>;
    readonly back: _angular_core.OutputEmitterRef<void>;
    protected readonly displayTitle: _angular_core.Signal<string>;
    protected readonly i18n: _delon_theme.AlainI18NService;
    protected readonly labels: GeexI18n;
    private readonly menus;
    private readonly router;
    private readonly route;
    private readonly titles;
    private readonly tabs;
    private readonly path;
    private readonly menuChanges;
    protected readonly ancestors: _angular_core.Signal<_delon_theme.Menu[]>;
    constructor();
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexPageHeaderComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<GeexPageHeaderComponent, "geex-page-header", never, { "title": { "alias": "title"; "required": true; "isSignal": true; }; "parentUrl": { "alias": "parentUrl"; "required": false; "isSignal": true; }; "recordName": { "alias": "recordName"; "required": false; "isSignal": true; }; "recordUrl": { "alias": "recordUrl"; "required": false; "isSignal": true; }; "tags": { "alias": "tags"; "required": false; "isSignal": true; }; "action": { "alias": "action"; "required": false; "isSignal": true; }; "info": { "alias": "info"; "required": false; "isSignal": true; }; "tab": { "alias": "tab"; "required": false; "isSignal": true; }; "showBack": { "alias": "showBack"; "required": false; "isSignal": true; }; "backDisabled": { "alias": "backDisabled"; "required": false; "isSignal": true; }; "backText": { "alias": "backText"; "required": false; "isSignal": true; }; }, { "back": "back"; }, never, ["*"], true, never>;
}

declare class ListPageLayoutComponent extends GeexPageLayout {
    protected readonly I18N: GeexI18n;
    private readonly host;
    private readonly measurementRequest;
    private readonly measured;
    loading: _angular_core.InputSignal<boolean>;
    total: _angular_core.InputSignal<number>;
    data: _angular_core.InputSignal<STData[]>;
    columns: _angular_core.InputSignal<STColumn<any>[]>;
    pi: _angular_core.InputSignal<number>;
    ps: _angular_core.InputSignal<number>;
    readonly selection: _angular_core.InputSignal<GeexListSelection<any>>;
    readonly selectedCountInput: _angular_core.InputSignal<number | null | undefined>;
    readonly selectedCount: _angular_core.Signal<number>;
    protected readonly canAct: _angular_core.Signal<boolean>;
    multiSort: _angular_core.InputSignal<boolean>;
    private readonly builtIn;
    private readonly projected;
    private readonly table;
    private readonly messages;
    private readonly xlsx;
    readonly page: _angular_core.InputSignal<STPage | undefined>;
    readonly scroll: _angular_core.InputSignal<{
        x?: string;
        y?: string;
    }>;
    private readonly selectableColumns;
    private readonly renderedWidths;
    readonly tableColumns: _angular_core.Signal<STColumn<any>[]>;
    readonly tableWidths: _angular_core.Signal<string[]>;
    readonly tableScroll: _angular_core.Signal<{
        x?: string;
        y?: string;
    }>;
    protected readonly trackRow: (_: number, row: STData) => unknown;
    readonly tableRows: _angular_core.Signal<{
        checked: boolean;
        disabled?: boolean;
        expand?: boolean;
        showExpand?: boolean;
        className?: string;
    }[]>;
    tableChange: _angular_core.OutputEmitterRef<STChange<any>>;
    refresh: _angular_core.OutputEmitterRef<void>;
    onChange(event: STChange): void;
    selectAll(): Promise<void>;
    exportSelected(): Promise<void>;
    get selectionMessageText(): string;
    get refreshLabel(): string;
    constructor();
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<ListPageLayoutComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<ListPageLayoutComponent, "list-page-layout", never, { "loading": { "alias": "loading"; "required": false; "isSignal": true; }; "total": { "alias": "total"; "required": false; "isSignal": true; }; "data": { "alias": "data"; "required": false; "isSignal": true; }; "columns": { "alias": "columns"; "required": false; "isSignal": true; }; "pi": { "alias": "pi"; "required": false; "isSignal": true; }; "ps": { "alias": "ps"; "required": false; "isSignal": true; }; "selection": { "alias": "selection"; "required": false; "isSignal": true; }; "selectedCountInput": { "alias": "selectedCount"; "required": false; "isSignal": true; }; "multiSort": { "alias": "multiSort"; "required": false; "isSignal": true; }; "page": { "alias": "page"; "required": false; "isSignal": true; }; "scroll": { "alias": "scroll"; "required": false; "isSignal": true; }; }, { "tableChange": "tableChange"; "refresh": "refresh"; }, ["projected"], ["[filters]", "[listNotice]", "[tableSummary]", "[selectedActions]", "[tableActions]", "st,nz-table", "[listExtra]"], true, never>;
}

/** Delon's XlsxService checks the global before falling back to its CDN. */
declare function loadXlsx(): Promise<typeof xlsx>;

declare class EditPageLayoutComponent<TForm extends FormGroup = FormGroup> extends GeexPageLayout {
    protected readonly I18N: GeexI18n;
    protected get labels(): {
        back?: string;
        save?: string;
        cancel?: string;
    } | undefined;
    readonly recordName: _angular_core.InputSignal<string | null | undefined>;
    readonly recordUrl: _angular_core.InputSignal<string | undefined>;
    readonly showBack: _angular_core.InputSignal<boolean>;
    readonly loading: _angular_core.InputSignal<boolean>;
    readonly form: _angular_core.InputSignal<TForm>;
    readonly saveAction: _angular_core.InputSignal<(form: NoInfer<TForm>) => Promise<boolean>>;
    readonly busy: _angular_core.InputSignal<Signal<boolean> | undefined>;
    readonly conflict: _angular_core.InputSignal<GeexEditConflict | undefined>;
    private readonly submitting;
    readonly saving: Signal<boolean>;
    readonly disabled: _angular_core.InputSignal<boolean>;
    readonly disabledHint: _angular_core.InputSignal<string | undefined>;
    readonly showSave: _angular_core.InputSignal<boolean>;
    readonly backText: _angular_core.InputSignal<string | undefined>;
    readonly saveText: _angular_core.InputSignal<string | undefined>;
    readonly fixedActions: _angular_core.InputSignal<boolean>;
    readonly back: _angular_core.OutputEmitterRef<void>;
    readonly saved: _angular_core.OutputEmitterRef<void>;
    private readonly lifetime;
    protected get canSave(): boolean;
    submit(): Promise<void>;
    private readonly footer;
    constructor();
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<EditPageLayoutComponent<any>, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<EditPageLayoutComponent<any>, "edit-page-layout", never, { "recordName": { "alias": "recordName"; "required": false; "isSignal": true; }; "recordUrl": { "alias": "recordUrl"; "required": false; "isSignal": true; }; "showBack": { "alias": "showBack"; "required": false; "isSignal": true; }; "loading": { "alias": "loading"; "required": false; "isSignal": true; }; "form": { "alias": "form"; "required": true; "isSignal": true; }; "saveAction": { "alias": "saveAction"; "required": true; "isSignal": true; }; "busy": { "alias": "busy"; "required": false; "isSignal": true; }; "conflict": { "alias": "conflict"; "required": false; "isSignal": true; }; "disabled": { "alias": "disabled"; "required": false; "isSignal": true; }; "disabledHint": { "alias": "disabledHint"; "required": false; "isSignal": true; }; "showSave": { "alias": "showSave"; "required": false; "isSignal": true; }; "backText": { "alias": "backText"; "required": false; "isSignal": true; }; "saveText": { "alias": "saveText"; "required": false; "isSignal": true; }; "fixedActions": { "alias": "fixedActions"; "required": false; "isSignal": true; }; }, { "back": "back"; "saved": "saved"; }, never, ["*", "[editActions]"], true, never>;
}

declare class EditLoadErrorComponent {
    protected readonly labels: {
        approvalStatus: {
            Default: string;
            Approved: string;
            Submitted: string;
        } & {
            get(x: string, notFoundValue?: string): string;
        };
        systemConfig: string;
        create: string;
        save: string;
        back: string;
        refresh: string;
        editLoadFailed: string;
        exception: {
            forbidden: string;
            forbiddenHint: string;
            notFound: string;
            notFoundHint: string;
            serverError: string;
            serverErrorHint: string;
            profile: string;
            switchAccount: string;
            home: string;
            retry: string;
        } & {
            get(x: string, notFoundValue?: string): string;
        };
        selectAll: string;
        selectAllHint: string;
        crossSelection: string;
        listPageFailed: string;
        pickFailed: string;
        selectionRemoved: string;
        export: string;
        exportFailed: string;
        query: string;
        resetFilters: string;
        activeFilters: string;
        yes: string;
        no: string;
        selection: string;
        clearSelection: string;
        expandFilters: string;
        collapseFilters: string;
        cancel: string;
        pagination: string;
        confirm: string;
        session: {
            changed: string;
            expired: string;
            logoutFailed: string;
        } & {
            get(x: string, notFoundValue?: string): string;
        };
        mutation: {
            unconfirmed: string;
            checkCreate: string;
            verifyCreateTitle: string;
            verifyCreate: string;
            notCreated: string;
            conflictTitle: string;
            comparison: string;
            reviewOnly: string;
            overwrite: string;
            field: string;
            baseline: string;
            latest: string;
            draft: string;
            unchanged: string;
            changedAgain: string;
            conflictMessage: string;
            draftChanged: string;
            selectionChanged: string;
            keepDraft: string;
            refreshData: string;
            missingId: string;
            selectOne: string;
            confirmDelete: string;
            success: string;
        } & {
            get(x: string, notFoundValue?: string): string;
        };
        http: {
            error: string;
            warning: string;
            graphqlError: string;
            graphqlPartial: string;
            unknown: string;
            status: {
                200: string;
                201: string;
                202: string;
                204: string;
                400: string;
                401: string;
                403: string;
                404: string;
                406: string;
                409: string;
                410: string;
                422: string;
                500: string;
                502: string;
                503: string;
                504: string;
            } & {
                get(x: string, notFoundValue?: string): string;
            };
        } & {
            get(x: string, notFoundValue?: string): string;
        };
        editDraft: {
            noChanges: string;
            saving: string;
            currentPage: string;
            unsavedTitle: string;
            discardWarning: string;
            keepEditing: string;
            discardChanges: string;
        } & {
            get(x: string, notFoundValue?: string): string;
        };
    } & {
        get(x: string, notFoundValue?: string): string;
    };
    readonly showBack: _angular_core.InputSignal<boolean>;
    readonly retry: _angular_core.OutputEmitterRef<void>;
    readonly back: _angular_core.OutputEmitterRef<void>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<EditLoadErrorComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<EditLoadErrorComponent, "geex-edit-load-error", never, { "showBack": { "alias": "showBack"; "required": false; "isSignal": true; }; }, { "retry": "retry"; "back": "back"; }, never, never, true, never>;
}

declare class GeexExceptionPageComponent {
    readonly illustration: _angular_core.InputSignal<NzExceptionStatusType>;
    readonly heading: _angular_core.InputSignal<string>;
    readonly description: _angular_core.InputSignal<string>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexExceptionPageComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<GeexExceptionPageComponent, "geex-exception-page", never, { "illustration": { "alias": "illustration"; "required": true; "isSignal": true; }; "heading": { "alias": "heading"; "required": true; "isSignal": true; }; "description": { "alias": "description"; "required": true; "isSignal": true; }; }, {}, never, ["[context]", "*"], true, never>;
}

declare const geexExceptionRoutes: Routes;

declare class DetailPageLayoutComponent extends GeexPageLayout {
    private readonly heading;
    constructor();
    readonly showBack: _angular_core.InputSignal<boolean>;
    readonly backText: _angular_core.InputSignal<string | undefined>;
    readonly back: _angular_core.OutputEmitterRef<void>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<DetailPageLayoutComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<DetailPageLayoutComponent, "detail-page-layout", never, { "showBack": { "alias": "showBack"; "required": false; "isSignal": true; }; "backText": { "alias": "backText"; "required": false; "isSignal": true; }; }, { "back": "back"; }, never, ["*", "[sidebar]"], true, never>;
}

/** Place inside the owning inline form so both rows share submission and reset. */
declare class GeexFilterBarComponent {
    readonly resetFilters: _angular_core.OutputEmitterRef<void>;
    readonly summary: _angular_core.InputSignal<readonly string[]>;
    protected readonly labels: GeexI18n;
    protected readonly expanded: _angular_core.ExtendedWritableSignal<boolean>;
    protected readonly extended: _angular_core.Signal<TemplateRef<void> | undefined>;
    static ɵfac: _angular_core.ɵɵFactoryDeclaration<GeexFilterBarComponent, never>;
    static ɵcmp: _angular_core.ɵɵComponentDeclaration<GeexFilterBarComponent, "geex-filter-bar", never, { "summary": { "alias": "summary"; "required": false; "isSignal": true; }; }, { "resetFilters": "resetFilters"; }, ["extended"], ["*", "[filterActions]"], true, never>;
}

type Predicate<T> = (value: T, index: number, array: readonly T[]) => boolean;
type Projection<T> = (value: T, index: number, array: readonly T[]) => number;
type Comparer<T> = (left: T, right: T) => number;
type NonCallable<D> = D extends (...args: never[]) => unknown ? never : D;
interface OrDefault<T> {
    (predicate?: Predicate<T>): T | undefined;
    <D>(defaultValue: NonCallable<D>): T | D;
    <D>(predicate: Predicate<T> | undefined, defaultValue: D): T | D;
}
interface ArrayQueries<T> {
    any(predicate?: Predicate<T>): boolean;
    average(transform?: Projection<T>): number;
    first(predicate?: Predicate<T>): T;
    firstOrDefault: OrDefault<T>;
    last(predicate?: Predicate<T>): T;
    lastOrDefault: OrDefault<T>;
    single(predicate?: Predicate<T>): T;
    singleOrDefault: OrDefault<T>;
    orderBy<K>(keySelector: (value: T) => K, comparer?: Comparer<T>): T[];
    orderByDescending<K>(keySelector: (value: T) => K, comparer?: Comparer<T>): T[];
    thenBy<K>(keySelector: (value: T) => K): T[];
    thenByDescending<K>(keySelector: (value: T) => K): T[];
}
declare global {
    interface ReadonlyArray<T> extends ArrayQueries<T> {
    }
    interface Array<T> extends ArrayQueries<T> {
        add(element: T): void;
        addRange(elements: T[]): void;
        aggregate<U>(accumulator: (accum: U, value?: T, index?: number, list?: T[]) => any, initialValue?: U): any;
        all(predicate: Predicate<T>): boolean;
        clear(): void;
        contains(element: T): boolean;
        count(predicate?: Predicate<T>): number;
        defaultIfEmpty(defaultValue?: T): T[];
        distinct(): T[];
        distinctBy(keySelector: (key: T) => string | number): T[];
        elementAt(index: number): T;
        toArray(): T[];
        elementAtOrDefault(index: number): T | undefined;
        except(source: T[]): T[];
        groupBy<TResult = T>(grouper: (key: T) => string | number, mapper?: (element: T) => TResult): {
            [key: string]: TResult[];
        };
        groupJoin<U, R>(list: List<U>, key1: (k: T) => any, key2: (k: U) => any, result: (first: T, second: List<U>) => R): R[];
        insert(index: number, element: T): void | Error;
        intersect(source: T[]): T[];
        linqJoin<U, R>(list: List<U>, key1: (key: T) => any, key2: (key: U) => any, result: (first: T, second: U) => R): R[];
        max(selector?: (value: T, index: number, array: T[]) => number): number;
        min(selector?: (value: T, index: number, array: T[]) => number): number;
        ofType<U>($type: any): List<U>;
        remove(element: T): boolean;
        removeAll(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
        removeAt(index: number): void;
        selectMany<U extends readonly unknown[]>(selector: (element: T, index: number) => U): U[number][];
        sequenceEqual(list: T[]): boolean;
        skip(amount: number): T[];
        skipWhile(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
        sum(transform?: Projection<T>): number;
        take(amount: number): T[];
        takeWhile(predicate: (value?: T, index?: number, list?: T[]) => boolean): T[];
        toLookup<TResult>(keySelector: (key: T) => string | number, elementSelector: (element: T) => TResult): {
            [key: string]: TResult[];
        };
        union(list: T[]): T[];
        where(predicate: Predicate<T>): T[];
        zip<U, TOut>(list: U[], result: (first: T, second: U) => TOut): TOut[];
    }
}

declare global {
    interface String {
        contains(this: string, value: string): boolean;
    }
}

declare module "@angular/core" {
    interface SignalExtensions<T> {
        toDebounced(debounceTimeInMs: number): ExtendedSignal<T>;
        toObservable(): Observable<T>;
    }
    type ExtendedSignal<T> = Signal<T> & SignalExtensions<T> & {
        toDeepSignal(): DeepSignal<T>;
    };
    type ExtendedWritableSignal<T> = WritableSignal<T> & SignalExtensions<T> & {
        toDeepSignal(): WritableDeepSignal<T>;
    };
    function signal<T>(initialValue: T, options?: CreateSignalOptions<T>): ExtendedWritableSignal<T>;
}
type IsRecord<T> = T extends object ? T extends unknown[] ? false : T extends Set<unknown> ? false : T extends Map<unknown, unknown> ? false : T extends Function ? false : true : false;
type IsUnknownRecord<T> = string extends keyof T ? true : number extends keyof T ? true : false;
type IsKnownRecord<T> = IsRecord<T> extends true ? (IsUnknownRecord<T> extends true ? false : true) : false;
type DeepSignal<T> = ExtendedSignal<T> & (IsKnownRecord<T> extends true ? Readonly<{
    [K in keyof T]: IsKnownRecord<T[K]> extends true ? DeepSignal<T[K]> : ExtendedSignal<T[K]>;
}> : unknown);
type WritableDeepSignal<T> = Signal<T> & WritableSignal<T> & (IsKnownRecord<T> extends true ? Readonly<{
    [K in keyof T]: IsKnownRecord<T[K]> extends true ? WritableDeepSignal<T[K]> : WritableSignal<T[K]>;
}> : unknown);
declare function deepSignal<T>(initialValue: T, options?: CreateSignalOptions<T>): WritableDeepSignal<T>;
declare function computedAsync<T>(computation: () => Observable<T> | Promise<T> | T | undefined | null): Signal<T | null>;

declare module "rxjs" {
    interface Observable<T> {
        lastValuePromise(this: this): Promise<T | undefined>;
        firstValuePromise(this: this): Promise<T | undefined>;
        toSignal(this: this, options?: ToSignalOptions<T> & {
            deep?: false;
            initialValue?: T;
            requireSync?: false;
        }): ExtendedSignal<T>;
        toSignal(this: this, options?: ToSignalOptions<T> & {
            deep?: true;
            initialValue?: T;
            requireSync?: false;
        }): DeepSignal<T>;
        pipeMap<R>(this: this, project: (value: T, index: number) => R | undefined): Observable<R | undefined>;
        pipeSwitchMap<R extends ObservableInput<any>>(this: this, project: (value: T, index: number) => R): Observable<ObservedValueOf<R>>;
        pipeFilter(this: this, predicate: (value: T, index: number) => boolean): Observable<T | undefined>;
    }
}

declare module "@angular/router" {
    interface ActivatedRouteSnapshot {
        getResolvedUrl(): string;
        getConfiguredUrl(): string;
        getDeepestRouteConfig(): GeexRoute | null;
    }
    interface RouteData extends Data {
        reuse?: boolean;
        title?: string;
    }
    interface NavigationBehaviorOptions {
        forceReload?: boolean;
        closeCurrentTab?: boolean;
    }
    type GeexRoutes = GeexRoute[];
    interface GeexRoute extends Route {
        data?: RouteData;
    }
    interface Router {
        navigationReload: WritableSignal<NavigationEnd | undefined>;
    }
}
declare module "@angular/forms" {
    type IsArray<TValue> = TValue extends Array<any> ? true : false;
    type IsObject<TValue> = TValue extends object ? (TValue extends Array<any> ? false : TValue extends Date ? false : true) : false;
    type TypedAbstractControl<TValue> = IsArray<TValue> extends true ? TypedFormArray<TValue extends Array<infer U> ? U : never> & FormControl<TValue> : IsObject<TValue> extends true ? TypedFormGroup<TValue> & FormControl<TValue> : FormControl<TValue>;
    interface TypedFormGroup<TValue> extends FormGroup {
        controls: {
            [K in keyof TValue]: TypedAbstractControl<TValue[K]>;
        };
        value: TValue;
    }
    interface TypedFormArray<TValue> extends FormArray {
        controls: Array<TypedAbstractControl<TValue>>;
        value: Array<TValue>;
    }
    type ValueOrTypedAbstractControl<T> = {
        [key in keyof T]: FormControl<T[key]> | ValueOrTypedAbstractControl<T[key]>;
    };
    interface FormBuilder {
        build<T>(controls: ValueOrTypedAbstractControl<T>, options?: AbstractControlOptions | null): GeexTypedFormGroup<T>;
    }
}

declare module "@delon/abc/st" {
    interface STColumn<T extends STData = any> {
        /** Full business value of a custom cell, without buttons or markup. */
        exportValue?: (row: T) => string | number;
    }
    interface STComponent {
        exportAll: (opt?: STExportOptions) => Promise<void>;
        $exportData: Observable<any[]>;
    }
}

declare function extract<TActual = any, T = any>(object: TActual, properties: Partial<Record<keyof (T | TActual), true>>): Partial<T>;
declare global {
    type Hint<T> = Maybe<T>;
    function extract<TActual = any, T = any>(object: TActual, properties: Partial<Record<keyof (T | TActual), true>>): Partial<T>;
    interface Date {
        add: (value: {
            years?: number;
            months?: number;
            weeks?: number;
            days?: number;
            hours?: number;
            minutes?: number;
            seconds?: number;
            milliseconds?: number;
        }) => Date;
        format(format: string): string;
        getTotalMonth(): number;
    }
    interface Array<T> {
        flatMapDeep<U>(this: this, iteratee: (value: T, index: number, array: T[]) => U[], thisArg?: any): U[];
    }
    interface ArrayConstructor {
        range(start: number, end: number): number[];
    }
    interface Number {
        hasFlag(...flags: number[]): boolean;
        hasNoFlag(...flags: number[]): boolean;
    }
    interface String {
        trimEnd(strToTrim: string): string;
    }
}
declare function assertIsDefined<T>(val: T): asserts val is NonNullable<T>;
declare function assertIsArray<T>(val: T | T[]): asserts val is T[];
declare function assert<T>(_val: any): asserts _val is T;
declare function assertIsNotArray<T>(val: T | T[]): asserts val is T;
type PropertyAccessType = "create" | "modify" | "delete" | "assignment";
declare function deepProxy<T>(obj: T, callback: (type: PropertyAccessType, param: {
    target: any;
    key: string | number | symbol;
    value: any;
}) => void): any;
declare function isRecord<TValue = any>(value: unknown): value is Record<string, TValue>;

declare global {
    interface Blob {
        computeChecksumMd5(this: Blob): Promise<string>;
    }
}

declare function provideGeexExtensions(): void;

declare const GEEX_MOBILE_PATH_SUFFIX: InjectionToken<string>;

declare const GEEX_SUPER_ADMIN_USER_ID: InjectionToken<string>;

declare const GEEX_EXCEPTION_403_PROFILE_PATH: InjectionToken<string>;
declare const GEEX_EXCEPTION_403_PROFILE_LABEL: InjectionToken<string>;
declare const GEEX_EXCEPTION_LOGIN_PATH: InjectionToken<string>;

declare global {
    var geex: GeexModules;
    interface Window {
        geex: GeexModules;
    }
}
/**
 * Expose package `geex` on globalThis/window via a live getter.
 * Must not copy the value at bind time — `geex` is only assigned inside `configGeex`.
 */
declare function bindGeexGlobal(): void;

declare const exports$1: Record<string, any>;

export { BusinessComponentBase, DebuggerBlockerService, DetailPageLayoutComponent, EditLoadErrorComponent, EditPageLayoutComponent, ExtensionModule, GEEX_AFTER_LOGIN_NAVIGATE, GEEX_API_BASE_URL, GEEX_APOLLO_CACHE, GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS, GEEX_APP_MENU_SETTING, GEEX_APP_NAME_SETTING, GEEX_APP_PERMISSION, GEEX_BLOCK_DEBUGGER, GEEX_CANCEL_AUTHENTICATION_DOCUMENT, GEEX_DEFAULT_HTTP_STATUS_MESSAGES, GEEX_DEFAULT_MENUS, GEEX_EXCEPTION_403_PROFILE_LABEL, GEEX_EXCEPTION_403_PROFILE_PATH, GEEX_EXCEPTION_500_PATH, GEEX_EXCEPTION_LOGIN_PATH, GEEX_HTTP_STATUS_MESSAGES, GEEX_I18N, GEEX_I18N_PACKS, GEEX_I18N_SERVICE, GEEX_LOCALIZATION_DATA_SETTING, GEEX_LOCALIZATION_LANGUAGE_SETTING, GEEX_LOGIN_PATH, GEEX_MENU_CONTRIBUTIONS, GEEX_MOBILE_PATH_SUFFIX, GEEX_MODULE_CONTRIBUTIONS, GEEX_PROFILE_LABEL, GEEX_PROFILE_PATH, GEEX_SESSION_TERMINATED_COPY, GEEX_STARTUP_OPTIONS, GEEX_SUPER_ADMIN_USER_ID, GEEX_TAB_DEFAULTS, Geex, GeexAuthLogin, GeexAuthLogout, GeexDataChanges, GeexEditConflict, GeexExceptionPageComponent, GeexFieldTextDirective, GeexFilterBarComponent, GeexHttpInterceptor, GeexI18nService, GeexListSelection, GeexModuleActivation, GeexMutation, GeexOAuthStorage, GeexPageHeaderComponent, GeexReuseTabService, GeexReuseTabStrategy, GeexRouter, GeexStartupService, GeexSubscriptionConnection, GeexTabMenuDirective, GeexTabPolicy, GeexTabService, GeexTabsDirective, GeexTranslateLoader, I18N, GeexI18nService as I18NService, ListPageLayoutComponent, ListPageParams, ModalComponentBase, RECONCILED_CREATE, RoutedComponent, RoutedEditComponent, RoutedListComponent, SILENT_REQUEST, SilentApollo, TreeTableComponentBase, applyEnvironmentOverrides, assert, assertIsArray, assertIsDefined, assertIsNotArray, bindGeexGlobal, canLeaveGeexEdit, canLeaveGeexForms, cancelAuthenticationMutation, changedFields, computedAsync, configGeex, confirmDiscard, createGeexGraphqlErrorLink, createGeexHttpApolloOptions, createGeexInMemoryCache, createGeexSilentContextLink, createGeexUploadHttpLink, createGeexUriLink, createGeexWsApolloOptions, createUiModule, deepProxy, deepSignal, extract, geex, geexApolloDefaultOptions, geexDefaultTypePolicies, geexExceptionRoutes, geexTabKey, geexTabPath, guardedSignal, injectGeexCanLeave, injectGeexListRefresh, isGeexConflict, isGeexSilentOperation, isRecord, isRouteActive, loadEnvironmentOverrides, loadXlsx, mergeGeexI18nPacks, moduleEnabledGuard, passwordDigest, provideGeexApollo, provideGeexApolloTypePolicies, provideGeexCommon, provideGeexDelonBase, provideGeexExtensions, provideGeexHttp, provideGeexI18n, provideGeexMenus, provideGeexModuleContribution, provideGeexStartup, registerModalForm, requireListPage, exports$1 as rison };
export type { BatchOperationName, DeepSignal, GeexApolloCacheOptions, GeexApolloLinkOptions, GeexApolloTypePolicyContribution, GeexAppPermission, GeexCloseTabOptions, GeexConflict, GeexDelonProvideOptions, GeexEnvironmentOverridesOptions, GeexExtensions, GeexFieldChange, GeexFieldText, GeexGraphqlErrorHandler, GeexHint, GeexHttpProvideOptions, GeexI18n, GeexI18nProvideOptions, GeexListPage, GeexMenuContribution, GeexMenuContributionContext, GeexMenuItem, GeexModule, GeexModuleContribution, GeexModuleContributionContext, GeexModuleMap, GeexModules, GeexMutationContext, GeexOverrides, GeexReuseTabOptions, GeexSessionTerminatedCopy, GeexStartupI18nAdapter, GeexStartupOptions, GeexTabCached, GeexTabDefaults, GeexTabOptions, GeexTabReuse, GeexTypePolicies, GeexTypedFormGroup, IdentityClaims, LangObject, PropertyAccessType, ProvideGeexApolloOptions, RouteParams, RouteParamsMappings, SubscriptionConnectionState, TenantIssue, UiModule, WritableDeepSignal };
//# sourceMappingURL=index.d.ts.map
