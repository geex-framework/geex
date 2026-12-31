import { computed, signal, untracked } from "@angular/core";
import type { STChange } from "@delon/abc/st";
import { isEqual } from "lodash-es";
import { GeexListPage, IncompleteListPageError, requireListPage } from "./list-page";

type ListRow = { id?: string; revision?: unknown };

export function listFilters(params: object) {
  const { pi, ps, sort, ...filters } = params as Record<string, unknown>;
  return filters;
}

/** A page index reuses that page. Select all rereads every page so it can compare the displayed versions. */
export async function readSelection<T extends ListRow>(
  selection: GeexListSelection<T>, items: readonly (T | null)[], total: number, ps: number,
  { pi, loadPage, loadSelected, current, reviewed }: {
    pi?: number;
    loadPage?: (pi: number, ps: number) => Promise<GeexListPage<T>>;
    loadSelected?: (ids: string[]) => Promise<GeexListPage<T>>;
    current(): boolean;
    reviewed?: () => readonly T[];
  },
) {
  const rows = new Map<unknown, T>();
  const absent = new Set<unknown>();
  const changed: T[] = [];
  let snapshot = reviewed?.();
  const baseline = snapshot && new Map(snapshot.map(row => [selection.key(row), row]));
  const review = () => {
    const latest = reviewed?.();
    if (!baseline || !latest || latest === snapshot) return;
    snapshot = latest;
    baseline.clear();
    for (const row of latest) {
      const key = selection.key(row);
      baseline.set(key, row);
      const seen = rows.get(key);
      if (seen ? !GeexListSelection.matches(row, seen) : absent.has(key)) changed.push(row);
    }
  };
  const add = (page: readonly (T | null)[], count: number, expected?: Set<unknown>) => {
    // An ID lookup returns all matches in one batch. A normal page reports the total for the whole query.
    let valid = expected ? page.length === count : count === total;
    for (const row of page) {
      if (!row) { valid = false; continue; }
      const key = selection.key(row);
      const seen = baseline?.get(key);
      if (seen && !GeexListSelection.matches(seen, row)) changed.push(seen);
      if (rows.has(key) || (expected && !expected.delete(key))) valid = false;
      rows.set(key, row);
    }
    // An observed change is conclusive even if this response is inconsistent. A removal needs a complete read.
    if (changed.length) return false;
    if (!valid || rows.size > total) throw new IncompleteListPageError("Inconsistent list page.");
    // A complete ID batch proves absence even if a later request fails.
    if (expected && baseline) for (const key of expected) {
      const selected = baseline.get(key);
      if (selected) changed.push(selected);
      else absent.add(key);
    }
    return !changed.length;
  };

  const read = async (request: Promise<GeexListPage<T>>, ids?: string[]) => {
    try {
      const response = await request;
      if (!current()) return false;
      review();
      const page = requireListPage(response);
      return add(page.items, page.totalCount, ids && new Set<unknown>(ids));
    } catch (error) {
      // A new check can concern a version already seen, even when this request fails.
      if (!current()) return false;
      review();
      if (changed.length) return false;
      throw error;
    }
  };

  const scanAll = pi == null && items.length !== total;
  if (!scanAll && !add(items, total)) return { changed };
  const missing = !scanAll && rows.size !== total ? [...(baseline?.keys() ?? selection.ids())].filter(id => !rows.has(id)) : [];
  if (missing.length && loadSelected && ps > 0 && missing.every(id => typeof id === "string")) {
    let remaining = missing;
    for (let offset = 0; offset < remaining.length;) {
      const ids = remaining.slice(offset, offset + ps);
      offset += ps;
      const before = snapshot;
      if (!await read(loadSelected(ids), ids)) return changed.length ? { changed } : undefined;
      if (baseline && before !== snapshot) {
        remaining = [...baseline.keys()].filter((id): id is string => typeof id === "string" && !rows.has(id));
        offset = 0;
      }
    }
  } else if (scanAll || missing.length) {
    if (!loadPage || ps <= 0) throw new IncompleteListPageError("Incomplete list pages.");
    for (let index = 1; index <= Math.ceil(total / ps); index++) {
      if (index === pi) continue;
      if (!await read(loadPage(index, ps))) return changed.length ? { changed } : undefined;
      if (!scanAll && baseline?.size === 0) return { rows };
    }
    if (rows.size !== total) throw new IncompleteListPageError("Incomplete list pages.");
  }
  if (baseline) {
    for (const [key, row] of baseline) if (!rows.has(key)) changed.push(row);
  }
  return changed.length ? { changed } : { rows };
}

/** One selection per applied query. ST only reports the checked rows on the displayed page. */
export class GeexListSelection<T extends { id?: string } = any> {
  readonly rows = signal<T[]>([]);
  readonly busy = signal(false);
  private readonly removed = signal(0);
  get removedCount(): number { return this.removed(); }
  readonly ids = computed(() => new Set(this.rows().map(this.key)));
  private readonly visible = signal(new Set<unknown>());
  private readonly checkboxEvents = new WeakSet<STChange>();
  readonly acrossPages = computed(() => this.rows().some(row => !this.visible().has(this.key(row))));
  private scope?: object;
  private readonly rejected = new Map<string, string>();

  /** Compare server fields only. ST may add local checkbox state to a displayed row. */
  static matches(row: object, latest: object | undefined): boolean {
    if (!latest) return false;
    if ("revision" in row || "revision" in latest)
      return "revision" in row && typeof row.revision === "string" && "revision" in latest && row.revision === latest.revision;
    return Object.entries(latest).every(([field, value]) => isEqual(Reflect.get(row, field), value));
  }

