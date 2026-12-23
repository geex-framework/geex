import { Router, NavigationEnd } from "@angular/router";
import { takeUntilDestroyed, toSignal } from "@angular/core/rxjs-interop";
import { Component, computed, inject, effect, OnInit, signal } from "@angular/core";
import { GeexMessageActions } from "@geexcode/geex-extensions-messaging";
import type { STColumn } from "@delon/abc/st";
import { geex, GEEX_I18N, GeexMutation, GeexSubscriptionConnection, GeexListSelection, ListPageLayoutComponent } from "@geexcode/geex-angular";
import { NzMessageService } from "ng-zorro-antd/message";
import { SharedModule } from "@/shared/shared.module";
import { deliveryKey, type ReceivedMessage } from "@geexcode/geex-extensions-messaging";

@Component({
  selector: "app-messaging-unread-list",
  standalone: true,
  imports: [ListPageLayoutComponent, SharedModule],
  templateUrl: "./unread-list.page.html",
})
export class MessagingUnreadListPage implements OnInit {
  readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  private readonly message = inject(NzMessageService);
  private readonly actions = inject(GeexMessageActions);
  readonly subscriptionState = toSignal(inject(GeexSubscriptionConnection).changes);
  private readonly navigationRefresh = inject(Router).events.pipe(takeUntilDestroyed()).subscribe(event => {
    if (event instanceof NavigationEnd && event.urlAfterRedirects.split(/[?#]/)[0] === "/messaging/unread") void this.load();
  });
  readonly loading = signal(false);
  readonly unreadRefreshFailed = computed(() => geex.messaging.unreadRefreshFailed());
  // ST stores checkbox state on each row. Keep that state out of the shared inbox.
  readonly data = computed(() => geex.messaging.unreadMessages().map(message => ({ ...message })));
  readonly selection = new GeexListSelection<ReceivedMessage>(undefined, deliveryKey);
  readonly selectedIds = computed(() => this.selection.rows().map(row => row.id));
  private readonly syncSelection = effect(() => this.selection.reconcile(this.data()));
  readonly columns = computed<STColumn<ReceivedMessage>[]>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    { title: this.I18N.Messaging.columnText, index: "title", width: 300, fixed: "left" },
    { title: this.I18N.Messaging.columnType, index: "messageType", width: 148, className: "text-center" },
    { title: this.I18N.Messaging.columnSeverity, index: "severity", width: 108, className: "text-center" },
    { title: this.I18N.Messaging.columnCreatedOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.Messaging.columnActions,
      fixed: "right",
      buttons: this.actions.registered.map(action => ({
        text: this.actions.label(action),
        iif: item => this.actions.available(action, item),
        click: item => this.executeAction(action.key, item),
      })),
    },
  ]);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    try {
      await geex.messaging.loadUnreadMessages();
    } catch {
      this.message.error(this.I18N.Messaging.unreadFailed);
    } finally {
      this.loading.set(false);
    }
  }

  async executeAction(key: string, item: ReceivedMessage): Promise<void> {
    try {
      if (await this.actions.execute(key, item, geex.authentication.user()?.id)) return;
    } catch { }
    this.message.error(this.I18N.Messaging.actionFailed);
  }

  async markRead(): Promise<void> {
    const receipts = this.selection.rows().map(row => row.receipt);
    if (!receipts.length) {
      return;
    }
    const userId = geex.authentication.user()?.id;
    if (!userId) {
      return;
    }
    if (!(await this.mutation.run(() => geex.messaging.markMessagesRead(receipts, userId), ok => ok === true))) return;
    this.message.success(this.I18N.Messaging.markReadSuccess);
    this.selection.clear();
  }
}
