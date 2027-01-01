import type { STColumn } from "@delon/abc/st";

export const centeredColumnTypes = new Set<STColumn["type"]>(["checkbox", "radio", "yn", "badge", "tag", "enum"]);
const textColumnMaxWidth = 280;

export function estimateColumnWidth(column: STColumn): number {
  if (column.buttons) return 144;
  if (column.type === "checkbox" || column.type === "radio") return 32;
  if (column.type === "date") return 168;
  if (column.type === "number" || column.type === "currency") return 144;
  if (column.type === "yn" || column.type === "no") return 96;
  if (centeredColumnTypes.has(column.type)) return 128;
  return column.index === "id" ? 224 : 180;
}

// ST copies and filters definitions. Titles and field paths are not unique.
type LayoutColumn = STColumn & { geexSourceIndex?: number };

export function measureRenderedColumnWidths(host: HTMLElement, columns: STColumn[], visible: LayoutColumn[]) {
  const table = host.querySelector<HTMLElement>(".geex-list-panel st");
  if (!table || !visible.length || columns.some(column => column.children)) return;
  const headers = table.querySelectorAll<HTMLElement>(".ant-table-thead > tr:first-child > th:not(.ant-table-cell-scrollbar)");
  if (headers.length !== visible.length) return;
  const widths = new Map<number, number | undefined>();
  const automatic: number[] = [];
  for (const [index, { geexSourceIndex }] of visible.entries()) {
    if (geexSourceIndex == null || !columns[geexSourceIndex]) return;
    widths.set(geexSourceIndex, undefined);
    if (columns[geexSourceIndex].width == null) automatic.push(index);
  }
  if (!automatic.length) return widths;

  const rows = Array.from(table.querySelectorAll<HTMLTableRowElement>(".ant-table-tbody > tr.ant-table-row"));
  // Size all cells in their original CSS context in one layout pass, including projected content.
  table.classList.add("geex-measure-columns");
  try {
    for (const index of automatic) {
      const source = visible[index].geexSourceIndex!;
      const column = columns[source];
      const header = Math.ceil(headers[index].getBoundingClientRect().width);
      if (!header) return; // A cached tab may be hidden until its next resize.
      let width = header;
      for (const row of rows) {
        const cell = row.children[index];
        if (cell) width = Math.max(width, Math.ceil(cell.getBoundingClientRect().width));
      }
      if (!rows.length && !column.buttons) width = Math.max(width, estimateColumnWidth(column));
      if (!column.buttons && !column.type && !column.render && !column.cell) {
        width = Math.min(width, Math.max(header, textColumnMaxWidth));
      }
      widths.set(source, width);
    }
    return widths;
  } finally {
    table.classList.remove("geex-measure-columns");
  }
}
