import { Component, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { GeexTabPolicy } from "../router/geex-tab-policy";
import { ListInvalidation } from "../router/geex-tab.service";
import { addDays, startOfDay } from "date-fns";
import { STChange } from "@delon/abc/st";
import { cloneDeep, isEqual } from "lodash-es";
import type { Apollo, TypedDocumentNode } from "apollo-angular";

import { GeexHint } from "../types";
import { GeexListPage, IncompleteListPageError, requireListPage } from "./list-page";
import { GeexListSelection, listFilters } from "./list-selection";
import { RoutedComponent } from "./routed.component.base";

export class ListPageParams<T> {
  pi?: number;
  ps?: number;
  /** Host GraphQL sort input; kept loose to match module-specific SortInput types. */
  sort?: any;
}

@Component({ template: "", standalone: true })
export abstract class RoutedListComponent<
  TParams extends ListPageParams<TDto>,
  TDto extends GeexHint<{ id?: string }>,
> extends RoutedComponent<TParams> {
  data = signal<Array<GeexHint<TDto>>>([]);
  abstract columns?: any;
  total = signal(0);
  readonly selection = new GeexListSelection<GeexHint<TDto>>((pi, ps) =>
    this.loadPage({ ...this.params(), pi, ps }),
  );
  readonly selectedData = this.selection.rows;
  readonly allSelected = computed(() => {
    const selected = new Set(this.selectedData().map(row => row.id ?? row));
    return this.data().length > 0 && this.data().every(row => selected.has(row.id ?? row));
  });

  constructor() {
    super();
    const policy = inject(GeexTabPolicy);
    inject(ListInvalidation).saved.pipe(takeUntilDestroyed()).subscribe(key => {
      if (!this.loadedUrl || policy.key(this.loadedUrl, this.route.snapshot) !== key) return;
      this.selection.clear();
      this.loadedUrl = undefined;
      void this.handleRouteReload();
    });
  }

  protected abstract loadPage(params: TParams): Promise<GeexListPage<TDto>>;

  protected override syncParamsForm(params: TParams): void {
    const current = this.params();
    if (current === this.defaultParams || !isEqual(listFilters(current), listFilters(params))) {
      // Picker controls can mutate their arrays. Keep the applied route snapshot independent.
      super.syncParamsForm(cloneDeep(params));
      return;
    }
    const { pi, ps, sort } = params;
    this.paramsForm.patchValue({ pi, ps, sort: cloneDeep(sort) }, { emitEvent: false });
  }

  protected override beforeOnRouted(params: TParams): void {
    this.selection.apply(params);
  }

  override async onRouted(params: TParams): Promise<void> {
    const sourceUrl = this.loadedUrl;
    let page;
    try {
      page = requireListPage(await this.loadPage(params));
    } catch (error) {
      if (params !== this.params() || sourceUrl !== this.loadedUrl) return;
      this.selection.clear();
      this.setPage(params, { items: [], totalCount: 0 });
      if (error instanceof IncompleteListPageError) this.msgSrv.error(this.I18N.Geex.listPageFailed);
      throw error;
    }
    if (params !== this.params() || sourceUrl !== this.loadedUrl) return;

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
    await this.setPage(params, page);
  }

  protected async setPage(params: TParams, page: GeexListPage<TDto>): Promise<void> {
    if (params !== this.params()) return;
    this.selection.apply(params);
    const items = (page.items ?? []).filter((item): item is TDto => item != null);
    this.total.set(page.totalCount ?? items.length);
    this.data.set(items);
    try {
      const removed = await this.selection.refreshPage(items, this.total(), params.pi ?? 1, params.ps ?? 0);
      if (removed && params === this.params()) this.msgSrv.warning(this.I18N.Geex.selectionRemoved.replace("{count}", String(removed)));
    } catch {
      if (params === this.params()) this.msgSrv.error(this.I18N.Geex.pickFailed);
    }
  }

  /** Date-only pickers describe whole local days, including days that cross a clock change. */
  protected dateRangeFilter([start, end]: readonly Date[]): { gte?: Date; lt?: Date } {
    return {
      ...(start && { gte: startOfDay(start) }),
      ...(end && { lt: addDays(startOfDay(end), 1) }),
    };
  }

  override reset(): void {
    this.paramsForm.reset({ ...cloneDeep(this.defaultParams), ps: this.params().ps }, { emitEvent: false });
    this.search();
  }

  search(): void {
    void this.navigateWithParams({ ...this.paramsForm.value, pi: 1 } as TParams);
  }

  override refresh() {
    return this.navigateWithParams(this.params());
  }

  onAllChecked(value: boolean): void {
    this.selection.check(this.data(), value ? this.data() : []);
  }

  onItemChecked(data: TDto, checked: boolean): void {
    this.selection.check([data], checked ? [data] : []);
    this.selection.show(this.data());
  }

  async tableChange(args: STChange) {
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

  protected onTableCheckbox(args: STChange): void {
    this.selection.check(this.data(), (args.checkbox ?? []) as GeexHint<TDto>[]);
  }

  protected onTablePage(args: STChange): void {
    const params = this.params();
    if (args.pi !== params.pi || args.ps !== params.ps) {
      void this.navigateWithParams({ ...params, pi: args.type === "ps" ? 1 : args.pi, ps: args.ps });
    }
  }

  protected onTableSort(args: STChange): void {
    const map = args.sort?.map ?? {};
    const entries = map["sort"] == null
      ? Object.entries(map)
      : map["sort"].split("-").filter(Boolean).map(pair => pair.split("."));
    const sort = entries.length ? Object.fromEntries(entries) : this.defaultParams.sort;
    void this.navigateWithParams({ ...this.params(), pi: 1, sort });
  }

  protected async batchOperation<T>(
    document: TypedDocumentNode<T, { ids: string[] }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    options: { rows?: TDto[]; title: string },
  ): Promise<boolean> {
    if (this.selection.busy()) return false;
    const rows = options.rows ?? this.selectedData();
    const { title } = options;
    const ok = await this.mutation.confirmBatch(
      rows, document, confirmed,
      options.rows ? title : title + " (" + this.selection.summary(this.I18N.Geex) + ")",
    );
    if (!ok) return false;
    this.selection.clear();
    this.msgSrv.success(this.I18N.Geex.mutation.success);
    await this.refresh();
    return true;
  }
}
