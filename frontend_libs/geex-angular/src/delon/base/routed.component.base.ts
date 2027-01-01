import { Location } from "@angular/common";
import { ChangeDetectorRef, DestroyRef, ErrorHandler, Injectable, WritableSignal, effect, inject, signal } from "@angular/core";
import { FormBuilder, FormControl, type TypedFormGroup } from "@angular/forms";
import { ActivatedRoute, Params } from "@angular/router";
import { ReuseTabService } from "@delon/abc/reuse-tab";
import { LoadingService } from "@delon/abc/loading";
import { TitleService } from "@delon/theme";
import { match } from "ts-pattern";
import { GeexDataChanges } from "../../data-changes";
import rison from "../../rison";

import { geexTabPath } from "../router/geex-tab-policy";
import { GeexTabService, isRouteActive } from "../router/geex-tab.service";
import { BusinessComponentBase } from "./business.component.base";

function geexIsEqual(a: unknown, b: unknown): boolean {
  if (Object.is(a, b)) {
    return true;
  }
  try {
    return JSON.stringify(a) === JSON.stringify(b);
  } catch {
    return false;
  }
}

type ParamMappingValue<TValue> = {
  position: "pathParams" | "queryParams" | "fragment";
  default?: TValue;
  /** Preserve text for nullable query fields whose default does not indicate their type. */
  type?: string extends TValue ? "string" : never;
};

export type RouteParamsMappings<TParams extends {}> = {
  [Key in keyof TParams]: ParamMappingValue<TParams[Key]>;
};

export type RouteParams = {
  pathParams?: Params;
  queryParams?: Params;
  fragment?: string;
};

@Injectable()
export abstract class RoutedComponent<TParams extends {}> extends BusinessComponentBase<TParams> {
  abstract routeParamsMappings: RouteParamsMappings<TParams>;
  defaultParams!: TParams;
  paramsForm!: TypedFormGroup<TParams>;
  declare params: WritableSignal<TParams>;
  title = signal<string | undefined>(undefined);
  protected cdr = inject(ChangeDetectorRef);
  protected fb = inject(FormBuilder);
  protected loading = signal(false);
  protected readonly routeLoadFailed = signal(false);
  protected loadingSrv = inject(LoadingService);
  protected location = inject(Location);
  protected reuseTabSrv = inject(ReuseTabService);
  protected route = inject(ActivatedRoute);
  protected titleSrv = inject(TitleService);
  protected readonly tabs = inject(GeexTabService);
  private readonly routeErrors = inject(ErrorHandler);
  private loadId = 0;
  protected loadedUrl?: string;

  private readonly changes = inject(GeexDataChanges);
  private readonly changeLifetime = inject(DestroyRef);
  protected readonly changeTypes: readonly string[] = [];
  protected async checkDataChange(_current: () => boolean): Promise<void> {}
  protected changeBusy(): boolean { return this.loading() || this.mutation.pending(); }

