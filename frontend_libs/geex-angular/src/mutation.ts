import { inject, signal } from "@angular/core";
import type { AbstractControl } from "@angular/forms";
import type { OperationVariables, TypedDocumentNode } from "@apollo/client";
import { Apollo } from "apollo-angular";
import { escape, isEqual } from "lodash-es";
import { NzMessageService } from "ng-zorro-antd/message";
import { type ModalOptions, NzModalService } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";

import { confirmDiscard, formOptions } from "./delon/base/form-modal";
import { GEEX_I18N } from "./delon/tokens";

/** Compare only editable fields, after converting widget values to their API representation. */
export function changedFields<T extends object>(original: Partial<T>, current: T): Partial<T> {
  const changes: Partial<T> = {};
  for (const key of Object.keys(current) as Array<keyof T>) {
    if (current[key] !== undefined && !isEqual(original[key], current[key])) {
      changes[key] = current[key];
    }
  }
  return changes;
}

export type BatchOperationName = "delete" | "approve" | "submit" | "unApprove" | "unSubmit";

/** One instance per form or independent action. The caller defines what confirms the business operation. */
export class GeexMutation {
  private readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly message = inject(NzMessageService);
  private readonly busy = signal(false);
  readonly pending = this.busy.asReadonly();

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
    try {
      if (args.length === 2) {
        const [execute, confirmed] = args;
        return await this.execute(execute, confirmed);
      }
      const [mutation, variables, confirmed] = args;
      return await this.execute(async () => {
        const result = await firstValueFrom(this.apollo.mutate<T, V>({ mutation, variables, errorPolicy: "none" }));
        return result.error ? undefined : result.data;
      }, confirmed);
    } finally {
      this.busy.set(false);
    }
  }

  private async execute<T>(request: () => Promise<T | undefined>, confirmed: (value: NonNullable<T>) => boolean) {
    let value: T | undefined;
    try {
      value = await request();
    } catch {
      // The Geex Apollo error link already reports transport and GraphQL failures.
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
        if (this.pending()) return false;
        const title = typeof options.nzTitle === "string" ? options.nzTitle : this.I18N.Geex.confirm;
        if (form?.dirty && !await confirmDiscard(this.modal, this.I18N.Geex.editDraft, title)) return false;
        return undefined;
      },
      nzOnOk: async () => {
        try {
          if (form && !form.valid) {
            form.markAllAsTouched();
            return false;
          }
          return await submit();
        } finally {
          // Notify the zoneless footer when the form stays open for another attempt.
          dialog.updateConfig({ nzOkLoading: false });
        }
      },
    });
    return dialog;
  }

  async confirmBatch<T>(
    operation: BatchOperationName,
    rows: ReadonlyArray<{ id?: string; approveStatus?: string }>,
    document: TypedDocumentNode<T, { ids: string[]; remark?: string }>,
    confirmed: (data: NonNullable<Apollo.MutateResult<T>["data"]>, count: number) => boolean,
    title: string,
    remark?: string,
  ): Promise<boolean> {
    if (this.confirming || this.pending()) return false;
    const ids = this.filterBatchIds(operation, rows);
    if (!ids) return false;
    this.confirming = true;
    try {
      let success = false;
      const dialog = this.modal.confirm({
        nzTitle: escape(title),
        nzOnOk: async () => {
          const data = await this.run(document, remark === undefined ? { ids } : { ids, remark }, data => confirmed(data, ids.length));
          success = data !== undefined;
        },
      });
      await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
      return success;
    } finally {
      this.confirming = false;
    }
  }

  private filterBatchIds(operation: BatchOperationName, rows: ReadonlyArray<{ id?: string; approveStatus?: string }>) {
    const labels = this.I18N.Geex.mutation;
    if (!rows.length || rows.some(row => !row.id)) {
      this.message.warning(rows.length ? labels.missingId : labels.selectOne);
      return;
    }
    const [status, hint] = {
      delete: ["Default", labels.requireDefault],
      submit: ["Default", labels.requireDefault],
      approve: ["Submitted", labels.requireSubmitted],
      unSubmit: ["Submitted", labels.requireSubmitted],
      unApprove: ["Approved", labels.requireApproved],
    }[operation];
    if (rows.some(row => row.approveStatus != null && row.approveStatus !== status)) {
      this.message.warning(hint);
      return;
    }
    return [...new Set(rows.map(row => row.id!))];
  }
}
