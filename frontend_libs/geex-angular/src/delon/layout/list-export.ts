import { formatDate } from "@angular/common";
import type { STColumn, STData } from "@delon/abc/st";
import { deepGet } from "@delon/util";

/** Receive ST's resolved columns so ACL, visibility and column order match the displayed table. */
export function listSheet(columns: STColumn[], rows: STData[], labels: { yes: string; no: string }) {
  const fields = columns.filter(col =>
    col.exported !== false && !col.buttons?.length && col.type !== "checkbox" && col.type !== "radio" &&
    (col.index || col.format || col.exportValue),
  );
  const header = fields.map(col => typeof col.title === "string" ? col.title : col.title?.text ?? "");
  const body = rows.map((row, index) => fields.map(col => {
    if (col.exportValue) return col.exportValue(row);
    if (col.format) return String(col.format(row, col, index) ?? "");
    const value = deepGet(row, Array.isArray(col.index) ? col.index : String(col.index));
    if (value == null) return "";
    if (col.type === "enum") return col.enum?.[value] ?? "";
    if (col.type === "badge" || col.type === "tag") return col[col.type]?.[value]?.text ?? "";
    if (col.type === "yn") return value === (col.yn?.truth ?? true) ? labels.yes : labels.no;
    if (col.type === "date") return formatDate(value, col.dateFormat ?? "yyyy-MM-dd HH:mm", "en-US");
    if (Array.isArray(value)) return value.join(", ");
    return typeof value === "number" ? value : String(value);
  }));
  return [header, ...body];
}
