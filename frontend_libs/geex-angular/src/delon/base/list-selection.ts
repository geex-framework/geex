import { computed, signal, untracked } from "@angular/core";
import type { STChange } from "@delon/abc/st";
import { isEqual } from "lodash-es";
import { GeexListPage, IncompleteListPageError, requireListPage } from "./list-page";

type ListRow = { id?: string; revision?: unknown };

export function listFilters(params: object) {
  const { pi, ps, sort, ...filters } = params as Record<string, unknown>;
  return filters;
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
      const result = new Map<unknown, T>();
      const add = (rows: readonly (T | null)[]) => {
        for (const row of rows) if (row != null) result.set(this.key(row), row);
      };
      // A filtered ID lookup checks only off-page selections. Newly matching rows stay unchecked.
      const missing = [...this.ids()].filter(key => !this.visible().has(key));
      if (loadSelected && ps > 0 && missing.every(key => typeof key === "string")) {
        add(data);
        for (let offset = 0; offset < missing.length; offset += ps) {
          const ids = missing.slice(offset, offset + ps);
          const response = await loadSelected(ids);
          if (revision !== this.revision) return;
          const page = requireListPage(response);
          const expected = new Set<unknown>(ids);
          if (page.items.length !== page.totalCount || page.items.some(row => !row || !expected.delete(this.key(row))))
            throw new IncompleteListPageError("Unexpected selected records.");
          add(page.items);
        }
        if (result.size > total) throw new IncompleteListPageError("List changed while checking selected records.");
        this.updateRows([...result.values()]);
        return;
      }
      if (data.length === total) add(data);
      else if (this.loadPage && ps > 0) {
        for (let pi = 1; pi <= Math.ceil(total / ps); pi++) {
          if (loadedPage === pi) {
            add(data);
            continue;
          }
          const response = await this.loadPage(pi, ps);
          if (revision !== this.revision) return;
          const page = requireListPage(response);
          if (page.totalCount !== total) break;
          add(page.items);
        }
      }
      if (loadedPage == null) {
        // A bulk fetch discovers other pages. It cannot replace the snapshot the operator saw.
        const reviewed = [...data, ...this.rows()];
        const changed = reviewed.filter(row => !GeexListSelection.matches(row, result.get(this.key(row))));
        if (changed.length) {
          this.reject(changed);
          if (!this.onChanged) throw new IncompleteListPageError("Reviewed rows changed.");
          await this.onChanged();
          return;
        }
      }
      if (result.size !== total) throw new Error("List changed while checking all pages");
      if (loadedPage != null) this.updateRows([...result.values()]);
      else this.rows.set([...result.values()]);
    } catch (error) {
      if (revision !== this.revision) return;
      if (loadedPage != null) this.clear();
      throw error;
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
}
