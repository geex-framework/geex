import { DestroyRef, ErrorHandler, Injectable, inject } from "@angular/core";
import { NavigationEnd, Router } from "@angular/router";
import { NzModalService, NzModalState } from "ng-zorro-antd/modal";
import { Subject, type Subscription } from "rxjs";

interface ChangeListener {
  types: readonly string[];
  active(): boolean;
  busy(): boolean;
  check(current: () => boolean): Promise<void>;
  modal?: object;
}

/** Messages are hints. Only the page's authorized read can establish a new baseline. */
@Injectable({ providedIn: "root" })
export class GeexDataChanges {
  private readonly events = new Subject<string | undefined>();
  private readonly seen = new Set<string>();
  private readonly router = inject(Router);
  private readonly dialogs = inject(NzModalService);
  private readonly errors = inject(ErrorHandler);
  private epoch = 0;
  private cancelReview?: () => void;

  /** A decision belongs to exactly one dialog, editor and sign-in session. */
  beginReview(close: () => void): (() => boolean) | undefined {
    if (this.cancelReview) return;
    this.cancelReview = close;
    return () => {
      if (this.cancelReview !== close) return false;
      this.cancelReview = undefined;
      return true;
    };
  }

  reset(): void {
    this.seen.clear();
    this.epoch++;
    const close = this.cancelReview;
    this.cancelReview = undefined;
    close?.();
  }

  notify(type?: string, eventId?: string): void {
    if (eventId) {
      if (this.seen.has(eventId)) return;
      this.seen.add(eventId);
      if (this.seen.size > 512) this.seen.delete(this.seen.values().next().value!);
    }
    this.events.next(type);
  }

  watch(lifetime: DestroyRef, page: ChangeListener): () => void {
    let closed = false, pending = false, running = false;
    let epoch = this.epoch;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let waiting: Subscription | undefined;
    const unobstructed = () => {
      const top = this.dialogs.openModals.at(-1);
      // NG-ZORRO keeps a closing dialog on the stack until its exit animation completes.
      return top === page.modal && (!top || top.getState() === NzModalState.OPEN);
    };
    const visible = () => !closed && !lifetime.destroyed && !document.hidden && page.active();
    const schedule = () => {
      if (!pending || running || timer !== undefined || !visible()) return;
      timer = setTimeout(async () => {
        timer = undefined;
        if (!visible() || epoch !== this.epoch) return;
        if (!unobstructed()) {
          // A nested confirmation can close while the editor is still open.
          waiting?.unsubscribe();
          waiting = this.dialogs.openModals.at(-1)?.afterClose.subscribe(schedule);
          return;
        }
        if (page.busy()) { schedule(); return; }
        pending = false;
        running = true;
        const session = epoch;
        const current = () => session === this.epoch && visible() && unobstructed();
        try { await page.check(current); }
        catch (error) { if (current()) this.errors.handleError(error); }
        finally {
          running = false;
          if (!lifetime.destroyed && !current() && session === this.epoch) pending = true;
          schedule();
        }
      }, 120);
    };
    const subscription = this.events.subscribe(type => {
      if (type && !page.types.includes(type)) return;
      epoch = this.epoch;
      pending = true;
      schedule();
    });
    subscription.add(this.router.events.subscribe(event => { if (event instanceof NavigationEnd) schedule(); }));
    subscription.add(this.dialogs.afterAllClose.subscribe(schedule));
    document.addEventListener("visibilitychange", schedule);
    const close = () => {
      closed = true;
      clearTimeout(timer);
      waiting?.unsubscribe();
      subscription.unsubscribe();
      document.removeEventListener("visibilitychange", schedule);
    };
    const unregister = lifetime.onDestroy(close);
    return () => { unregister(); close(); };
  }
}
