import { GeexDataChanges } from "./data-changes";
import { DestroyRef, inject, Injector, signal } from "@angular/core";
import type { AbstractControl } from "@angular/forms";
import { NavigationStart, Router } from "@angular/router";
import { ServerError, type OperationVariables, type TypedDocumentNode } from "@apollo/client";
import { Apollo } from "apollo-angular";
import { getOperationAST, type DocumentNode } from "graphql";
import { escape } from "lodash-es";
import { NzMessageService } from "ng-zorro-antd/message";
import { type ModalOptions, NzModalService, NzModalState } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";

import { confirmDiscard, formOptions, registerModalForm, submitModalForm } from "./delon/base/form-modal";
import { ChangeReviewComponent, type GeexFieldChange } from "./change-review.component";
import { GEEX_I18N } from "./delon/tokens";
import { MutationRequest } from "./http/create-result";
import { bindMutationDraft } from "./mutation-draft";

export { changedFields } from "./extensions/form-changes";

export interface GeexConflict {
  reason?: "DuplicateValue" | "SelectionChanged" | "RevisionChanged";
  field?: string;
  message?: string;
}

/** Forward this to the SDK. Only the method issuing an ordinary create marks the HTTP request. */
export type GeexMutationContext = Pick<MutationRequest, "forCreate">;
type Callback<T> = [
  execute: (context: GeexMutationContext) => Promise<T>,
  confirmed: (value: NonNullable<T>) => boolean,
];

interface Draft {
  unverified?: boolean;
  open?(): boolean;
  cancelReview?(): void;
}

// Match the actual root field, independent of the operation name, alias or variable name.
function ordinaryCreate(document: DocumentNode, variables: OperationVariables): boolean {
  const operation = getOperationAST(document);
  if (operation?.operation !== "mutation" || operation.selectionSet.selections.length !== 1) return false;
  const [field] = operation.selectionSet.selections;
  if (field?.kind !== "Field" || !/^create(?:[A-Z_]|$)/.test(field.name.value)) return false;
  // A write on an existing aggregate and a numbered request have their own reconciliation.
  if (field.arguments?.some(arg => arg.name.value === "id")) return false;
  const request = field.arguments?.find(arg => arg.name.value === "request")?.value;
  if (request?.kind !== "Variable") return true;
  const input = variables[request.name.value] as Record<string, unknown> | undefined;
  const numbered = [input?.requestNo, input?.refundRequestNo].some(value => typeof value === "string" && value.trim());
  return !numbered && !(input?.associatedEntityId && typeof input.associatedEntityRevision === "string");
}

function hasPartialData(data: unknown): boolean {
  return data != null && (typeof data !== "object" || Object.values(data).some(value => value != null));
}

