import { Location } from "@angular/common";
import { inject, Injectable } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { ActivatedRoute, CanDeactivateFn, NavigationEnd, RouteReuseStrategy, NavigationExtras, Router, UrlTree } from "@angular/router";
import { ReuseTabService } from "@delon/abc/reuse-tab";
import { Subject } from "rxjs";
import { GeexTabPolicy } from "./geex-tab-policy";

import type { GeexEditDraft } from "../base/routed-edit.component.base";

const switchTab = Symbol("geex.switchTab");
type EditPage = { draft: Pick<GeexEditDraft<object>, "dirty" | "pending" | "canLeave"> };

export const canLeaveGeexEdit: CanDeactivateFn<EditPage> = async (page, current) => {
  const navigation = inject(Router).currentNavigation();
  if (navigation?.extras.info === switchTab && inject(RouteReuseStrategy).shouldDetach(current)) return true;
  if (!await page.draft.canLeave()) return false;
  if (navigation) navigation.extras.closeCurrentTab = true;
  return true;
};

export function isRouteActive(router: Router, source: ActivatedRoute): boolean {
  const contains = (route: ActivatedRoute): boolean => route === source || route.children.some(contains);
  return contains(router.routerState.root);
}

export function cachedEditor(handle: unknown): EditPage["draft"] | undefined {
  const page = (handle as { componentRef?: { instance?: Partial<EditPage> } } | null)?.componentRef?.instance;
  return typeof page?.draft?.canLeave === "function" ? page.draft : undefined;
}

interface TabOrigin { key: string; url: string; }
interface TabContext { url: string; origin: TabOrigin; }
/** The editor can finish after its list has already been reattached. */
@Injectable({ providedIn: "root" })
export class ListInvalidation {
  private readonly location = inject(Location);
  readonly saved = new Subject<string>();

  get originKey(): string | undefined {
    return (this.location.getState() as { geexTab?: TabContext })?.geexTab?.origin?.key;
  }
}

export interface GeexCloseTabOptions {
  fallbackUrl: string;
  refreshOrigin?: boolean;
  /** The page that initiated an asynchronous close. Its URL may already belong to a new instance. */
  source?: ActivatedRoute;
}

@Injectable({ providedIn: "root" })
export class GeexTabService {
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly reuse = inject(ReuseTabService);
  private readonly policy = inject(GeexTabPolicy);
  private readonly origins = new Map<string, TabOrigin>();

  constructor() {
    this.router.events.pipe(takeUntilDestroyed()).subscribe(event => {
      if (!(event instanceof NavigationEnd)) return;
      const context = (this.location.getState() as { geexTab?: TabContext })?.geexTab;
      if (context?.url === this.router.url && context.origin?.url?.startsWith("/") && !context.origin.url.startsWith("//")) {
        this.origins.set(this.currentKey(), context.origin);
      }
    });
  }

  private currentKey(): string {
    return this.policy.key(this.router.url, this.router.routerState.snapshot.root);
  }

  private contextFor(url: string): { geexTab?: TabContext } {
    const item = this.reuse.get(url);
    const key = this.policy.key(url, item?._snapshot);
    const origin = item ? this.origins.get(key) : undefined;
    return origin ? { geexTab: { url, origin } } : {};
  }

  async open(commands: any[], extras: NavigationExtras = {}): Promise<boolean> {
    const tree = this.router.createUrlTree(commands, extras);
    const url = this.router.serializeUrl(tree);
    const item = this.reuse.get(url);
    const key = this.policy.key(url, item?._snapshot);
    const retained = item && this.policy.resolve(url, item._snapshot).reuse !== "none" ? this.origins.get(key) : undefined;
    const origin = retained ?? { key: this.currentKey(), url: this.router.url };
    return this.router.navigateByUrl(tree, { ...extras, info: switchTab, state: { ...extras.state, geexTab: { url, origin } } });
  }

  async activate(url: string): Promise<boolean> {
    return this.switchTo(url, false);
  }

  private switchTo(url: string, replaceUrl: boolean): Promise<boolean> {
    return this.router.navigateByUrl(url, { info: switchTab, replaceUrl, state: this.contextFor(url) });
  }

  async openMenu(url: string | UrlTree): Promise<boolean> {
    const requested = typeof url === "string" ? url : this.router.serializeUrl(url);
    if (/[?#]/.test(requested)) return this.activate(requested);
    return this.activate(this.reuse.get(requested)?.url ?? requested);
  }

  async closeCurrent(options: GeexCloseTabOptions): Promise<boolean> {
    const source = options.source;
    if (source && !isRouteActive(this.router, source)) {
      const item = this.reuse.items.find(candidate => candidate._handle && candidate._snapshot === source.snapshot);
      if (!item || this.policy.key(item.url, item._snapshot) === this.currentKey()) return false;
      const draft = cachedEditor(item._handle);
      if (draft?.pending() || draft?.dirty) return false;
      return this.close(item.url);
    }
    const closingUrl = this.router.url;
    const closingKey = this.currentKey();
    const restored = (this.location.getState() as { geexTab?: TabContext })?.geexTab;
    const origin = restored?.url === closingUrl ? restored.origin : this.origins.get(closingKey);
    const destination = origin?.key !== closingKey && origin?.url ? origin.url : options.fallbackUrl;
    const succeeded = await this.router.navigateByUrl(destination, {
      replaceUrl: true, forceReload: options.refreshOrigin, state: this.contextFor(destination),
    });
    if (!succeeded || this.currentKey() === closingKey) return false;
    this.reuse.close(closingUrl, true);
    this.origins.delete(closingKey);
    return true;
  }

  async close(url: string, includeNonCloseable = false): Promise<boolean> {
    const item = this.reuse.get(url);
    if (!item || (!includeNonCloseable && !item.closable)) return false;
    const key = this.policy.key(item.url, item._snapshot);
    if (key === this.currentKey()) {
      const index = this.reuse.index(url);
      const adjacent = this.reuse.items[index + 1] ?? this.reuse.items[index - 1];
      if (!adjacent) return false;
      return this.closeCurrent({ fallbackUrl: adjacent.url });
    }
    const draft = cachedEditor(item._handle);
    if (draft?.pending()) return draft.canLeave();
    if (draft?.dirty) {
      // Reattaching replaces the cached handle. Only discard the same draft after a successful return.
      const returnUrl = this.router.url;
      if (!await this.switchTo(item.url, true) || this.currentKey() !== key) return false;
      if (!await draft.canLeave() || this.currentKey() !== key) return false;
      if (!await this.switchTo(returnUrl, true) || this.router.url !== returnUrl) return false;
      if (cachedEditor(this.reuse.get(url)?._handle) !== draft || draft.pending()) return false;
    }
    this.origins.delete(key);
    return this.reuse.close(item.url, includeNonCloseable);
  }

  async closeOthers(url: string, rightOnly: boolean, includeNonCloseable = false): Promise<boolean> {
    const index = this.reuse.index(url);
    if (index < 0) return false;
    const candidates = this.reuse.items.filter((item, i) =>
      i !== index && (!rightOnly || i > index) && (includeNonCloseable || item.closable));
    if (candidates.some(item => this.policy.key(item.url, item._snapshot) === this.currentKey())) {
      if (!await this.activate(url)) return false;
    }
    for (const item of candidates) {
      if (!await this.close(item.url, includeNonCloseable)) return false;
    }
    return true;
  }
}
