import { afterNextRender, inject, Injector } from "@angular/core";
import { escape } from "lodash-es";
import { NzModalRef, NzModalService } from "ng-zorro-antd/modal";
import { GEEX_I18N } from "../tokens";
import { confirmDiscard, formOptions, submitModalForm } from "./form-modal";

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
  protected nzModalRef = inject(NzModalRef);

  /** Configure the native footer once ModalHelper has supplied the record. */
  protected configureForm(options: {
    title: string;
    saveText?: string;
    dirty: () => boolean;
    saving: () => boolean;
    disabled: () => boolean;
    save: () => Promise<void>;
  }): void {
    this.title = options.title;
    // The child form initializes while Angular is checking its parent NzModalContainer.
    afterNextRender(() => this.nzModalRef.updateConfig({
      nzTitle: escape(this.title),
      nzFooter: [
        { label: this.modalLabels.cancel, disabled: options.saving, onClick: () => this.nzModalRef.triggerCancel() },
        { label: options.saveText ?? this.modalLabels.save, type: "primary", autoLoading: false, loading: options.saving,
          disabled: () => options.saving() || options.disabled(), onClick: () => this.nzModalRef.triggerOk() },
      ],
      nzOnOk: async () => {
        if (!options.saving() && !options.disabled()) await submitModalForm(this.nzModalRef, options.save);
        // Only the component knows whether the business operation was confirmed and can close with its result.
        return false;
      },
      nzOnCancel: async () => {
        if (this.nzModalRef.getElement().inert || options.saving()) return false;
        if (options.dirty() && !await confirmDiscard(this.dialogs, this.modalLabels.editDraft, this.title)) return false;
        // Only a saved record returns true to the opener.
        return undefined;
      },
    }), { injector: this.injector });
  }

  success(result: any = true): void {
    if (result) {
      this.nzModalRef.close(result);
      this.afterClose(result);
    } else {
      this.close();
    }
  }

  close(_$event?: MouseEvent): void {
    this.nzModalRef.close();
    this.afterClose(undefined);
  }

  /** Hook after modal closes; override for cleanup / analytics. */
  protected afterClose(_result?: unknown): void {}
}
