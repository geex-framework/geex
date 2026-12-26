import { afterRenderEffect, Component, computed, contentChild, ElementRef, inject, input, output, signal, viewChild, ViewEncapsulation } from "@angular/core";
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

const centeredColumnTypes = new Set<STColumn["type"]>(["checkbox", "radio", "yn", "badge", "tag", "enum"]);
const textColumnMaxWidth = 280;

function textWidth(text: unknown): number {
  if (typeof text !== "string" || text.length === 0) return 0;
  let width = 0;
  for (const char of text) width += char.charCodeAt(0) > 0xff ? 14 : 8;
  return width;
}

function actionButtonWidth(button: { text?: unknown; icon?: unknown }): number {
  const label = textWidth(button.text);
  const icon = button.icon ? 16 : 0;
  const gap = icon && label ? 4 : 0;
  return Math.max(48, icon + gap + label + 24);
}

function readPath(row: STData, index: STColumn["index"]): unknown {
  if (index == null) return undefined;
  const path = Array.isArray(index) ? index : String(index).split(".");
  return path.reduce<unknown>((value, key) => (value as Record<string, unknown> | undefined)?.[String(key)], row);
}

function cellText(column: STColumn, row: STData): string {
  const value = readPath(row, column.index);
  if (value == null || value === "") return "";
  if (typeof value === "object") return "";
  return String(value);
}

function typeMinWidth(column: STColumn): number {
  if (column.type === "checkbox" || column.type === "radio") return 32;
  if (column.type === "date") return 168;
  if (column.type === "number" || column.type === "currency") return 144;
  if (column.type === "yn" || column.type === "no") return 96;
  if (centeredColumnTypes.has(column.type)) return 128;
  if (column.index === "id") return 224;
  return 180;
}

function defaultColumnWidth(column: STColumn, rows: STData[]): number {
  if (column.type === "checkbox" || column.type === "radio") return 32;
  const header = textWidth(typeof column.title === "string" ? column.title : "") + (column.sort ? 20 : 0) + 24;
  // Only ST knows which columns and buttons survive its ACL and visibility checks.
  if (column.buttons) return Math.max(header, 104, column.buttons.reduce((sum, button) => sum + actionButtonWidth(button), 16));
  if (!rows.length || column.format || column.iif || column.acl || column.type === "date") return Math.max(header, typeMinWidth(column));
  let content = 0;
  for (const row of rows) content = Math.max(content, textWidth(cellText(column, row)) + 24);
  const raw = Math.max(header, content, column.index === "id" ? typeMinWidth(column) : 72);
  if (column.render || column.cell || column.type) return raw;
  return Math.min(raw, Math.max(textColumnMaxWidth, header));
}

function px(value: string): number {
  const parsed = parseFloat(value);
  return Number.isFinite(parsed) ? parsed : 0;
}

function horizontalInset(element: HTMLElement): number {
  const style = getComputedStyle(element);
  return px(style.paddingLeft) + px(style.paddingRight) + px(style.borderLeftWidth) + px(style.borderRightWidth);
}

function maxContentWidth(source: HTMLElement, cell: HTMLElement): number {
  const clone = source.cloneNode(true) as HTMLElement;
  const style = getComputedStyle(source);
  clone.style.cssText = "position:absolute;left:-10000px;top:0;visibility:hidden;display:inline-block;width:max-content;max-width:none;white-space:nowrap;border:0;";
  // A table with tabular numerals can have an empty computed font shorthand.
  Object.assign(clone.style, {
    fontFamily: style.fontFamily, fontSize: style.fontSize, fontWeight: style.fontWeight, fontStyle: style.fontStyle,
    fontVariant: style.fontVariant, fontFeatureSettings: style.fontFeatureSettings, letterSpacing: style.letterSpacing,
    padding: source === cell ? "0" : style.padding, boxSizing: style.boxSizing,
  });
  source.ownerDocument.body.appendChild(clone);
  const width = clone.getBoundingClientRect().width;
  clone.remove();
  return width + horizontalInset(cell);
}