  async ngOnInit(): Promise<void> {
    if (this.changeTypes.length) this.changes.watch(this.changeLifetime, {
      types: this.changeTypes,
      active: () => isRouteActive(this.router, this.route),
      busy: () => this.changeBusy(),
      check: current => this.checkDataChange(current),
    });
    this.defaultParams = Object.fromEntries(
      Object.entries(this.routeParamsMappings).map(([key, mapping]) => [key, (mapping as ParamMappingValue<unknown>).default]),
    ) as TParams;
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

  protected async retryRouteLoad(): Promise<void> {
    if (this.routeLoadFailed() && !this.loading()) await this.handleRouteReload();
  }

  /** Full route-reload pipeline; override to replace navigation side effects. */
  protected async handleRouteReload(): Promise<void> {
    const navigation = this.router.navigationReload() as { extras?: { forceReload?: boolean } } | undefined;
    if (!isRouteActive(this.router, this.route)) return;
    const url = this.router.url;
    if (this.loadedUrl && !navigation?.extras?.forceReload) {
      if (this.loadedUrl === url) return;
      // A path-only editor must not rebind a dirty form when an obsolete query or fragment changes.
      if (this.route.snapshot.routeConfig?.data?.["tab"]?.reuse === "path" &&
          Object.keys(this.routeParamsMappings).every(key => this.routeParamsMappings[key as keyof TParams].position === "pathParams") &&
          geexTabPath(this.loadedUrl) === geexTabPath(url)) return;
    }
    const load = ++this.loadId;
    this.loadedUrl = url;
    this.loading.set(true);
    this.routeLoadFailed.set(false);
    try {
      const routeParams = {
        pathParams: await (this.route.params as any).firstValuePromise(),
        queryParams: await (this.route.queryParams as any).firstValuePromise(),
        fragment: await (this.route.fragment as any).firstValuePromise(),
      };
      if (load !== this.loadId) return;
      const params = await this.resolve(routeParams);
      if (load !== this.loadId) return;
      this.syncParamsForm(params);
      this.params.set(params);
      await this.beforeOnRouted(params);
      if (load !== this.loadId) return;
      await this.onRouted(params);
      if (load !== this.loadId) return;
      await this.afterOnRouted(params);
      if (load !== this.loadId) return;
      const title = this.title();
      if (title && this.router.url === url && isRouteActive(this.router, this.route)) this.reuseTabSrv.title = title;
    } catch (error) {
      if (load !== this.loadId) return;
      this.routeLoadFailed.set(true);
      this.loadedUrl = undefined;
      this.onRouteLoadFailed();
      this.routeErrors.handleError(error);
    } finally {
      if (load === this.loadId) {
        this.loading.set(false);
        this.cdr.markForCheck();
      }
    }
  }

  protected onRouteLoadFailed(): void {}

  protected syncParamsForm(params: TParams): void {
    this.paramsForm.reset(params, { emitEvent: false });
  }

  protected beforeOnRouted(_params: TParams): void | Promise<void> {}

  protected afterOnRouted(_params: TParams): void | Promise<void> {}

  protected buildParamsForm(defaults: TParams): TypedFormGroup<TParams> {
    return this.fb.group(
      Object.fromEntries(Object.entries(defaults).map(x => [x[0], new FormControl(x[1])])),
    ) as TypedFormGroup<TParams>;
  }

  protected decodeQueryParam(raw: string, defaultValue?: unknown, type?: "string"): unknown {
    // Direct links can contain ordinary text. Only quoted strings need Rison unescaping.
    if ((type === "string" || typeof defaultValue === "string") && typeof raw === "string") {
      return raw.startsWith('"') && raw.endsWith('"') ? rison.decode_query_param(raw) : raw;
    }
    return rison.decode(raw);
  }

  async resolve({ pathParams, queryParams, fragment }: RouteParams): Promise<TParams> {
    const params = {} as TParams;

    if (this.routeParamsMappings) {
      const mappings = Object.entries<ParamMappingValue<any>>(this.routeParamsMappings);

      mappings.forEach(([key, mappingValue]) => {
        const value = match(mappingValue.position)
          .with("pathParams", () => pathParams?.[key])
          .with("queryParams", () => {
            const raw = queryParams?.[key];
            if (raw == null || (raw === "" && mappingValue.type !== "string")) return undefined;
            return this.decodeQueryParam(raw, mappingValue.default, mappingValue.type);
          })
          .with("fragment", () => fragment)
          .exhaustive();

        (params as any)[key] = value ?? mappingValue.default;
      });
    }

    return params;
  }

  refresh(): any {
    return this.navigateWithParams(this.paramsForm.value as TParams);
  }

  protected navigateWithParams(params: TParams) {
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
    } as any);
  }

  reset() {
    this.paramsForm.reset(this.defaultParams, { emitEvent: false });
    this.refresh();
  }

  abstract onRouted(params: TParams): void | Promise<void>;

  paramsToRouteParams(params: TParams): RouteParams {
    const routeParams: RouteParams = { pathParams: {}, queryParams: {}, fragment: undefined };
    const mappings = Object.entries<ParamMappingValue<any>>(this.routeParamsMappings);

    mappings.forEach(([key, mappingValue]) => {
      const paramValue = (params as any)[key] ?? mappingValue.default;
      const defaultParamValue = (this.defaultParams as any)[key];

      if (paramValue == undefined || this.isEqualToDefault(paramValue, defaultParamValue)) {
        return;
      }

      match(mappingValue.position)
        .with("pathParams", () => ((routeParams.pathParams as any)[key] = paramValue))
        .with("queryParams", () => ((routeParams.queryParams as any)[key] = paramValue))
        .with("fragment", () => (routeParams.fragment = paramValue))
        .exhaustive();
    });

    return routeParams;
  }

  protected isEqualToDefault(value: any, defaultValue: any): boolean {
    return geexIsEqual(value, defaultValue);
  }
}
