import { computed, Component, signal, TemplateRef, viewChild } from "@angular/core";
import { Validators } from "@angular/forms";
import { type NzModalRef, NzModalState } from "ng-zorro-antd/modal";
import type { STColumn } from "@delon/abc/st";
import { changedFields, geex, GeexEditConflict, GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { ManagedMessage } from "@geexcode/geex-extensions-messaging";

type Params = {
  pi: number;
  ps: number;
  toUserId: string | null;
};

@Component({
  selector: "app-messaging-admin-list",
  standalone: true,
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent],
  templateUrl: "./admin-messages-list.page.html",
})
export class MessagingAdminListPage extends RoutedListComponent<Params, ManagedMessage> {
  protected override readonly changeTypes = ["Message"];
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    toUserId: { position: "queryParams", default: null, type: "string" },
  };
  private readonly createTpl = viewChild.required<TemplateRef<unknown>>("createTpl");
  private readonly sendTpl = viewChild.required<TemplateRef<unknown>>("sendTpl");
  private readonly revokeTpl = viewChild.required<TemplateRef<unknown>>("revokeTpl");
  readonly severityOptions = ["Info", "Success", "Warn", "Error", "Fatal"] as const;
  readonly createForm = this.fb.nonNullable.group({
    text: ["", Validators.required],
    severity: ["Info" as (typeof this.severityOptions)[number], Validators.required],
  });
  readonly sendForm = this.fb.nonNullable.group({
    userIds: [[] as string[], [Validators.required, Validators.minLength(1)]],
  });
  readonly revokeForm = this.fb.nonNullable.group({
    userIds: [[] as string[], [Validators.required, Validators.minLength(1)]],
  });

  readonly columns = computed<STColumn<ManagedMessage>[]>(() => [
    { title: this.I18N.Messaging.columnText, index: "title", fixed: "left" },
    { title: this.I18N.Messaging.columnType, index: "messageType", className: "text-center" },
    { title: this.I18N.Messaging.columnSeverity, index: "severity", className: "text-center" },
    { title: this.I18N.Messaging.columnCreatedOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.Messaging.columnActions,
      fixed: "right",
      buttons: [
        { text: this.I18N.Messaging.edit, click: item => this.openEdit(item) },
        { text: this.I18N.Messaging.send, click: item => this.openSend(item) },
        { text: this.I18N.Messaging.revoke, click: item => this.openRevoke(item) },
        { text: this.I18N.Messaging.delete, type: "del", click: item => this.remove(item) },
      ],
    },
  ]);

  override async onRouted(params: Params) {
    this.title.set(this.I18N.Messaging.adminTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    return geex.messaging.loadMessages({
      toUserId: params.toUserId ?? undefined,
      skip: (params.pi - 1) * params.ps,
      take: params.ps,
    });
  }

  openCreate(): void {
    this.createForm.reset({ text: "", severity: "Info" });
    const dialog: NzModalRef = this.mutation.openForm({
      nzTitle: this.I18N.Messaging.createModalTitle,
      nzContent: this.createTpl(),
      form: this.createForm,
      afterSuccess: () => this.refresh(),
      submit: async () => {
        const { text, severity } = this.createForm.getRawValue();
        const created = await this.mutation.run(
          context => geex.messaging.createMessage({ text: text.trim(), severity }, context), message => !!message.id,
          { createFor: () => dialog.getState() === NzModalState.OPEN ? dialog : undefined },
        );
        if (!created || dialog.getState() !== NzModalState.OPEN) return false;
        this.msgSrv.success(this.I18N.Messaging.createSuccess);
        return true;
      },
    });
  }

  readonly sending = signal<ManagedMessage | undefined>(undefined);
  private readonly review = new GeexEditConflict();

  private get needsMessageReview(): boolean {
    return this.mutation.conflicted || this.mutation.notFound;
  }

  private async readMessage(id: string) {
    const { items, totalCount } = await geex.messaging.loadMessages({ id, take: 1 });
    const [fresh] = items;
    if (totalCount !== 1 || items.length !== 1 || fresh?.id !== id ||
        typeof fresh.revision !== "string" || typeof fresh.title !== "string") {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      return;
    }
    return fresh;
  }

  private monitorMessage(record: () => ManagedMessage, apply: (fresh: ManagedMessage, overwrite: boolean) => void,
    editing = false) {
    this.review.reset();
    const accept = (fresh: ManagedMessage, overwrite: boolean) => {
      // Only this message was reviewed. Other selected versions may still be stale.
      const replace = (rows: ManagedMessage[]) => rows.map(row => row.id === fresh.id ? fresh : row);
      this.data.update(replace);
      this.selection.rows.update(replace);
      apply(fresh, overwrite);
    };
    const recover = (initial?: ManagedMessage) => {
      const item = record();
      return this.review.reject(item, {
        current: () => item === record(),
        confirm: () => this.mutation.confirmRefresh(),
        read: async () => {
          const fresh = initial ?? await this.readMessage(item.id);
          initial = undefined;
          return fresh;
        },
        review: fresh => {
          const draft = this.createForm.getRawValue();
          const text = editing && draft.text.trim() !== item.title?.trim();
          const severity = editing && draft.severity !== item.severity;
          return this.mutation.reviewChanges([
            { label: this.I18N.Messaging.columnText, baseline: item.title, latest: fresh.title, draft: draft.text.trim(), changed: text },
            { label: this.I18N.Messaging.columnSeverity, baseline: item.severity, latest: fresh.severity,
              draft: draft.severity, changed: severity },
          ], text || severity);
        },
        apply: accept,
      });
    };
    return {
      recover,
      review: {
        required: () => this.review.has(record()),
        refresh: () => this.review.retry(record()),
      },
      watch: {
        types: this.changeTypes,
        check: async (current: () => boolean) => {
          const item = record();
          if (this.review.has(item)) return;
          const fresh = await this.readMessage(item.id);
          if (!current() || item !== record() || this.mutation.pending() || fresh?.revision === item.revision) return;
          if (editing && fresh && !this.createForm.dirty) accept(fresh, false);
          else await recover(fresh);
        },
      },
    };
  }

  openEdit(item: ManagedMessage): void {
    const fields = (message: ManagedMessage) => ({
      text: message.title?.trim() ?? "",
      severity: (message.severity ?? "Info") as (typeof this.severityOptions)[number],
    });
    let original = fields(item);
    this.createForm.reset(original);
    const { recover, watch, review } = this.monitorMessage(() => item, (fresh, overwrite) => {
      const { text, severity } = this.createForm.getRawValue();
      const changes = changedFields(original, { text: text.trim(), severity });
      item = fresh;
      original = fields(item);
      this.createForm.reset(original);
      if (overwrite) {
        this.createForm.patchValue(changes);
        this.createForm.markAsDirty();
      }
    }, true);
    this.mutation.openForm({
      watch,
      review,
      nzTitle: this.I18N.Messaging.editModalTitle,
      nzContent: this.createTpl(),
      form: this.createForm,
      afterSuccess: () => this.refresh(),
      submit: async () => {
        const { text, severity } = this.createForm.getRawValue();
        if (this.review.has(item)) return this.review.retry(item);
        const changes = changedFields(original, { text: text.trim(), severity });
        if (!Object.keys(changes).length) {
          this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
          return false;
        }
        const saved = await this.mutation.run(
          () => geex.messaging.editMessage({ id: item.id, revision: item.revision, ...changes }), ok => ok === true,
        );
        if (!saved) return this.needsMessageReview ? recover() : false;
        this.msgSrv.success(this.I18N.Messaging.editSuccess);
        return true;
      },
    });
  }

  openSend(item: ManagedMessage): void {
    const { recover, watch, review } = this.monitorMessage(() => item, fresh => {
      item = fresh;
      this.sending.set(fresh);
      this.sendForm.reset({ userIds: [] });
    });
    this.sending.set(item);
    this.sendForm.reset({ userIds: [] });
    this.mutation.openForm({
      watch,
      review,
      nzTitle: this.I18N.Messaging.sendModalTitle,
      nzContent: this.sendTpl(),
      form: this.sendForm,
      nzOkText: this.I18N.Messaging.send,
      afterSuccess: () => this.refresh(),
      submit: async () => {
        if (this.review.has(item)) return this.review.retry(item);
        const toUserIds = this.sendForm.getRawValue().userIds.filter(Boolean);
        if (!toUserIds.length) return false;
        const sent = await this.mutation.run(
          () => geex.messaging.sendMessage({ messageId: item.id, revision: item.revision, toUserIds }), ok => ok === true,
        );
        if (sent) {
          this.msgSrv.success(this.I18N.Messaging.sendSuccess);
          return true;
        }
        return this.needsMessageReview ? recover() : false;
      },
    });
  }

  openRevoke(item: ManagedMessage): void {
    const { recover, watch, review } = this.monitorMessage(() => item, fresh => {
      item = fresh;
      this.revokeForm.reset({ userIds: [] });
    });
    this.revokeForm.reset({ userIds: [] });
    this.mutation.openForm({
      watch,
      review,
      afterSuccess: () => this.refresh(),
      nzTitle: this.I18N.Messaging.revokeModalTitle,
      nzContent: this.revokeTpl(),
      form: this.revokeForm,
      nzOkText: this.I18N.Messaging.revoke,
      submit: async () => {
        if (this.review.has(item)) return this.review.retry(item);
        const userIds = this.revokeForm.getRawValue().userIds.filter(Boolean);
        if (!userIds.length) {
          return false;
        }
        if (!await this.mutation.run(() => geex.messaging.deleteMessageDistributions(item.id, item.revision, userIds), ok => ok === true))
          return this.needsMessageReview ? recover() : false;
        this.msgSrv.success(this.I18N.Messaging.revokeSuccess);
        return true;
      },
    });
  }

  async remove(item: ManagedMessage): Promise<void> {
    const rows = this.data();
    if (this.pageConflict.has(rows)) {
      await this.pageConflict.retry(rows);
      return;
    }
    if (!await this.mutation.run(() => geex.messaging.deleteMessage(item.id, item.revision), ok => ok === true)) {
      if (this.needsMessageReview) await this.rejectPage(rows);
      return;
    }
    this.msgSrv.success(this.I18N.Messaging.deleteSuccess);
    this.selection.clear();
    await this.refresh();
  }
}
