import { computed, signal } from "@angular/core";
import { isEqual } from "lodash-es";
import { GeexListPage, requireListPage } from "./list-page";

export function listFilters(params: object) {
  const { pi, ps, sort, ...filters } = params as Record<string, unknown>;
  return filters;
}

/** One selection per applied query. ST only reports the checked rows on the displayed page. */
export class GeexListSelection<T extends { id?: string } = any> {
  readonly rows = signal<T[]>([]);
  readonly busy = signal(false);
  readonly ids = computed(() => new Set(this.rows().map(this.key)));
  private readonly visible = signal(new Set<unknown>());
  readonly acrossPages = computed(() => this.rows().some(row => !this.visible().has(this.key(row))));
  private scope?: object;
  private revision = 0;
  private displayed?: { pi: number; ps: number; total: number };

  constructor(
    private readonly loadPage?: (pi: number, ps: number) => Promise<GeexListPage<T>>,
    readonly key: (row: T) => unknown = row => row.id ?? row,
  ) {}

  summary(labels: { selection: string; crossSelection: string }): string {
    return (this.acrossPages() ? labels.crossSelection : labels.selection).replace("{count}", String(this.rows().length));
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
  async refreshPage(page: T[], total: number, pi: number, ps: number): Promise<number> {
    const last = this.displayed;
    this.displayed = { pi, ps, total };
    this.show(page);
    const count = this.rows().length;
    const paging = last && last.pi !== pi && last.ps === ps && last.total === total;
    const changed = count >= total && page.some(row => !this.ids().has(this.key(row)));
    if (page.length === total || !this.acrossPages() || (paging && !changed) || !ps) {
      this.reconcile(page, total);
    } else {
      const pending = this.collect(page, total, ps, pi);
      const revision = this.revision;
      await pending;
      if (revision !== this.revision) return 0;
    }
    return Math.max(0, count - this.rows().length);
  }

  /** Refresh selected values without treating a local array as the displayed ST page. */
  reconcile(data: readonly T[], total = data.length): void {
    this.rows.update(rows => {
      if (!rows.length) return rows;
      const current = new Map(data.map(row => [this.key(row), row]));
      const complete = current.size === total;
      return rows
        .filter(row => !complete || current.has(this.key(row)))
        .map(row => current.get(this.key(row)) ?? row);
    });
  }

  check(page: T[], checked: T[]): void {
    this.cancel();
    const ids = new Set(page.map(this.key));
    this.visible.set(ids);
    this.rows.update(rows => [...rows.filter(row => !ids.has(this.key(row))), ...checked]);
  }

  clear(): void {
    this.cancel();
    this.rows.set([]);
    this.displayed = undefined;
  }

  private cancel(): void {
    this.revision++;
    this.busy.set(false);
  }

  /** Commit only a complete, unique result. Never expose partially loaded IDs to a batch command. */
  selectAll(data: T[], total: number, ps: number): Promise<void> {
    return this.collect(data, total, ps);
  }

  private async collect(data: T[], total: number, ps: number, loadedPage?: number): Promise<void> {
    const revision = ++this.revision;
    this.busy.set(true);
    try {
      const result = new Map<unknown, T>();
      const add = (rows: readonly (T | null)[]) => {
        for (const row of rows) if (row != null) result.set(this.key(row), row);
      };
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
      if (result.size !== total) throw new Error("List changed while checking all pages");
      if (loadedPage != null) this.reconcile([...result.values()]);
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
