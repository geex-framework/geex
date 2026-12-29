import { GeexDataChanges } from "./data-changes";
import { DestroyRef, inject, Injector, signal } from "@angular/core";
import type { AbstractControl } from "@angular/forms";
import { ServerError, type OperationVariables, type TypedDocumentNode } from "@apollo/client";
import { Apollo } from "apollo-angular";
import { escape } from "lodash-es";
import { NzMessageService } from "ng-zorro-antd/message";
import { type ModalOptions, NzModalService } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";

import { confirmDiscard, formOptions, registerModalForm, submitModalForm } from "./delon/base/form-modal";
import { ChangeReviewComponent, type GeexFieldChange } from "./change-review.component";
import { GEEX_I18N } from "./delon/tokens";

export { changedFields } from "./extensions/form-changes";

export interface GeexConflict {
  reason?: "DuplicateValue" | "SelectionChanged" | "RevisionChanged";
  field?: string;
  message?: string;
}

/** Apollo's HTTP link wraps non-2xx Angular responses in a ServerError. */
function rejectionDetails(error: unknown): { conflict?: GeexConflict; unregisteredRequestNo?: string; notFound?: boolean } {
  type Rejection = { message?: string; extensions?: { code?: string; reason?: string; field?: string; unregisteredRequestNo?: string } };
  const failure = error as { status?: number; statusCode?: number; errors?: Rejection[]; error?: { errors?: Rejection[] } } | null;
  let errors = failure?.errors ?? failure?.error?.errors;
  const status = failure?.statusCode ?? failure?.status;
  if ((failure?.statusCode === 409 || failure?.statusCode === 400 || failure?.statusCode === 404) && ServerError.is(error)) {
    try {
      errors = JSON.parse(error.bodyText)?.errors;
    } catch {
      errors = undefined;
    }
  }
  const conflict = Array.isArray(errors) && errors.find(item => item?.extensions?.code === "Conflict");
  if (conflict) {
    const { reason, field } = conflict.extensions!;
    const marker = conflict.extensions?.unregisteredRequestNo;
    const unregisteredRequestNo = errors?.length === 1 && (status == null || status === 200 || status === 409 || status === 400)
      && typeof marker === "string" && marker ? marker : undefined;
    return { unregisteredRequestNo, conflict: {
      reason: reason === "DuplicateValue" || reason === "SelectionChanged" || reason === "RevisionChanged" ? reason : undefined,
      field: typeof field === "string" ? field : undefined,
      message: typeof conflict.message === "string" ? conflict.message : undefined,
    } };
  }
  if (status === 409) return { conflict: {} };
  const rejection = Array.isArray(errors) && errors.length === 1 ? errors[0]?.extensions : undefined;
  if ((status == null || status === 200 || status === 400 || status === 404) && rejection?.code === "NotFound")
    return { notFound: true };
  if ((status == null || status === 400 || status === 200) && rejection?.code === "VALIDATION_ERROR" &&
      typeof rejection.unregisteredRequestNo === "string" && rejection.unregisteredRequestNo) {
    return { unregisteredRequestNo: rejection.unregisteredRequestNo };
  }
  return {};
}

export function isGeexConflict(error: unknown): boolean {
  return !!rejectionDetails(error).conflict;
}

/** One instance per form or independent action. The caller defines what confirms the business operation. */
export class GeexMutation {
  private readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly message = inject(NzMessageService);
  private readonly busy = signal(false);
  readonly pending = this.busy.asReadonly();
  private rejection?: ReturnType<typeof rejectionDetails>;

  get unregisteredRequestNo(): string | undefined {
    return this.rejection?.unregisteredRequestNo;
  }

  get conflict(): Readonly<GeexConflict> | undefined {
    return this.rejection?.conflict;
  }

  /** Only a rejected write can be refreshed safely. A timeout leaves the outcome unknown. */
  get conflicted(): boolean {
    return !!this.conflict;
  }

