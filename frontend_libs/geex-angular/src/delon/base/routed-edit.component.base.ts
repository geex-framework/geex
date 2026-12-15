import { Component, DestroyRef, inject, signal } from "@angular/core";
import { ActivatedRoute, Router } from "@angular/router";
import { ReuseTabService } from "@delon/abc/reuse-tab";
import { cloneDeep, escape, isEqual } from "lodash-es";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzModalService } from "ng-zorro-antd/modal";
import { GeexTabService, ListInvalidation } from "../router/geex-tab.service";
import { GEEX_I18N } from "../tokens";
import { GeexHint, GeexTypedFormGroup } from "../types";
import { RoutedComponent } from "./routed.component.base";

/** Bind after loading the record. The reader must include non-form state such as permission selections. */
export class GeexEditDraft<T extends object> {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly tabs = inject(GeexTabService);
  private readonly lists = inject(ListInvalidation);
  private readonly reuse = inject(ReuseTabService, { optional: true });
  private readonly I18N = inject(GEEX_I18N);
  private readonly message = inject(NzMessageService);
  private readonly modal = inject(NzModalService);
  private readonly lifetime = inject(DestroyRef);
  private readonly saving = signal(false);
  readonly pending = this.saving.asReadonly();
  private binding?: { read: () => T; baseline: T; pristine?: () => void };
  private confirmation?: Promise<boolean>;

  constructor(private readonly unsavedConfirmTitle?: () => string) {}

  bind(read: () => T, pristine?: () => void): void {
    this.binding = { read, pristine, baseline: cloneDeep(read()) };
    pristine?.();
  }

  get original(): T | undefined {
    return cloneDeep(this.binding?.baseline);
  }

  get dirty(): boolean {
    return !!this.binding && !isEqual(this.binding.read(), this.binding.baseline);
  }

  async canLeave(): Promise<boolean> {
    if (this.pending()) {
      this.message.info(this.I18N.Geex.editDraft.saving);
      return false;
    }
    if (!this.dirty) return true;
    // Discard by destroying the tab only after navigation succeeds.
    this.confirmation ??= new Promise<boolean>(resolve => {
      const labels = this.I18N.Geex.editDraft;
      const title = this.reuse?.get(this.router.url)?.title.text;
      const page = title && title !== this.router.url ? title : labels.currentPage;
      this.modal.confirm({
        nzTitle: escape(this.unsavedConfirmTitle?.() ?? labels.unsavedTitle.replaceAll("{page}", () => page)),
        nzContent: labels.discardWarning,
        nzCancelText: labels.keepEditing,
        nzOkText: labels.discardChanges,
        nzOkDanger: true,
        nzCentered: true,
        nzAutofocus: "cancel",
        nzOnOk: () => resolve(true),
        nzOnCancel: () => resolve(false),
      });
    }).finally(() => this.confirmation = undefined);
    return this.confirmation;
  }

  async save(execute: (submitted: T, original: T) => Promise<boolean>, fallbackUrl: string): Promise<void> {
    const binding = this.binding;
    if (!binding || this.pending()) return;
    const origin = this.lists.originKey;
    const submitted = cloneDeep(binding.read());
    this.saving.set(true);
    try {
      if (!await execute(cloneDeep(submitted), cloneDeep(binding.baseline))) return;
      if (origin) this.lists.saved.next(origin);
      if (this.lifetime.destroyed || binding !== this.binding) return;
      binding.baseline = submitted;
      if (this.dirty) return;
      binding.pristine?.();
    } finally {
      this.saving.set(false);
    }

    // A detached editor can finish in the background. Never navigate a different tab.
    let active: ActivatedRoute | null = this.router.routerState.root;
    while (active && active !== this.route) active = active.firstChild;
    if (active && !this.router.currentNavigation()) {
      await this.tabs.closeCurrent({ fallbackUrl, refreshOrigin: true });
    }
  }
}

@Component({ template: "", standalone: true })
export abstract class RoutedEditComponent<
  TParams extends GeexHint<{ id?: string }>,
  TEntity extends GeexHint<{ id?: string }>,
  TEditSchema extends object,
> extends RoutedComponent<TParams> {
  readonly draft = new GeexEditDraft<TEditSchema>();
  entity?: GeexHint<TEntity>;
  entityForm?: GeexTypedFormGroup<TEditSchema>;

  protected bindForm(form: GeexTypedFormGroup<TEditSchema>): void {
    this.entityForm = form;
    this.draft.bind(() => form.value, () => form.markAsPristine());
  }

  protected get fallbackUrl(): string {
    const tree = this.router.createUrlTree([this.params().id ? "../../" : "../"], { relativeTo: this.route });
    return this.router.serializeUrl(tree);
  }

  async close(): Promise<void> {
    await this.tabs.closeCurrent({ fallbackUrl: this.fallbackUrl });
  }
}