  /** Rejected versions follow the selection across page and sort changes. */
  reject(rows: readonly ListRow[]): void {
    for (const { id, revision } of rows) {
      if (id && typeof revision === "string") this.rejected.set(id, revision);
    }
  }

  isRejected(rows: readonly ListRow[]): boolean {
    return rows.some(row => this.isRejectedVersion(row));
  }

  private isRejectedVersion({ id, revision }: ListRow): boolean {
    return !!id && typeof revision === "string" && this.rejected.get(id) === revision;
  }

  private revision = 0;

  constructor(
    private readonly loadPage?: (pi: number, ps: number) => Promise<GeexListPage<T>>,
    readonly key: (row: T) => unknown = row => row.id ?? row,
    private readonly onChanged?: () => Promise<unknown>,
  ) {}

  summary(labels: { selection: string; crossSelection: string }, targets?: readonly { id: string }[]): string {
    const across = targets ? targets.some(({ id }) => !this.visible().has(id)) : this.acrossPages();
    return (across ? labels.crossSelection : labels.selection).replace("{count}", String(targets?.length ?? this.ids().size));
  }

  apply(params: object): void {
    const scope = listFilters(params);
    if (!isEqual(this.scope, scope)) this.clear();
    else this.cancel();
    this.scope = scope;
  }

  show(page: T[]): void {
    this.visible.set(new Set(page.map(this.key)));
  }

  /** A refresh can replace a row on another page without changing totalCount. */
  async refreshPage(
    page: T[], total: number, pi: number, ps: number,
    loadSelected?: (ids: string[]) => Promise<GeexListPage<T>>,
  ): Promise<number> {
    this.removed.set(0);
    this.show(page);
    const count = this.rows().length;
    const rejected = this.isRejected(this.rows());
    if (count && (this.visible().size !== page.length || page.length > total)) {
      this.clear();
      throw new IncompleteListPageError("Inconsistent list page.");
    }
    if (page.length === total || !this.acrossPages() || !ps) {
      this.updateRows(page, total);
    } else {
      const pending = this.collect(page, total, ps, pi, loadSelected);
      const revision = this.revision;
      await pending;
      if (revision !== this.revision) return 0;
    }
    const removed = Math.max(0, count - this.rows().length);
    this.removed.set(removed);
    if (!rejected && this.isRejected(this.rows())) await this.onChanged?.();
    return removed;
  }

  /** Refresh selected values without treating a local array as the displayed ST page. */
  reconcile(data: readonly T[], total = data.length): void {
    this.updateRows(data, total, true);
  }

  private updateRows(data: readonly T[], total = data.length, reviewed = false): void {
    this.rows.update(rows => {
      if (!rows.length) return rows;
      // ST reports the visible page again after checks change. Only new data should trigger reconciliation.
      const visible = untracked(this.visible);
      const current = new Map(data.map(row => [this.key(row), row]));
      const complete = current.size === total;
      return rows
        .filter(row => !complete || current.has(this.key(row)))
        .map(row => {
          const key = this.key(row);
          // Only an explicit review can replace the version supplied to a batch command.
          const latest = current.get(key);
          if (!reviewed && latest && "revision" in row && !GeexListSelection.matches(row, latest)) this.reject([row]);
          if (this.isRejectedVersion(row) || (!visible.has(key) && "revision" in row)) return row;
          return latest ?? row;
        });
    });
  }

  /** Layout and page may receive the same ST event. Only the layout knows the visible slice for local paging. */
  checkEvent(page: T[], event: STChange): void {
    if (this.checkboxEvents.has(event)) return;
    this.checkboxEvents.add(event);
    this.check(page, event.checkbox ?? []);
  }

  check(page: T[], checked: T[]): void {
    if (this.busy()) return;
    this.cancel();
    const ids = new Set(page.map(this.key));
    this.visible.set(ids);
    this.rows.update(rows => {
      const otherPages = rows.filter(row => !ids.has(this.key(row)));
      if (!this.rejected.size) return [...otherPages, ...checked];
      // ST reports every checked row, including unchanged checks when another row is toggled.
      const rejected = new Map(rows.filter(row => this.isRejectedVersion(row)).map(row => [this.key(row), row]));
      return [...otherPages, ...checked.map(row => rejected.get(this.key(row)) ?? row)];
    });
  }

  clear(): void {
    this.cancel();
    this.rejected.clear();
    this.rows.set([]);
  }

  private cancel(): void {
    this.revision++;
    this.busy.set(false);
    this.removed.set(0);
  }

  /** Commit only a complete, unique result. Never expose partially loaded IDs to a batch command. */
  selectAll(data: T[], total: number, ps: number): Promise<void> {
    if (this.busy()) return Promise.resolve();
    this.removed.set(0);
    return this.collect(data, total, ps);
  }

  private async collect(
    data: T[], total: number, ps: number, loadedPage?: number,
    loadSelected?: (ids: string[]) => Promise<GeexListPage<T>>,
  ): Promise<void> {
    const revision = ++this.revision;
    this.busy.set(true);
    try {
      const reviewed = loadedPage == null ? [...data, ...this.rows()] : undefined;
      const result = await readSelection(this, data, total, ps, {
        pi: loadedPage, loadPage: this.loadPage, loadSelected, current: () => revision === this.revision,
        reviewed: reviewed && (() => reviewed),
      });
      if (!result || revision !== this.revision) return;
      if (result.changed) {
        this.reject(result.changed);
        if (!this.onChanged) throw new IncompleteListPageError("Reviewed rows changed.");
        await this.onChanged();
        return;
      }
      if (loadedPage != null) this.updateRows([...result.rows.values()]);
      else this.rows.set([...result.rows.values()]);
    } catch (error) {
      if (revision !== this.revision) return;
      if (loadedPage != null) this.clear();
      throw error;
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
}
