import { Component, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { GeexTabPolicy } from "../router/geex-tab-policy";
import { ListInvalidation } from "../router/geex-tab.service";
import { FormControl, FormGroup } from "@angular/forms";
import { STChange } from "@delon/abc/st";
import type { Apollo, TypedDocumentNode } from "apollo-angular";
import type { BatchOperationName } from "../../mutation";

import { GeexHint } from "../types";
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
  selectedData = signal<Array<GeexHint<TDto>>>([]);
  readonly allSelected = computed(() => {
    const selected = new Set(this.selectedData().map(row => row.id ?? row));
    return this.data().length > 0 && this.data().every(row => selected.has(row.id ?? row));
  });

  constructor() {
    super();
    const policy = inject(GeexTabPolicy);
    inject(ListInvalidation).saved.pipe(takeUntilDestroyed()).subscribe(key => {
      if (!this.loadedUrl || policy.key(this.loadedUrl, this.route.snapshot) !== key) return;
      this.loadedUrl = undefined;
      void this.handleRouteReload();
    });
  }

  /** Only the request for the active route may replace rows or clear selection. */
  protected setPage(params: TParams, page: { items?: readonly (TDto | null)[] | null; totalCount?: number | null }): void {
    if (params !== this.params()) return;
    this.selectedData.set([]);
    const items = (page.items ?? []).filter((item): item is TDto => item != null);
    this.total.set(page.totalCount ?? items.length);
    this.data.set(items);
  }

  search(): void {
    this.paramsForm.get("pi")?.setValue(1);
    this.refresh();
  }

  onAllChecked(value: boolean): void {
    this.selectedData.set(value ? [...this.data()] : []);
  }

  onItemChecked(data: TDto, checked: boolean): void {
    this.selectedData.update(rows => {
      const others = rows.filter(row => (row.id ?? row) !== (data.id ?? data));
      return checked ? [...others, data] : others;
    });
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
    this.selectedData.set(args.checkbox as any);
  }

  protected onTablePage(args: STChange): void {
    if (args.pi !== this.paramsForm.value.pi || args.ps !== this.paramsForm.value.ps) {
      this.paramsForm.patchValue({ pi: args.type === "ps" ? 1 : args.pi, ps: args.ps });
      this.refresh();
    }
  }

  protected onTableSort(args: STChange): void {
    const thisSortName = (args.sort!.column as any)["indexKey"];
    let sorts = (args.sort!.map as any)["sort"].split("-").map((x: string) => x.split("."));
    const thisSort = sorts.find((x: string[]) => x[0] == thisSortName);
    if (thisSort) {
      sorts = sorts.filter((x: string[]) => x !== thisSort);
    }
    sorts.push(thisSort);
    sorts = sorts.filter((x: string[] | undefined) => x != undefined && x[0] != "");
    const sortsForm = new FormGroup(Object.fromEntries(sorts.map((x: string[]) => [x[0], new FormControl(x[1])])));
    this.paramsForm.setControl("sort", sortsForm as any);
    this.search();
  }

  protected async batchOperation<T>(
    operation: BatchOperationName,
    document: TypedDocumentNode<T, { ids: string[]; remark?: string }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    options: { rows?: TDto[]; title?: string; remark?: string } = {},
  ): Promise<boolean> {
    const ok = await this.mutation.confirmBatch(
      operation, options.rows ?? this.selectedData(), document, confirmed,
      options.title ?? this.I18N.Geex.mutation.confirm[operation], options.remark,
    );
    if (!ok) return false;
    this.selectedData.set([]);
    const common = (this.I18N as { Common?: { message?: { get(key: string, fallback: string): string } } }).Common;
    this.msgSrv.success(common?.message?.get(operation, this.I18N.Geex.mutation.success) ?? this.I18N.Geex.mutation.success);
    await this.refresh();
    return true;
  }
}
