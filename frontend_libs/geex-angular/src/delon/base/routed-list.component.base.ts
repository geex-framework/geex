import { Component, computed, signal } from "@angular/core";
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
  allSelected = computed(() => {
    return this.selectedData().length > 0 && this.data()?.length == this.selectedData().length;
  });

  onAllChecked(value: boolean): void {
    this.selectedData.set(value ? this.data() : []);
  }

  onItemChecked(data: TDto, checked: boolean): void {
    if (checked) {
      this.selectedData.update(selectedData => [...selectedData, data]);
    } else {
      this.selectedData.update(selectedData => selectedData.filter(x => x.id !== data.id));
    }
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
      this.paramsForm.patchValue({ pi: args.pi, ps: args.ps });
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
    this.refresh();
  }

  protected async batchOperation<T>(
    operation: BatchOperationName,
    document: TypedDocumentNode<T, { ids: string[]; remark?: string }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    options: { rows?: TDto[]; title?: string; remark?: string } = {},
  ): Promise<boolean> {
    const common = (this.I18N as { Common?: { action?: { get?(k: string): string }; message?: { get?(k: string): string } } }).Common;
    const ok = await this.mutation.confirmBatch(
      operation, options.rows ?? this.selectedData(), document, confirmed,
      options.title ?? `确认${common?.action?.get?.(operation) ?? operation}吗?`, options.remark,
    );
    if (!ok) return false;
    this.selectedData.set([]);
    this.msgSrv.success(common?.message?.get?.(operation) ?? "操作成功");
    await this.refresh();
    return true;
  }
}
