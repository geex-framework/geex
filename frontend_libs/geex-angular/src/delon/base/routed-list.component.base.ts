import { Component, computed, inject, linkedSignal, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { GeexTabPolicy } from "../router/geex-tab-policy";
import { ListInvalidation } from "../router/geex-tab.service";
import { addDays, startOfDay } from "date-fns";
import { STChange } from "@delon/abc/st";
import { cloneDeep, isEqual } from "lodash-es";
import type { Apollo, TypedDocumentNode } from "apollo-angular";
import { gql } from "apollo-angular";

import { GeexEditConflict } from "../../edit-conflict";
import { GeexHint } from "../types";
import { GeexListPage, IncompleteListPageError, requireListPage } from "./list-page";
import { GeexListSelection, listFilters, readSelection } from "./list-selection";
import { RouteParams, RoutedComponent } from "./routed.component.base";

type ReviewedRow = { id: string; revision: string };
type SortDirection = "ascend" | "descend";
type ListSort = Record<string, SortDirection>[];

/** Each URL array element supplies exactly one GraphQL sort key. Old object links retain their stored order. */
function orderedSort(input: unknown): ListSort {
  const values = new Map<string, SortDirection>();
  for (const part of Array.isArray(input) ? input : [input]) {
    if (!part || typeof part !== "object") continue;
    for (const [key, value] of Object.entries(part)) {
      if (key && (value === "ascend" || value === "descend")) values.set(key, value);
    }
  }
  return Array.from(values, ([key, value]) => ({ [key]: value }));
}

export class ListPageParams<T> {
  pi?: number;
  ps?: number;
  sort?: any;
}

/** pims 旧批量操作契约：按实体类型拼接 submit/approve 等审批变更（保留给既有业务页面）。 */
export type BatchOperationName = "delete" | "approve" | "submit" | "unApprove" | "unSubmit";

@Component({ template: "", standalone: true })
export abstract class RoutedListComponent<
  TParams extends ListPageParams<TDto>,
  TDto extends GeexHint<{ id?: string }>,
> extends RoutedComponent<TParams> {
  data = signal<Array<GeexHint<TDto>>>([]);
  abstract columns?: any;
  total = signal(0);
  readonly selection = new GeexListSelection<GeexHint<TDto>>((pi, ps) =>
    this.loadPage ? this.loadPage({ ...this.params(), pi, ps }) : Promise.resolve({ items: this.data(), totalCount: this.total() }),
    undefined,
    () => this.rejectPage(this.data()),
  );
  // pims 兼容：selectedData 需要可写（既有页面在 stChange 中 selectedData.set 维护勾选），
  // linkedSignal 兼具 computed 派生与 set 能力，V11 selection.rows() 依赖变化时仍自动重算。
  readonly selectedData = linkedSignal(() => this.loading() || this.selection.busy() ? [] : this.selection.rows());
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

  protected loadPage?(params: TParams): Promise<GeexListPage<TDto>>;

  protected readonly pageConflict = new GeexEditConflict();

  protected override changeBusy(): boolean {
    return super.changeBusy() || this.selection.busy() || this.pageConflict.refreshing();
  }

  protected override async checkDataChange(current = () => true): Promise<void> {
    const loadPage = this.loadPage;
    if (!loadPage) return;
    const params = this.params();
    const sourceUrl = this.loadedUrl;
    const rows = this.data();
    if (this.routeLoadFailed() || !params || this.pageConflict.has(rows)) return;
    const valid = () => current() && params === this.params() && rows === this.data() &&
      !this.pageConflict.has(rows) && !this.loading() && !this.mutation.pending() && !this.selection.busy();
    const page = requireListPage(await loadPage.call(this, params));
    if (!valid()) return;
    if (!this.selection.rows().length) return this.applyPage(params, page, sourceUrl, true);
    // A known conflict must not stop the scan before it reaches later selections.
    const reviewed = computed(() => {
      const checked = this.selection.rows();
      return this.selection.isRejected(checked) ? checked.filter(row => !this.selection.isRejected([row])) : checked;
    });
    if (!reviewed().length) return;
    const result = await readSelection(this.selection, page.items, page.totalCount, Math.max(1, params.ps ?? 10), {
      reviewed, pi: params.pi ?? 1, loadPage: (pi, ps) => loadPage.call(this, { ...params, pi, ps }),
      loadSelected: this.selectedPageLoader(params), current: valid,
    });
    if (!valid() || !result) return;
    const rejected = this.selection.isRejected(this.selection.rows());
    if (result.changed) {
      // The scan stops at the first change, so the whole reviewed batch needs confirmation.
      this.selection.reject(reviewed());
      if (!rejected) await this.rejectPage(rows);
      return;
    }
    if (!rejected) await this.applyPage(params, page, sourceUrl, true);
  }

  /** Recover the rejected snapshot directly. A navigation result cannot confirm that a guarded list was read. */
  protected rejectPage(rows: object): Promise<false> {
    const params = this.params();
    const sourceUrl = this.loadedUrl;
    return this.pageConflict.reject(rows, {
      current: () => rows === this.data() && params === this.params() && sourceUrl === this.loadedUrl,
      confirm: () => this.mutation.confirmRefresh(this.I18N.Geex.mutation.selectionChanged),
      read: async () => requireListPage(await this.loadPage!(params)),
      apply: page => {
        this.selection.clear();
        return this.applyPage(params, page, sourceUrl);
      },
    });
  }

  /** Optional optimization for queries that can intersect the applied filters with a bounded set of IDs. */
  protected loadSelectedPage?(params: TParams, ids: string[]): Promise<GeexListPage<TDto>>;

  private selectedPageLoader(params: TParams) {
    const selected = this.loadSelectedPage?.bind(this);
    return selected && ((ids: string[]) => selected({ ...params, pi: 1, ps: ids.length }, ids));
  }

  override async resolve(route: RouteParams): Promise<TParams> {
    const params = await super.resolve(route);
    if (this.loadPage && params.sort != null) {
      const sort = orderedSort(params.sort);
      params.sort = sort.length ? sort : this.defaultParams.sort;
    }
    return params;
  }

  protected sortDirection(key: string): SortDirection | undefined {
    return this.params().sort?.find((order: Record<string, SortDirection>) => Object.hasOwn(order, key))?.[key];
  }

  /** Keep the unique tie-breaker in the offset query, separate from the user's sort in the URL. */
  protected pageSort(sort: ListSort | null | undefined, fallback: ListSort = []): ListSort {
    const fields = sort?.length ? sort : fallback;
    return fields.some(field => Object.hasOwn(field, "id")) ? fields : [...fields, { id: "descend" }];
  }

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

  protected override onRouteLoadFailed(): void {
    this.selection.clear();
    this.total.set(0);
    this.data.set([]);
  }

  override async onRouted(params: TParams): Promise<void> {
    const loadPage = this.loadPage;
    if (!loadPage) return;
    const sourceUrl = this.loadedUrl;
    let page;
    try {
      page = requireListPage(await loadPage.call(this, params));
    } catch (error) {
      if (params !== this.params() || sourceUrl !== this.loadedUrl) return;
      // handleRouteReload owns cleanup while loading. Direct callers have no outer error handler.
      if (!this.loading()) this.onRouteLoadFailed();
      if (error instanceof IncompleteListPageError) this.msgSrv.error(this.I18N.Geex.listPageFailed);
      throw error;
    }
    await this.applyPage(params, page, sourceUrl);
  }

  private async applyPage(params: TParams, page: GeexListPage<TDto> & { totalCount: number }, sourceUrl: string | undefined, notification = false): Promise<void> {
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
    if (notification) {
      if (page.totalCount === this.total() && isEqual(this.data(), page.items)) return;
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

  private displayPage(page: GeexListPage<TDto>) {
    const items = (page.items ?? []).filter((item): item is TDto => item != null);
    this.total.set(page.totalCount ?? items.length);
    this.data.set(items);
    return items;
  }

  protected async setPage(params: TParams, page: GeexListPage<TDto>): Promise<void> {
    if (params !== this.params()) return;
    this.selection.apply(params);
    const items = this.displayPage(page);
    try {
      const removed = await this.selection.refreshPage(items, this.total(), params.pi ?? 1, params.ps ?? 0,
        this.selectedPageLoader(params));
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

  override refresh(): any {
    return this.navigateWithParams(this.loadPage ? this.params() : (this.paramsForm.value as TParams));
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
    this.selection.checkEvent(this.data(), args);
  }

  protected onTablePage(args: STChange): void {
    const params = this.params();
    if (args.pi !== params.pi || args.ps !== params.ps) {
      void this.navigateWithParams({ ...params, pi: args.type === "ps" ? 1 : args.pi, ps: args.ps });
    }
  }

  protected onTableSort(args: STChange): void {
    if (!this.loadPage) {
      const thisSortName = (args.sort!.column as any)?.indexKey;
      let sorts = ((args.sort!.map as any)?.sort ?? "").split("-").map((x: string) => x.split("."));
      const thisSort = sorts.find((x: string[]) => x[0] == thisSortName);
      if (thisSort) sorts = sorts.filter((x: string[]) => x !== thisSort);
      sorts.push(thisSort);
      const sortObj = Object.fromEntries(sorts.filter((x: string[] | undefined) => !!x && x[0] !== "").map((x: string[]) => [x[0], x[1]]));
      this.paramsForm.patchValue({ sort: sortObj } as any);
      this.refresh();
      return;
    }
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
    const sort: ListSort = [];
    for (const previous of orderedSort(this.params().sort)) {
      const name = Object.keys(previous)[0];
      if (name !== key && pending.get(name) === previous[name]) {
        sort.push(previous);
        pending.delete(name);
      }
    }
    for (const [name, value] of pending) sort.push({ [name]: value });
    void this.navigateWithParams({ ...this.params(), pi: 1, sort: sort.length ? sort : this.defaultParams.sort });
  }

  /** Freeze only reviewed IDs and versions. The caller owns the operation, its input and its success check. */
  protected async reviewedOperation(
    rows: readonly ReviewedRow[],
    write: (targets: ReviewedRow[]) => Promise<boolean>,
    options: { title?: string; success?: string } = {},
  ): Promise<boolean> {
    if (this.routeLoadFailed() || this.loading() || this.selection.busy() || this.mutation.pending()) return false;
    const page = this.data();
    if (this.pageConflict.has(page)) return this.pageConflict.retry(page);
    const labels = this.I18N.Geex.mutation;
    if (!rows.length) {
      this.msgSrv.warning(labels.selectOne);
      return false;
    }
    const versions = new Map<string, string>();
    for (const { id, revision } of rows) {
      if (!id?.trim() || typeof revision !== "string" || (versions.has(id) && versions.get(id) !== revision)) {
        this.msgSrv.warning(this.I18N.Geex.listPageFailed);
        return false;
      }
      versions.set(id, revision);
    }
    const targets = Array.from(versions, ([id, revision]) => ({ id, revision }));
    if (this.selection.isRejected(targets)) return this.rejectPage(page);
    let rejected = false;
    const submit = async () => {
      if (page !== this.data() || this.routeLoadFailed() || this.loading() || this.selection.busy() || this.mutation.pending()) return false;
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
    if (!saved) return false;
    this.msgSrv.success(options.success ?? labels.success);
    if (page === this.data()) {
      this.selection.clear();
      await this.refresh();
    }
    return true;
  }

  protected batchOperation<T>(
    document: TypedDocumentNode<T, { ids: string[] }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    options: { rows?: TDto[]; title: string },
  ): Promise<boolean>;
  protected batchOperation(operation: BatchOperationName, entityType: string, remark?: string): Promise<boolean>;
  protected batchOperation(first: any, second: any, third?: any): Promise<boolean> {
    if (typeof first === "string") return this.pimsBatchOperation(first as BatchOperationName, second as string, third as string | undefined);
    return this.batchOperationDocument(first, second, third);
  }

  private async batchOperationDocument<T>(
    document: TypedDocumentNode<T, { ids: string[] }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    options: { rows?: TDto[]; title: string },
  ): Promise<boolean> {
    if (this.routeLoadFailed() || this.loading() || this.selection.busy()) return false;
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

  private pimsBatchOperation(operation: BatchOperationName, entityType: string, remark?: string): Promise<boolean> {
    return new Promise((resolve) => {
      const selectedData = this.selectedData();
      const filtered = this.filterBatchIds(operation, selectedData);
      if (filtered.error) {
        this.msgSrv.warning(filtered.error);
        resolve(false);
        return;
      }
      const ids = filtered.ids;
      if (!ids.length) {
        this.msgSrv.warning("至少选择一项");
        resolve(false);
        return;
      }

      const apiName = this.buildBatchMutation(operation, entityType);
      this.confirmBatch(operation, apiName, ids, remark).then(resolve);
    });
  }

  protected filterBatchIds(
    operation: BatchOperationName,
    selectedData: Array<GeexHint<TDto>>,
  ): { ids: any[]; error?: string } {
    let ids = selectedData.map(x => x["id"]);
    if (selectedData[0]?.["approveStatus"] == undefined) {
      return { ids };
    }
    let text = "";
    switch (operation) {
      case "delete":
      case "submit":
        ids = selectedData.filter(x => x["approveStatus"] === "Default").map(x => x["id"]);
        text = "只能操作未上报状态的数据";
        break;
      case "approve":
      case "unSubmit":
        ids = selectedData.filter(x => x["approveStatus"] === "Submitted").map(x => x["id"]);
        text = "只能操作已上报状态的数据";
        break;
      case "unApprove":
        ids = selectedData.filter(x => x["approveStatus"] === "Approved").map(x => x["id"]);
        text = "只能操作已审核状态的数据";
        break;
    }
    if (ids.length === 0) {
      return { ids, error: text };
    }
    return { ids };
  }

  protected buildBatchMutation(operation: BatchOperationName, entityType: string): string {
    if (operation === "delete") {
      return `
          mutation ${operation}${entityType}($ids: [String!]!) {
            ${operation}${entityType}(ids: $ids)
          }
        `;
    }
    return `
      mutation ${operation}${entityType}($ids: [String!], $remark:String) {
        ${operation}${entityType}(ids: $ids, remark:$remark)
      }
      `;
  }

  protected confirmBatch(
    operation: BatchOperationName,
    apiName: string,
    ids: any[],
    remark?: string,
  ): Promise<boolean> {
    return new Promise((resolve) => {
      const common = (this.I18N as { Common?: { action?: { get?(k: string): string }; message?: { get?(k: string): string } } }).Common;
      const alertMessage = common?.action?.get?.(operation) ?? operation;
      this.nzModalSrv.confirm({
        nzTitle: `确认${alertMessage}吗？`,
        nzOnOk: async () => {
          await (this.apollo.mutate({
            mutation: gql(apiName),
            variables: {
              remark,
              ids,
            },
          }) as any).firstValuePromise();
          this.msgSrv.success(common?.message?.get?.(operation) ?? "ok");
          await this.refresh();
          resolve(true);
        },
        nzOnCancel: () => resolve(false),
      });
    });
  }
}
