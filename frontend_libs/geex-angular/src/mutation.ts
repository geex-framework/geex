import { inject, signal } from "@angular/core";
import type { AbstractControl } from "@angular/forms";
import type { OperationVariables, TypedDocumentNode } from "@apollo/client";
import { Apollo } from "apollo-angular";
import { escape } from "lodash-es";
import { NzMessageService } from "ng-zorro-antd/message";
import { type ModalOptions, NzModalService } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";

import { confirmDiscard, formOptions, submitModalForm } from "./delon/base/form-modal";
import { GEEX_I18N } from "./delon/tokens";

export { changedFields } from "./extensions/form-changes";

/** HTTP and GraphQL can both report a rejected write or a stale preview. */
export function isGeexConflict(error: unknown): boolean {
  const failure = error as { status?: number; statusCode?: number; errors?: { extensions?: { code?: string } }[] } | null;
  return failure?.status === 409 || failure?.statusCode === 409 ||
    (Array.isArray(failure?.errors) && failure.errors.some(item => item?.extensions?.code === "Conflict"));
}

/** One instance per form or independent action. The caller defines what confirms the business operation. */
export class GeexMutation {
  private readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly message = inject(NzMessageService);
  private readonly busy = signal(false);
  readonly pending = this.busy.asReadonly();
  private conflict = false;

  /** Only a rejected write can be refreshed safely. A timeout leaves the outcome unknown. */
  get conflicted(): boolean {
    return this.conflict;
  }

  run<TData, TVariables extends OperationVariables>(
    mutation: TypedDocumentNode<TData, TVariables>,
    variables: NoInfer<TVariables>,
    confirmed: (data: NonNullable<Apollo.MutateResult<TData>["data"]>) => boolean,
  ): Promise<NonNullable<Apollo.MutateResult<TData>["data"]> | undefined>;
  run<T>(execute: () => Promise<T>, confirmed: (value: NonNullable<T>) => boolean): Promise<NonNullable<T> | undefined>;
  async run<T, V extends OperationVariables>(
    ...args: [() => Promise<T>, (value: NonNullable<T>) => boolean]
      | [TypedDocumentNode<T, V>, V, (data: NonNullable<Apollo.MutateResult<T>["data"]>) => boolean]
  ) {
    if (this.busy()) return;
    this.busy.set(true);
    this.conflict = false;
    try {
      if (args.length === 2) {
        const [execute, confirmed] = args;
        return await this.execute(execute, confirmed);
      }
      const [mutation, variables, confirmed] = args;
      return await this.execute(async () => {
        const result = await firstValueFrom(this.apollo.mutate<T, V>({ mutation, variables, errorPolicy: "none" }));
        if (result.error) throw result.error;
        return result.data;
      }, confirmed);
    } finally {
      this.busy.set(false);
    }
  }

  private async execute<T>(request: () => Promise<T | undefined>, confirmed: (value: NonNullable<T>) => boolean) {
    let value: T | undefined;
    try {
      value = await request();
    } catch (error) {
      // The Geex Apollo error link already reports transport and GraphQL failures.
      this.conflict = isGeexConflict(error);
      return;
    }
    if (value == null || !confirmed(value)) {
      this.message.error(this.I18N.Geex.mutation.unconfirmed);
      return;
    }
    return value;
  }

  private confirming = false;
  private readonly modal = inject(NzModalService);

  async confirmRefresh(content = this.I18N.Geex.mutation.conflictMessage): Promise<boolean> {
    const labels = this.I18N.Geex.mutation;
    let accepted = false;
    const dialog = this.modal.confirm({
      nzTitle: labels.conflictTitle,
      nzContent: escape(content),
      nzCancelText: labels.keepDraft,
      nzOkText: labels.refreshData,
      nzAutofocus: "cancel",
      nzOnOk: () => { accepted = true; },
    });
    await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
    return accepted;
  }

  openForm({ form, submit, ...options }: Pick<ModalOptions, "nzTitle" | "nzContent" | "nzOkText" | "nzCancelText"> & {
    form?: AbstractControl;
    submit: () => Promise<boolean>;
  }) {
    const dialog = this.modal.create({
      nzWidth: formOptions.size,
      ...formOptions.modalOptions,
      nzOkText: this.I18N.Geex.save,
      nzCancelText: this.I18N.Geex.cancel,
      ...options,
      nzOnCancel: async () => {
        if (dialog.getElement().inert || this.pending()) return false;
        const title = typeof options.nzTitle === "string" ? options.nzTitle : this.I18N.Geex.confirm;
        if (form?.dirty && !await confirmDiscard(this.modal, this.I18N.Geex.editDraft, title)) return false;
        return undefined;
      },
      nzOnOk: async (): Promise<boolean> => {
        if (dialog.getElement().inert || this.pending()) return false;
        try {
          if (form && !form.valid) {
            form.markAllAsTouched();
            return false;
          }
          return await submitModalForm(dialog, submit);
        } finally {
          // Notify the zoneless footer when the form stays open for another attempt.
          dialog.updateConfig({ nzOkLoading: false });
        }
      },
    });
    return dialog;
  }

  async confirmBatch<T>(
    rows: ReadonlyArray<{ id?: string }>,
    document: TypedDocumentNode<T, { ids: string[] }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    title: string,
  ): Promise<boolean> {
    if (this.confirming || this.pending()) return false;
    const ids = this.batchIds(rows);
    if (!ids) return false;
    this.confirming = true;
    try {
      let success = false;
      const dialog = this.modal.confirm({
        nzTitle: escape(title),
        nzOnOk: async () => {
          const data = await this.run(document, { ids }, data => confirmed(data, ids.length));
          success = data !== undefined;
        },
      });
      await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
      return success;
    } finally {
      this.confirming = false;
    }
  }

  private batchIds(rows: ReadonlyArray<{ id?: string }>) {
    const labels = this.I18N.Geex.mutation;
    if (!rows.length || rows.some(row => !row.id?.trim())) {
      this.message.warning(rows.length ? labels.missingId : labels.selectOne);
      return;
    }
    return [...new Set(rows.map(row => row.id!))];
  }
}
