import { DOCUMENT } from "@angular/common";
import { DestroyRef, Directive, inject, isDevMode, NgZone, OnDestroy, OnInit } from "@angular/core";
import { toSignal } from "@angular/core/rxjs-interop";
import { Router } from "@angular/router";
import { ReuseItem, ReuseTabComponent, ReuseTabService } from "@delon/abc/reuse-tab";
import { MenuService } from "@delon/theme";
import { firstValueFrom, from } from "rxjs";
import { inspectPageRegions } from "../layout/page-regions";
import { GeexTabPolicy } from "./geex-tab-policy";
import { GeexTabService } from "./geex-tab.service";
import { pageTypeIcons, tabPageType } from "./tab-page-type";

function iconName(value: unknown): string | undefined {
  return typeof value === "string" ? value.trim() || undefined : undefined;
}

@Directive({
  selector: "layout-default-nav[geexTabMenu]",
  standalone: true,
  providers: [{ provide: Router, useFactory: () => {
    const router = inject(Router, { skipSelf: true });
    const tabs = inject(GeexTabService);
    return new Proxy(router, { get(target, property) {
      if (property === "navigateByUrl") return tabs.openMenu.bind(tabs);
      const value = Reflect.get(target, property, target);
      return typeof value === "function" ? value.bind(target) : value;
    } });
  } }],
})
export class GeexTabMenuDirective {}

@Directive({ selector: "reuse-tab[geexTabs]", exportAs: "geexTabs", standalone: true })
export class GeexTabsDirective implements OnInit, OnDestroy {
  private readonly host = inject(ReuseTabComponent);
  private readonly router = inject(Router);
  private readonly reuse = inject(ReuseTabService);
  private readonly tabs = inject(GeexTabService);
  private readonly policy = inject(GeexTabPolicy);
  // Delon can refresh menu entries in place and emit the same array.
  private readonly menuChanges = toSignal(inject(MenuService).change, { equal: () => false });
  private originalClose?: ReuseTabComponent["canClose"];
  private readonly originalContextMenu = this.host.contextMenuChange;
  private readonly originalTo = this.host._to;

  constructor() {
    if (isDevMode()) {
      const doc = inject(DOCUMENT);
      const dispose = inject(NgZone).runOutsideAngular(() => inspectPageRegions(doc));
      inject(DestroyRef).onDestroy(dispose);
    }
  }

  private route(item: ReuseItem) {
    const snapshot = item.url === this.router.url ? this.router.routerState.snapshot.root : this.reuse.get(item.url)?._snapshot;
    return snapshot && this.reuse.getTruthRoute(snapshot);
  }

  prefixIcon(item: ReuseItem): string | undefined {
    const prefixIcon = this.route(item)?.data["prefixIcon"];
    if (prefixIcon !== undefined) return iconName(prefixIcon);

    this.menuChanges();
    const path = this.policy.menuPath(item.url, true);
    const icon = path.at(-1)?.icon ?? path.at(-2)?.icon;
    return typeof icon === "object" && icon?.type === "icon" ? iconName(icon.value) : undefined;
  }

  suffixIcon(item: ReuseItem): string | undefined {
    const route = this.route(item);
    if (!route) return undefined;
    const suffixIcon = route.data["suffixIcon"];
    if (suffixIcon !== undefined) return iconName(suffixIcon);
    const type = tabPageType(route)();
    return type && pageTypeIcons[type];
  }

  ngOnInit(): void {
    this.originalClose = this.host.canClose;
    this.host.canClose = options => from((async () => {
      if (this.originalClose && !await firstValueFrom(this.originalClose(options))) return false;
      if (await this.tabs.close(options.item.url, options.includeNonCloseable)) this.host.close.emit(options.item);
      return false;
    })());
    this.host._to = (index, callback) => {
      const item = this.host.list[index];
      if (!item) return;
      void this.tabs.activate(item.url).then(success => {
        if (!success) return;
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
        .then(success => { if (success) this.host.close.emit(null); });
    };
  }

  ngOnDestroy(): void {
    this.host.canClose = this.originalClose;
    this.host.contextMenuChange = this.originalContextMenu;
    this.host._to = this.originalTo;
  }
}
