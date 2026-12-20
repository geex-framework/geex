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
    this.scope = scope;
  }

  // ST reports visible rows alone. A server page also supplies the total for reconciling saved selections.
  show(page: T[], total?: number): void {
    this.visible.set(new Set(page.map(this.key)));
    if (total != null) this.reconcile(page, total);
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
  }

  private cancel(): void {
    this.revision++;
    this.busy.set(false);
  }

  /** Commit only a complete, unique result. Never expose partially loaded IDs to a batch command. */
  async selectAll(data: T[], total: number, ps: number): Promise<void> {
    const revision = ++this.revision;
    this.busy.set(true);
    try {
      const selected = new Map<unknown, T>();
      const add = (rows: readonly (T | null)[]) => {
        for (const row of rows) if (row != null) selected.set(this.key(row), row);
      };
      if (data.length === total) add(data);
      else if (this.loadPage && ps > 0) {
        for (let pi = 1; pi <= Math.ceil(total / ps); pi++) {
          const result = await this.loadPage(pi, ps);
          if (revision !== this.revision) return;
          const page = requireListPage(result);
          if (page.totalCount !== total) break;
          add(page.items);
        }
      }
      if (selected.size !== total) throw new Error("List changed while selecting all pages");
      this.rows.set([...selected.values()]);
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
}
