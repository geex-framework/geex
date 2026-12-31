import { signal } from "@angular/core";

type Review<T> = (value: NonNullable<T>) => Promise<"keep" | "refresh" | "overwrite">;

type EditRecovery<T> = {
  current(): boolean;
  read(): Promise<T | null | undefined>;
  apply(value: NonNullable<T>, overwrite: boolean): void | Promise<void>;
} & ({ review: Review<T>; confirm?: never } | { confirm(): Promise<boolean>; review?: Review<T> });

/** The failed baseline belongs to one editor instance, not to every mutation on the page. */
export class GeexEditConflict {
  private readonly rejected = signal<{ target: object; recover: () => Promise<void> } | undefined>(undefined);
  private readonly busy = signal(false);
  readonly refreshing = this.busy.asReadonly();

  has(target?: object): boolean {
    return !!target && this.rejected()?.target === target;
  }

  reset(): void {
    this.rejected.set(undefined);
  }

  reject<T>(target: object, action: EditRecovery<T>): Promise<false> {
    if (!action.current() || this.has(target)) return Promise.resolve(false);
    const pending = {
      target,
      recover: async () => {
        const current = () => this.rejected() === pending && action.current();
        if (!current() || (!action.review && !await action.confirm?.()) || !current()) return;
        let value: T | null | undefined;
        try {
          value = await action.read();
        } catch {
          // The query adapter reports read failures. Keep the rejected draft available for another read.
          return;
        }
        if (value == null || !current()) return;
        const decision = action.review ? await action.review(value) : "refresh";
        if (decision === "keep" || !current()) return;
        await action.apply(value, decision === "overwrite");
        if (this.rejected() === pending) this.reset();
      },
    };
    this.rejected.set(pending);
    return this.retry(target);
  }

  async retry(target: object): Promise<false> {
    const pending = this.rejected();
    if (!pending || pending.target !== target || this.busy()) return false;
    this.busy.set(true);
    try {
      await pending.recover();
    } finally {
      this.busy.set(false);
    }
    // Refreshing is never itself a successful save.
    return false;
  }
}
