import { Location } from "@angular/common";
import { inject, Injectable } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { ActivatedRoute, CanDeactivateFn, NavigationEnd, RouteReuseStrategy, NavigationExtras, Router, UrlTree } from "@angular/router";
import { ReuseTabService } from "@delon/abc/reuse-tab";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzModalService } from "ng-zorro-antd/modal";
import { Subject } from "rxjs";
import { canLeaveGeexForms, confirmDiscard } from "../base/form-modal";
import { GEEX_I18N } from "../tokens";
import { GeexTabPolicy } from "./geex-tab-policy";

const switchTab = Symbol("geex.switchTab");

interface EditPage {
  readonly dirty: boolean;
  readonly saving: boolean;
  canLeave(): Promise<boolean>;
}

/** Use this in a page field initializer. The page owns the draft and its saved baseline. */
export function injectGeexCanLeave(page: Pick<EditPage, "dirty" | "saving">, title?: () => string | undefined) {
  const i18n = inject(GEEX_I18N);
  const messages = inject(NzMessageService);
  const modal = inject(NzModalService);
  const tabs = inject(ReuseTabService, { optional: true });
  const router = inject(Router);
  let confirmation: Promise<boolean> | undefined;
  return async (): Promise<boolean> => {
    const labels = i18n.Geex.editDraft;
    if (page.saving) {
      messages.info(labels.saving);
      return false;
    }
    if (!page.dirty) return true;
    const name = tabs?.get(router.url)?.title.text;
    const current = name && name !== router.url ? name : labels.currentPage;
    confirmation ??= confirmDiscard(modal, labels, current, title?.())
      .finally(() => confirmation = undefined);
    return confirmation;
  };
}

export const canLeaveGeexEdit: CanDeactivateFn<EditPage> = async (page, current) => {
  const navigation = inject(Router).currentNavigation();
  const info = navigation?.extras.info;
  const keepEditor = info === switchTab && inject(RouteReuseStrategy).shouldDetach(current);
  if (!await canLeaveGeexForms()) return false;
  if (keepEditor) return true;
  if (!await page.canLeave()) return false;
  if (navigation) navigation.extras.closeCurrentTab = true;
  return true;
};

export function isRouteActive(router: Router, source: ActivatedRoute): boolean {
  const contains = (route: ActivatedRoute): boolean => route === source || route.children.some(contains);
  return contains(router.routerState.root);
}

export function cachedEditor(handle: unknown): EditPage | undefined {
  const page = (handle as { componentRef?: { instance?: EditPage } } | null)?.componentRef?.instance;
  return typeof page?.canLeave === "function" ? page : undefined;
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

/** Capture the original list while opening a composite page, before navigation can change history.state. */
export function injectGeexListRefresh(): () => void {
  const lists = inject(ListInvalidation);
  const origin = lists.originKey;
  return () => { if (origin) lists.saved.next(origin); };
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
      const editor = cachedEditor(item._handle);
      if (editor?.saving || editor?.dirty) return false;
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
    const editor = cachedEditor(item._handle);
    if (editor?.saving) return editor.canLeave();
    if (editor?.dirty) {
      // Reattaching replaces the cached handle. Only discard the same editor after a successful return.
      const returnUrl = this.router.url;
      if (!await this.switchTo(item.url, true) || this.currentKey() !== key) return false;
      if (!await editor.canLeave() || this.currentKey() !== key) return false;
      if (!await this.switchTo(returnUrl, true) || this.router.url !== returnUrl) return false;
      if (cachedEditor(this.reuse.get(url)?._handle) !== editor || editor.saving) return false;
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
