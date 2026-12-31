import { GeexDataChanges } from "../../data-changes";
import { afterNextRender, DestroyRef, inject, Injector, signal, type TemplateRef } from "@angular/core";
import { escape } from "lodash-es";
import { NzModalRef, NzModalService } from "ng-zorro-antd/modal";
import { take } from "rxjs";
import { GEEX_I18N } from "../tokens";
import { confirmDiscard, formOptions, registerModalForm, submitModalForm } from "./form-modal";

/**
 * Base for components opened inside nz-modal.
 * NzModalRef is required; only use for modal-hosted components.
 */
export abstract class ModalComponentBase {
  static readonly formOptions = formOptions;
  private readonly injector = inject(Injector);
  private readonly modalLabels = inject(GEEX_I18N).Geex;
  private readonly dialogs = inject(NzModalService);
  title = this.modalLabels.create;
  loading = false;
  private readonly checks = signal(0);
  protected nzModalRef = inject(NzModalRef);

  constructor() {
    this.nzModalRef.afterClose.pipe(take(1)).subscribe(result => this.afterClose(result));
  }

  protected watchChanges(types: readonly string[], busy: () => boolean, check: (current: () => boolean) => Promise<void>) {
    this.injector.get(GeexDataChanges).watch(this.injector.get(DestroyRef), {
      types, modal: this.nzModalRef, active: () => this.dialogs.openModals.includes(this.nzModalRef), busy,
      check: async current => {
        this.checks.update(count => count + 1);
        try { await check(current); }
        finally { this.checks.update(count => count - 1); }
      },
    });
  }

  /** Configure the native footer once ModalHelper has supplied the record. */
  protected configureForm(options: {
    title: string;
    titleTemplate?: TemplateRef<object>;
    saveText?: string;
    dirty: () => boolean;
    saving: () => boolean;
    disabled: () => boolean;
    save: () => Promise<void>;
  }): void {
    this.title = options.title;
    const disabled = () => this.checks() > 0 || options.saving() || options.disabled();
    const cancel = registerModalForm(this.nzModalRef, {
      dirty: options.dirty,
      saving: options.saving,
      confirm: () => confirmDiscard(this.dialogs, this.modalLabels.editDraft, this.title),
    });
    // The child form initializes while Angular is checking its parent NzModalContainer.
    afterNextRender(() => this.nzModalRef.updateConfig({
      nzTitle: options.titleTemplate ?? escape(this.title),
      nzFooter: [
        { label: this.modalLabels.cancel, disabled: options.saving, onClick: () => this.nzModalRef.triggerCancel() },
        { label: options.saveText ?? this.modalLabels.save, type: "primary", autoLoading: false, loading: options.saving,
          disabled, onClick: () => this.nzModalRef.triggerOk() },
      ],
      nzOnOk: async () => {
        if (!disabled()) await submitModalForm(this.nzModalRef, options.save);
        // Only the component knows whether the business operation was confirmed and can close with its result.
        return false;
      },
      nzOnCancel: cancel,
    }), { injector: this.injector });
  }

  success(result: any = true): void {
    this.nzModalRef.close(result || undefined);
  }

  close(_$event?: MouseEvent): void {
    this.nzModalRef.close();
  }

  /** Hook after modal closes; override for cleanup / analytics. */
  protected afterClose(_result?: unknown): void {}
}
