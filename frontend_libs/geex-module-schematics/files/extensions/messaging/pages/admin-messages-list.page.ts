import { Component, inject, OnInit, signal, TemplateRef, viewChild } from "@angular/core";
import { FormBuilder, Validators } from "@angular/forms";
import type { STChange, STColumn } from "@delon/abc/st";
import { geex, GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { NzMessageService } from "ng-zorro-antd/message";
import { SharedModule } from "@/shared/shared.module";
import type { MessagingMessage } from "@geexcode/geex-extensions-messaging";

@Component({
  selector: "app-messaging-admin-list",
  standalone: true,
  imports: [SharedModule],
  templateUrl: "./admin-messages-list.page.html",
})
export class MessagingAdminListPage implements OnInit {
  readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  private readonly message = inject(NzMessageService);
  private readonly fb = inject(FormBuilder);
  private readonly createTpl = viewChild.required<TemplateRef<unknown>>("createTpl");
  private readonly sendTpl = viewChild.required<TemplateRef<unknown>>("sendTpl");
  readonly loading = signal(false);
  readonly data = signal<MessagingMessage[]>([]);
  readonly total = signal(0);
  pageIndex = 1;
  pageSize = 10;
  readonly severityOptions = ["Info", "Success", "Warn", "Error", "Fatal"] as const;
  readonly createForm = this.fb.nonNullable.group({
    text: ["", Validators.required],
    severity: ["Info" as (typeof this.severityOptions)[number], Validators.required],
  });
  readonly sendForm = this.fb.nonNullable.group({
    userIds: ["", Validators.required],
  });

  readonly columns: Array<STColumn<MessagingMessage>> = [
    { title: this.I18N.Messaging.columnText, index: "title" },
    { title: this.I18N.Messaging.columnType, index: "messageType" },
    { title: this.I18N.Messaging.columnSeverity, index: "severity" },
    { title: this.I18N.Messaging.columnCreatedOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.Messaging.columnActions,
      buttons: [
        { text: this.I18N.Messaging.send, click: item => this.openSend(item) },
        { text: this.I18N.Messaging.delete, type: "del", click: item => this.remove(item) },
      ],
    },
  ];

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    try {
      const result = await geex.messaging.loadMessages({
        skip: (this.pageIndex - 1) * this.pageSize,
        take: this.pageSize,
      });
      this.data.set(result.items);
      this.total.set(result.totalCount);
    } finally {
      this.loading.set(false);
    }
  }

  onTableChange(change: STChange): void {
    if (change.type === "pi" || change.type === "ps") {
      this.pageIndex = change.pi ?? this.pageIndex;
      this.pageSize = change.ps ?? this.pageSize;
      void this.load();
    }
  }

  openCreate(): void {
    this.createForm.reset({ text: "", severity: "Info" });
    this.mutation.openForm({
      nzTitle: this.I18N.Messaging.createModalTitle,
      nzContent: this.createTpl(),
      submit: async () => {
        if (this.createForm.invalid) {
          this.createForm.markAllAsTouched();
          return false;
        }
        const { text, severity } = this.createForm.getRawValue();
        const created = await this.mutation.run(
          () => geex.messaging.createMessage({ text: text.trim(), severity }), message => !!message.id,
        );
        if (!created) return false;
        this.message.success(this.I18N.Messaging.createSuccess);
        await this.load();
        return true;
      },
    });
  }

  openSend(item: MessagingMessage): void {
    this.sendForm.reset({ userIds: "" });
    this.mutation.openForm({
      nzTitle: this.I18N.Messaging.sendModalTitle,
      nzContent: this.sendTpl(),
      submit: async () => {
        if (this.sendForm.invalid) {
          this.sendForm.markAllAsTouched();
          return false;
        }
        const toUserIds = this.sendForm
          .getRawValue()
          .userIds.split(",")
          .map(x => x.trim())
          .filter(Boolean);
        if (!toUserIds.length) {
          return false;
        }
        if (!(await this.mutation.run(() => geex.messaging.sendMessage({ messageId: item.id, toUserIds }), ok => ok === true))) return false;
        this.message.success(this.I18N.Messaging.sendSuccess);
        return true;
      },
    });
  }

  async remove(item: MessagingMessage): Promise<void> {
    if (!(await this.mutation.run(() => geex.messaging.deleteMessage(item.id), ok => ok === true))) return;
    this.message.success(this.I18N.Messaging.deleteSuccess);
    await this.load();
  }
}