function renderedColumnWidth(header: HTMLElement, cells: HTMLElement[], column: STColumn): number {
  const headerNode = header.querySelector<HTMLElement>(".ant-table-column-sorters")
    ?? header.querySelector<HTMLElement>(".ant-table-column-title")
    ?? header;
  const headerWidth = maxContentWidth(headerNode, header);
  let width = headerWidth;
  for (const cell of cells) {
    const inner = cell.querySelector<HTMLElement>("st-td") ?? cell;
    width = Math.max(width, maxContentWidth(inner, cell));
  }
  width = Math.ceil(width);
  if (!column.buttons && !column.render && !column.cell && !column.type) {
    width = Math.min(width, Math.max(textColumnMaxWidth, Math.ceil(headerWidth)));
  }
  return Math.max(width, 1);
}

// Delon copies and filters the definitions. Indexes and titles need not be unique.
type LayoutColumn = STColumn & { geexSourceIndex?: number };

function measureRenderedColumnWidths(host: HTMLElement, columns: STColumn[], visible: LayoutColumn[]) {
  const headerCells = Array.from(host.querySelectorAll<HTMLElement>(".ant-table-thead tr:first-child > th"));
  if (!headerCells.length || headerCells.length !== visible.length || columns.some(column => column.children)) return;
  const rows = Array.from(host.querySelectorAll<HTMLTableRowElement>(".ant-table-tbody > tr.ant-table-row"));
  const widths = new Map<number, number | undefined>();
  for (const [index, { geexSourceIndex }] of visible.entries()) {
    if (geexSourceIndex == null || !columns[geexSourceIndex]) return;
    const column = columns[geexSourceIndex];
    let width: number | undefined;
    if (column.width == null) {
      const cells = rows.map(row => row.children[index]).filter((cell): cell is HTMLElement => cell instanceof HTMLElement);
      width = renderedColumnWidth(headerCells[index], cells, column);
      if (!rows.length && !column.buttons) width = Math.max(width, typeMinWidth(column));
    }
    widths.set(geexSourceIndex, width);
  }
  return widths;
}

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
            [pi]="pi()"
            [ps]="ps()"
            [columns]="tableColumns()"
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
  private readonly measured = signal<{ columns: STColumn[]; widths: Map<number, number | undefined> } | undefined>(undefined);

  loading = input(false);
  total = input(0);
  data = input<STData[]>([]);
  columns = input<STColumn[]>([]);
  pi = input(1);
  ps = input(10);
  readonly selection = input(new GeexListSelection());
  readonly selectedCount = computed(() => this.selection().rows().length);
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
    const rows = this.data();
    const measured = this.renderedWidths();
    return selectable.map((column, index) => {
      const result = { ...column, geexSourceIndex: index };
      if (!result.children) result.width ??= measured?.get(index) ?? defaultColumnWidth(column, rows);
      // Delon computes sticky offsets from a contiguous run of fixed columns.
      if (index === 0 && column.type === "checkbox" && selectable[1]?.fixed === "left") result.fixed ??= "left";
      if (!column.type && !column.buttons && !column.render && !column.cell && !column.children) result.safeType ??= "text";
      if (column.buttons || centeredColumnTypes.has(column.type)) result.className ??= "text-center";
      return result;
    });
  });
  readonly tableScroll = computed(() => {
    const scroll = this.scroll();
    if (scroll.x != null) return scroll;
    let total = 0;
    const measured = this.renderedWidths();
    for (const [index, column] of this.tableColumns().entries()) {
      if (measured && !measured.has(index)) continue;
      const { width } = column;
      if (column.children || width == null) return scroll;
      if (typeof width === "number") total += width;
      else if (/^\d+(?:\.\d+)?px$/.test(width)) total += parseFloat(width);
      else return scroll;
    }
    return total ? { ...scroll, x: total + "px" } : scroll;
  });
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
      this.selection().check(page, event.checkbox ?? []);
      return;
    }
    if (event.type === "loaded") this.selection().show(page);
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
    afterRenderEffect(() => {
      this.columns();
      this.data();
      this.loading();
      this.applyRenderedWidths();
    });
  }

  private applyRenderedWidths(): void {
    const host = this.host.nativeElement;
    if (!host?.querySelector || this.loading()) return;
    const columns = this.selectableColumns();
    const widths = measureRenderedColumnWidths(host, columns, this.table()?._columns ?? []);
    if (!widths) return;
    const previous = this.renderedWidths();
    if (previous?.size === widths.size && [...widths].every(([i, width]) => previous.has(i) && previous.get(i) === width)) return;
    this.measured.set({ columns, widths });
  }
}