/** Apollo's HTTP link wraps non-2xx Angular responses in a ServerError. */
function rejectionDetails(error: unknown, creating = false): {
  conflict?: GeexConflict; unregisteredRequestNo?: string; notFound?: boolean; unconfirmed?: boolean;
} {
  type Rejection = { message?: string; extensions?: { code?: string; reason?: string; field?: string; unregisteredRequestNo?: string } };
  type RejectionBody = { errors?: Rejection[]; data?: unknown };
  const failure = error as (RejectionBody & { status?: number; statusCode?: number; error?: RejectionBody }) | null;
  let errors = failure?.errors ?? failure?.error?.errors;
  let data = failure?.data ?? failure?.error?.data;
  const status = failure?.statusCode ?? failure?.status;
  if ((failure?.statusCode === 409 || failure?.statusCode === 400 || failure?.statusCode === 404) && ServerError.is(error)) {
    try {
      const body = JSON.parse(error.bodyText) as RejectionBody | null;
      errors = body?.errors;
      data = body?.data;
    } catch {
      errors = undefined;
    }
  }
  if (creating) {
    const rejected = status === 401 || status === 403 || status === 409 ||
      (Array.isArray(errors) && errors.length > 0 && errors.every(item => {
        const code = item?.extensions?.code;
        if (status === 404) return code === "NotFound";
        if (status != null && status !== 200 && status !== 400) return false;
        return code === "VALIDATION_ERROR" || code === "Conflict" || code === "NotFound" ||
          code === "AUTH_NOT_AUTHORIZED" || code === "AUTH_NOT_AUTHENTICATED";
      }));
    if (!rejected || hasPartialData(data)) return { unconfirmed: true };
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
  private readonly lifetime = inject(DestroyRef);
  private draft: Draft = {};

  constructor() {
    bindMutationDraft(this, () => this.startDraft(), () => this.reviewPending());
  }

  private startDraft(draft: Draft = {}): Draft {
    this.draft.cancelReview?.();
    this.draft = draft;
    this.rejection = undefined;
    this.busy.set(false);
    return draft;
  }

  private current(draft: Draft): boolean {
    return this.draft === draft && !this.lifetime.destroyed && (draft.open?.() ?? true);
  }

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
  run<T>(...args: Callback<T>): Promise<NonNullable<T> | undefined>;
  run<T, V extends OperationVariables>(
    ...args: Callback<T> | [TypedDocumentNode<T, V>, V, (data: NonNullable<Apollo.MutateResult<T>["data"]>) => boolean]
  ) {
    if (args.length === 2) return this.attempt(...args);
    const [mutation, variables, confirmed] = args;
    return this.attempt(async context => {
      const creating = ordinaryCreate(mutation, variables);
      const result = await firstValueFrom(this.apollo.mutate<T, V>({
        mutation, variables, errorPolicy: "none", ...(creating && { context: context.forCreate() }),
      }));
      if (result.error) {
        if (creating && hasPartialData(result.data)) return;
        throw result.error;
      }
      return result.data;
    }, confirmed);
  }

  private reviewPending(): Promise<void> | undefined {
    return this.draft.unverified ? this.attempt() : undefined;
  }

  private async attempt<T = void>(...args: [] | Callback<T | undefined>) {
    const draft = this.draft;
    if (this.busy() || !this.current(draft)) return;
    this.busy.set(true);
    this.rejection = undefined;
    try {
      if (draft.unverified) {
        await this.verifyCreation(draft);
        return;
      }
      if (!args.length) return;
      return await this.execute(draft, ...args);
    } finally {
      if (this.draft === draft) this.busy.set(false);
    }
  }

  private async execute<T>(draft: Draft, request: (context: GeexMutationContext) => Promise<T | undefined>, confirmed: (value: NonNullable<T>) => boolean) {
    const context = new MutationRequest(() => this.current(draft));
    let value: T | undefined;
    try {
      value = await request(context);
    } catch (error) {
      if (!this.current(draft)) return;
      this.rejection = rejectionDetails(error, context.creating);
      if (!this.rejection.unconfirmed) return;
    }
    if (!this.current(draft)) return;
    if (value != null && confirmed(value)) return value;
    if (context.creating) {
      draft.unverified = true;
      this.message.warning(this.I18N.Geex.mutation.checkCreate);
    } else {
      this.message.error(this.I18N.Geex.mutation.unconfirmed);
    }
    return;
  }

  private async verifyCreation(draft: Draft): Promise<void> {
    let close = () => {};
    const finish = this.injector.get(GeexDataChanges).beginReview(() => close());
    if (!finish) return;
    let accepted = false, current = true;
    try {
      const labels = this.I18N.Geex.mutation;
      const dialog = this.modal.confirm({
        nzTitle: labels.verifyCreateTitle, nzContent: labels.verifyCreate,
        nzCancelText: this.I18N.Geex.cancel, nzOkText: labels.notCreated,
        nzAutofocus: "cancel", nzOnOk: () => true,
      });
      draft.cancelReview = close = () => {
        if (!current) return;
        current = false;
        dialog.close();
      };
      // Switching to a cached tab can detach the editor without destroying it.
      const stop = this.injector.get(Router, null)?.events.subscribe(event => {
        if (event instanceof NavigationStart) close();
      });
      const remove = this.lifetime.onDestroy(close);
      try {
        accepted = (await firstValueFrom(dialog.afterClose, { defaultValue: undefined })) === true;
      } finally {
        stop?.unsubscribe();
        remove();
      }
    } finally {
      draft.cancelReview = undefined;
      if (finish() && current && accepted && this.current(draft)) draft.unverified = false;
    }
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
    const draft = this.startDraft({ open: () => dialog.getState() === NzModalState.OPEN });
    const dialog = this.modal.create({
      nzWidth: formOptions.size,
      ...formOptions.modalOptions,
      nzOkText: this.I18N.Geex.save,
      nzCancelText: this.I18N.Geex.cancel,
      ...options,
      nzOnCancel: (): Promise<false | undefined> => cancel(),
      nzOnOk: async (): Promise<boolean> => {
        if (!this.current(draft) || checking || dialog.getElement().inert || this.pending()) return false;
        try {
          const refreshing = review?.required() ? review : undefined;
          if (!refreshing && form && !form.valid) {
            form.markAllAsTouched();
            return false;
          }
          const submitted = await submitModalForm(dialog, () => this.reviewPending() ?? (refreshing ? refreshing.refresh() : submit()));
          saved = submitted && this.current(draft);
          return saved;
        } finally {
          // Notify the zoneless footer when the form stays open for another attempt.
          if (this.current(draft)) dialog.updateConfig({ nzOkLoading: false });
        }
      },
    });
    dialog.afterClose.subscribe({ complete: () => {
      if (this.draft === draft) this.startDraft();
    } });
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
