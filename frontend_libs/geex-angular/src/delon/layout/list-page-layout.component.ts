import { afterRenderEffect, Component, computed, contentChild, ElementRef, inject, Input, input, output, signal, viewChild, ViewEncapsulation } from "@angular/core";
import { STChange, STColumn, STComponent, STData, STModule, STPage } from "@delon/abc/st";
import { XlsxService } from "@delon/abc/xlsx";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";
import { GeexListSelection } from "../base/list-selection";
import { listSheet } from "./list-export";
import { loadXlsx } from "../xlsx";
import { NzAlertModule } from "ng-zorro-antd/alert";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzCardModule } from "ng-zorro-antd/card";
import { NzIconModule } from "ng-zorro-antd/icon";

import { GEEX_I18N } from "../tokens";
import { GeexPageHeaderComponent, GeexPageLayout } from "./page-header.component";
import { centeredColumnTypes, estimateColumnWidth, measureRenderedColumnWidths } from "./list-column-widths";

@Component({
  selector: "list-page-layout",
  standalone: true,
  imports: [GeexPageHeaderComponent, STModule, NzAlertModule, NzCardModule, NzButtonModule, NzIconModule, NzToolTipModule],
  encapsulation: ViewEncapsulation.None,
  styleUrl: "./list-page-layout.component.css",
  template: `
    <geex-page-header [title]="title()" [parentUrl]="parentUrl()" [tags]="headerTags()" [action]="headerAction()"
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
  `,
})
export class ListPageLayoutComponent extends GeexPageLayout {
  protected readonly I18N = inject(GEEX_I18N);
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly measurementRequest = signal(0);
  private readonly measured = signal<{ columns: STColumn[]; widths: Map<number, number | undefined> } | undefined>(undefined);

  loading = input(false);
  total = input(0);
  data = input<STData[]>([]);
  columns = input<STColumn[]>([]);
  pi = input(1);
  ps = input(10);
  readonly selection = input(new GeexListSelection());
  // pims 兼容：保留 selectedCount 可选输入覆盖（既有页面按此绑定），未传入时仍按选择集行数派生。
  private readonly selectedCountOverride = signal<number | null>(null);
  @Input({ alias: "selectedCount" }) set selectedCountInput(value: number | null) {
    this.selectedCountOverride.set(value);
  }
  readonly selectedCount = computed(() => this.selectedCountOverride() ?? this.selection().rows().length);
  protected readonly canAct = computed(() => this.selectedCount() > 0 && !this.loading() && !this.selection().busy());
  multiSort = input(true);
  private readonly builtIn = viewChild(STComponent);
  private readonly projected = contentChild(STComponent);
  private readonly table = computed(() => this.projected() ?? this.builtIn());
  private readonly messages = inject(NzMessageService);
  private readonly xlsx = inject(XlsxService);
  readonly page = input<STPage>();
  readonly scroll = input<{ x?: string; y?: string }>({});
  private readonly selectableColumns = computed<STColumn[]>(() => {
    const columns = this.columns();
    return columns.some(column => column.type === "checkbox")
      ? columns
      : [{ type: "checkbox", index: "checked", width: 32 }, ...columns];
  });
  private readonly renderedWidths = computed(() => {
    const measured = this.measured();
    return measured?.columns === this.selectableColumns() ? measured.widths : undefined;
  });
  readonly tableColumns = computed<STColumn[]>(() => {
    const selectable = this.selectableColumns();
    return selectable.map((column, index) => {
      const result = { ...column, geexSourceIndex: index };
      if (!result.children) result.width ??= estimateColumnWidth(column);
      // Delon computes sticky offsets from a contiguous run of fixed columns.
      if (index === 0 && column.type === "checkbox" && selectable[1]?.fixed === "left") result.fixed ??= "left";
      if (!column.type && !column.buttons && !column.render && !column.cell && !column.children) result.safeType ??= "text";
      if (column.buttons || centeredColumnTypes.has(column.type)) result.className ??= "text-center";
      return result;
    });
  });
  // ST reruns formatters and row actions on a columns change. Only update the rendered colgroup.
  readonly tableWidths = computed(() => {
    const measured = this.renderedWidths();
    if (!measured) return [];
    const columns = this.tableColumns();
    return Array.from(measured, ([index, pixels]) => {
      const width = pixels ?? columns[index].width;
      return typeof width === "number" ? width + "px" : width ?? "";
    });
  });
  readonly tableScroll = computed(() => {
    const scroll = this.scroll();
    if (scroll.x != null) return scroll;
    let total = 0;
    const measured = this.renderedWidths();
    for (const [index, column] of this.tableColumns().entries()) {
      if (measured && !measured.has(index)) continue;
      const width = measured?.get(index) ?? column.width;
      if (column.children || width == null) return scroll;
      if (typeof width === "number") total += width;
      else if (/^\d+(?:\.\d+)?px$/.test(width)) total += parseFloat(width);
      else return scroll;
    }
    return total ? { ...scroll, x: total + "px" } : scroll;
  });
  protected readonly trackRow = (_: number, row: STData) => this.selection().key(row);
  readonly tableRows = computed(() => {
    const { ids, key } = this.selection();
    const checked = ids();
    return this.data().map(row => ({ ...row, checked: checked.has(key(row)) }));
  });

  tableChange = output<STChange>();
  refresh = output<void>();

  onChange(event: STChange): void {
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

  async selectAll(): Promise<void> {
    if (this.loading() || this.selection().busy()) return;
    try {
      await this.selection().selectAll(this.data(), this.total(), this.ps());
    } catch {
      this.messages.error(this.I18N.Geex.pickFailed);
    }
  }

  async exportSelected(): Promise<void> {
    if (!this.canAct()) return;
    try {
      const filename = this.title() + ".xlsx";
      const data = listSheet(this.table()!._columns, this.selection().rows(), this.I18N.Geex);
      await loadXlsx();
      if (!this.canAct()) return;
      await this.xlsx.export({ filename, sheets: [{ data }] });
    } catch {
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
    return (this.I18N as { Common?: { list?: { refresh?: string } } }).Common?.list?.refresh ?? this.I18N.Geex.refresh;
  }

  constructor() {
    super();
    afterRenderEffect(onCleanup => {
      if (typeof ResizeObserver !== "function") return;
      const host = this.host.nativeElement;
      const sizes = new Map<Element, number>();
      const observer = new ResizeObserver(entries => {
        let changed = false;
        for (const { target, contentRect: { width } } of entries) {
          if (sizes.has(target) && sizes.get(target) !== width) changed = true;
          sizes.set(target, width);
        }
        if (changed) this.measurementRequest.update(n => n + 1);
      });
      observer.observe(host);
      observer.observe(host.ownerDocument.documentElement);
      onCleanup(() => observer.disconnect());
    });
    afterRenderEffect(() => {
      this.measurementRequest();
      if (this.loading()) return;
      const columns = this.selectableColumns();
      const table = this.table();
      if (!table) return;
      const widths = measureRenderedColumnWidths(this.host.nativeElement, columns, table._columns);
      if (!widths) return;
      // ST's numeric offsets are based on the initial estimates. Let nz-table follow the actual colgroup.
      for (const column of table._columns) {
        if (column.fixed === "left") column._left = true;
        if (column.fixed === "right") column._right = true;
      }
      this.measured.update(previous => {
        if (previous?.columns === columns && previous.widths.size === widths.size &&
            [...widths].every(([i, width]) => previous.widths.has(i) && previous.widths.get(i) === width)) return previous;
        return { columns, widths };
      });
    });
  }
}