  /** A business object was missing. Only the caller can identify which object by rereading it. */
  get notFound(): boolean {
    return this.rejection?.notFound === true;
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
    this.rejection = undefined;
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
      this.rejection = rejectionDetails(error);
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
  private readonly injector = inject(Injector);

  async reviewChanges(rows: GeexFieldChange[], allow: boolean): Promise<"keep" | "refresh" | "overwrite"> {
    let close = () => {};
    const finish = this.injector.get(GeexDataChanges).beginReview(() => close());
    if (!finish) return "keep";
    let result: "refresh" | "overwrite" | undefined;
    let current = false;
    try {
      const labels = this.I18N.Geex.mutation;
      const dialog = this.modal.create<ChangeReviewComponent, { rows: GeexFieldChange[]; allow: boolean }, "refresh" | "overwrite">({
        nzTitle: labels.conflictTitle,
        nzContent: ChangeReviewComponent,
        nzData: { rows, allow },
        nzWidth: 720,
        nzAutofocus: null,
        nzFooter: [
          { label: labels.keepDraft, onClick: () => dialog.close() },
          { label: labels.refreshData, type: "primary", onClick: () => dialog.close("refresh") },
          ...(allow ? [{ label: labels.overwrite, danger: true, onClick: () => dialog.close("overwrite") }] : []),
        ],
      });
      close = () => dialog.close();
      result = await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
    } finally {
      current = finish();
    }
    if (!current) return "keep";
    return result === "refresh" || (allow && result === "overwrite") ? result : "keep";
  }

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

  openForm({ form, submit, afterSuccess, watch, review, ...options }: Pick<ModalOptions, "nzTitle" | "nzContent" | "nzOkText" | "nzCancelText"> & {
    form?: AbstractControl;
    /** A stale draft may be incomplete. In review mode only the refresh action can run. */
    review?: { required(): boolean; refresh(): Promise<boolean> };
    watch?: { types: readonly string[]; check(current: () => boolean): Promise<void> };
    submit: () => Promise<boolean>;
    /** Navigation and list invalidation must wait until the form guard is released. */
    afterSuccess?: () => void | Promise<unknown>;
  }) {
    let saved = false, checking = false;
    const dialog = this.modal.create({
      nzWidth: formOptions.size,
      ...formOptions.modalOptions,
      nzOkText: this.I18N.Geex.save,
      nzCancelText: this.I18N.Geex.cancel,
      ...options,
      nzOnCancel: (): Promise<false | undefined> => cancel(),
      nzOnOk: async (): Promise<boolean> => {
        if (checking || dialog.getElement().inert || this.pending()) return false;
        try {
          const refreshing = review?.required() ? review : undefined;
          if (!refreshing && form && !form.valid) {
            form.markAllAsTouched();
            return false;
          }
          saved = await submitModalForm(dialog, refreshing ? () => refreshing.refresh() : submit);
          return saved;
        } finally {
          // Notify the zoneless footer when the form stays open for another attempt.
          dialog.updateConfig({ nzOkLoading: false });
        }
      },
    });
    const cancel = registerModalForm(dialog, {
      saving: this.pending,
      dirty: () => !!form?.dirty,
      confirm: () => confirmDiscard(this.modal, this.I18N.Geex.editDraft,
        typeof options.nzTitle === "string" ? options.nzTitle : this.I18N.Geex.confirm),
    });
    if (watch) {
      const stop = this.injector.get(GeexDataChanges).watch(this.injector.get(DestroyRef), {
        types: watch.types, modal: dialog, active: () => this.modal.openModals.includes(dialog),
        busy: () => checking || this.pending() || dialog.getElement().inert,
        check: async current => {
          checking = true;
          try { await watch.check(current); }
          finally { checking = false; }
        },
      });
      dialog.afterClose.subscribe({ complete: stop });
    }
    if (afterSuccess) {
      void firstValueFrom(dialog.afterClose, { defaultValue: undefined })
        .then(() => saved ? afterSuccess() : undefined)
        .catch(() => this.message.error(this.I18N.Geex.editLoadFailed));
    }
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
    return this.confirmAction(title, async () =>
      (await this.run(document, { ids }, data => confirmed(data, ids.length))) !== undefined);
  }

  async confirmAction(title: string, action: () => Promise<boolean>): Promise<boolean> {
    if (this.confirming || this.pending()) return false;
    this.confirming = true;
    try {
      let submission: Promise<boolean> | undefined;
      const dialog = this.modal.confirm({
        nzTitle: escape(title),
        nzOnCancel: () => !submission,
        nzOnOk: async (): Promise<void> => {
          dialog.updateConfig({ nzCancelDisabled: true });
          submission ??= action();
          await submission;
        },
      });
      await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
      // Navigation can destroy a dialog before its write returns.
      return await (submission ?? false);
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
