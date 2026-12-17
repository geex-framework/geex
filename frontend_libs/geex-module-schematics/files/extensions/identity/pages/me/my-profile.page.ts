import { GeexPageHeaderComponent, GeexAuthLogout } from "@geexcode/geex-angular";
import { LoginProviderEnum } from "@/gql";
import { firstValueFrom } from "rxjs";
import { environment } from "@/environment";
import { accountSecurity, type accountSecurityResult, revokeMySession, unlinkLogin } from "@/modules/authentication/graphql/operations.gql";
import { cancelWechatLink, startWechatLink } from "@/modules/authentication/shared/wechat-link";
import { passwordDigest } from "@geexcode/geex-angular";
import { toSignal } from "@angular/core/rxjs-interop";
import { GeexSubscriptionConnection } from "@geexcode/geex-angular";
import { Component, Signal, computed, inject, signal } from "@angular/core";
import { FormGroup } from "@angular/forms";
import { SettingsService } from "@delon/theme";
import { ArrayService } from "@delon/util";
import type { STChange, STColumn } from "@delon/abc/st";
import { NzFormatEmitEvent, NzTreeNode } from "ng-zorro-antd/tree";
import { NzMessageService } from "ng-zorro-antd/message";

import { RoutedComponent, geex } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { ChangePasswordRequest } from "@/gql";
import { changePassword } from "../../graphql/user.operations.gql";
import type { User, Org } from "@geexcode/geex-extensions-identity";
import { generatePersonalAccessToken } from "../../graphql/me.operations.gql";
import { GeexMessageActions } from "@geexcode/geex-extensions-messaging";
import { FavoritesSectionComponent } from "@geexcode/geex-extensions-favorites";

type UnreadMessageBrief = {
  id: string;
  title?: string | null;
  messageType?: string | null;
  severity?: string | null;
  createdOn?: unknown;
  meta?: unknown;
};

@Component({
  selector: "app-my-profile",
  templateUrl: "./my-profile.page.html",
  standalone: true,
  styles: [":host ::ng-deep #profile-wechat-qr > svg { max-width: 100%; height: auto; }"],
  imports: [GeexPageHeaderComponent, SharedModule, FavoritesSectionComponent],
})
export class MyProfilePage extends RoutedComponent<{}> {
  override routeParamsMappings: {} = {};
  override async onRouted(params: {}): Promise<void> {
    await Promise.all([this.loadUnreadMessages(), this.loadSecurity()]);
  }
  userData$: Signal<User>;
  orgs$: Signal<Org[]>;
  validateForm!: FormGroup;
  id: string;
  pageNo = 0;
  pageSize = 10;
  isVisible = false;
  confirmPassword: string;
  data: ChangePasswordRequest = {
    originPassword: undefined,
    newPassword: undefined,
  };
  nodes$: Signal<NzTreeNode[]>;
  activatedNode$ = signal<NzTreeNode>(undefined);

  isTokenModalVisible$ = signal<boolean>(false);
  generatedToken$ = signal<string>("");
  tokenExpireDays$ = signal<number>(30);
  readonly subscriptionState = toSignal(inject(GeexSubscriptionConnection).changes);
  readonly unreadLoading = signal(false);
  readonly unreadSelectedIds = signal<string[]>([]);
  readonly messagingEnabled = computed(() => this.messaging != null);
  readonly unreadMessages = computed(() => {
    const messaging = this.messaging;
    if (!messaging) {
      return [] as UnreadMessageBrief[];
    }
    try {
      return (messaging.unreadMessages() ?? []) as UnreadMessageBrief[];
    } catch {
      return [] as UnreadMessageBrief[];
    }
  });
  readonly unreadColumns = computed<STColumn<UnreadMessageBrief>[]>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    { title: this.I18N.Messaging.columnText, index: "title", width: 240, fixed: "left", safeType: "text" },
    { title: this.I18N.Messaging.columnType, index: "messageType", width: 148, safeType: "text", className: "text-center" },
    { title: this.I18N.Messaging.columnSeverity, index: "severity", width: 106, safeType: "text", className: "text-center" },
    { title: this.I18N.Messaging.columnCreatedOn, index: "createdOn", width: 168, type: "date", className: "text-center" },
    {
      title: this.I18N.Messaging.columnActions, width: 200,
      className: "text-center",
      buttons: this.messageActions.registered.map(action => ({
        text: this.messageActions.label(action),
        iif: item => this.messageActions.available(action, item),
        click: item => this.executeMessageAction(action.key, item),
      })),
    },
  ]);

  private readonly authLogout = inject(GeexAuthLogout);
  readonly security = signal<accountSecurityResult | null>(null);
  readonly securityLoading = signal(false);
  readonly hasPat = computed(() => !!this.security()?.mySessions.some(item => item.loginProvider === LoginProviderEnum.PersonalAccessToken));
  readonly validTokenLifetime = computed(() => {
    const days = this.tokenExpireDays$();
    return Number.isInteger(days) && days >= 1 && days <= 365;
  });

  async loadSecurity(): Promise<void> {
    if (this.securityLoading()) return;
    this.securityLoading.set(true);
    try {
      const { data } = await firstValueFrom(this.apollo.query({ query: accountSecurity, fetchPolicy: "no-cache" }));
      this.security.set(data ?? null);
    } catch {
      this.security.set(null);
    } finally {
      this.securityLoading.set(false);
    }
  }

  providerLabel(provider: LoginProviderEnum): string {
    const labels = this.I18N.Authentication.security;
    switch (provider) {
      case LoginProviderEnum.Local: return labels.local;
      case LoginProviderEnum.PersonalAccessToken: return labels.personalToken;
      case LoginProviderEnum.WechatWeb: return labels.wechatWeb;
      case LoginProviderEnum.WechatMiniProgram: return labels.wechatMini;
      default: return provider;
    }
  }

  async revokeSession(session: accountSecurityResult["mySessions"][number]): Promise<void> {
    const result = await this.mutation.run(revokeMySession, { id: session.id }, data => data.revokeMySession === true);
    if (!result) return;
    this.msgSrv.success(this.I18N.Authentication.security.revoked);
    if (session.isCurrent) await this.authLogout.finishLogout();
    else await this.loadSecurity();
  }

  readonly wechatEnabled = !!environment.auth.wechatWeb?.appId;
  readonly localLogin = computed(() => this.security()?.mySessions.some(item => item.isCurrent && item.loginProvider === LoginProviderEnum.Local));
  readonly linkedWechat = computed(() => this.security()?.myLinkedLogins.filter(item =>
    item.loginProvider === LoginProviderEnum.WechatWeb || item.loginProvider === LoginProviderEnum.WechatMiniProgram) ?? []);
  readonly linkVisible = signal(false);
  readonly unlinkTarget = signal<accountSecurityResult["myLinkedLogins"][number] | null>(null);
  unlinkPassword = "";

  async renderWechatLink(): Promise<void> {
    const userId = this.userData$()?.id;
    if (!userId || !this.localLogin()) return;
    try {
      await geex.authenticationWechat.renderQr({
        containerId: "profile-wechat-qr",
        state: startWechatLink(userId),
      });
    } catch {
      this.closeWechatLink();
      this.msgSrv.error(this.I18N.Authentication.login.wechatLoadFailed);
    }
  }

  closeWechatLink(): void {
    cancelWechatLink();
    this.linkVisible.set(false);
  }

  cancelUnlink(): void {
    this.unlinkPassword = "";
    this.unlinkTarget.set(null);
  }

  async unlink(): Promise<void> {
    const item = this.unlinkTarget();
    if (!item || !this.unlinkPassword) return;
    const result = await this.mutation.run(
      unlinkLogin,
      { request: { id: item.id, password: passwordDigest(this.unlinkPassword) } },
      data => data.unlinkLogin === true,
    );
    if (!result) return;
    this.cancelUnlink();
    this.msgSrv.success(this.I18N.Authentication.security.unlinked);
    if (this.security()?.mySessions.some(session => session.isCurrent && session.loginProvider === item.loginProvider)) {
      await this.authLogout.finishLogout();
    } else {
      await this.loadSecurity();
    }
  }

  get user(): User {
    return this.settings.user;
  }
  private settings = inject(SettingsService);
  private arrService = inject(ArrayService);
  private readonly messageActions = inject(GeexMessageActions);
  private readonly notifyMessage = inject(NzMessageService);

  private get messaging():
    | {
        unreadMessages: () => UnreadMessageBrief[];
        loadUnreadMessages: () => Promise<UnreadMessageBrief[]>;
        markMessagesRead: (messageIds: string[], userId: string) => Promise<boolean>;
      }
    | undefined {
    return (geex as Record<string, unknown>)["messaging"] as
      | {
          unreadMessages: () => UnreadMessageBrief[];
          loadUnreadMessages: () => Promise<UnreadMessageBrief[]>;
          markMessagesRead: (messageIds: string[], userId: string) => Promise<boolean>;
        }
      | undefined;
  }

  constructor() {
    super();
    this.orgs$ = geex.identity.orgs;
    this.userData$ = geex.authentication.user;
    this.nodes$ = computed(() => {
      let userData = this.userData$();
      if (userData == undefined) {
        return [];
      }
      let orgs = userData.orgs.concat(userData.orgs.selectMany(x => x.allParentOrgs as any)).distinctBy(x => x.code);
      let data = orgs.map(x => ({
        code: x.code,
        name: x.name,
        expanded: x.code.lastIndexOf(".") == -1,
        pCode: x.code.substring(0, x.code.lastIndexOf(".")),
      }));

      return this.arrService.arrToTreeNode(data, {
        parentIdMapName: "pCode",
        idMapName: "code",
        titleMapName: "name",
      });
    });

    this.route.fragment.subscribe(fragment => {
      if (fragment === "unread-messages") {
        queueMicrotask(() =>
          document.getElementById("unread-messages")?.scrollIntoView({ behavior: "smooth", block: "start" }),
        );
      }
    });

    if (this.messagingEnabled()) {
      void this.loadUnreadMessages();
    }
  }

  activeNode(data: NzFormatEmitEvent): void {
    if (data.node.isSelected) {
      this.pageNo = 0;
      this.pageSize = 10;
      this.activatedNode$.set(data.node!);
    } else {
      this.activatedNode$.set(undefined);
    }
  }

  showModal() {
    this.isVisible = true;
  }

  async handleOk() {
    const { originPassword, newPassword } = this.data;
    if (!originPassword || !newPassword || newPassword !== this.confirmPassword) return;
    if (!(await this.mutation.run(
      changePassword,
      { request: { originPassword: passwordDigest(originPassword), newPassword: passwordDigest(newPassword) } },
      data => data.changePassword === true,
    ))) return;
    this.msgSrv.success(this.I18N.Identity.profile.updateSuccess);
    this.confirmPassword = undefined;
    this.data.originPassword = undefined;
    this.data.newPassword = undefined;

    this.isVisible = false;
    await this.authLogout.finishLogout();
  }

  handleCancel(): void {
    this.confirmPassword = undefined;
    this.data.originPassword = undefined;
    this.data.newPassword = undefined;
    this.isVisible = false;
  }

  showTokenModal() {
    this.isTokenModalVisible$.set(true);
    this.generatedToken$.set("");
  }

  async handleGenerateToken() {
    if (!this.validTokenLifetime()) return;
    const result = await this.mutation.run(
      generatePersonalAccessToken,
      { req: { expireInSeconds: this.tokenExpireDays$() * 24 * 60 * 60 } },
      data => !!data.generatePersonalAccessToken?.token,
    );
    if (!result) return;
    this.generatedToken$.set(result.generatePersonalAccessToken.token);
    this.msgSrv.success(this.I18N.Identity.profile.tokenGenerateSuccess);
    await this.loadSecurity();
  }

  handleTokenModalCancel(): void {
    this.isTokenModalVisible$.set(false);
    this.generatedToken$.set("");
    this.tokenExpireDays$.set(30);
  }

  copyToken() {
    const token = this.generatedToken$();
    if (token) {
      navigator.clipboard.writeText(token);
      this.msgSrv.success(this.I18N.Identity.profile.tokenCopied);
    }
  }

  async loadUnreadMessages(): Promise<void> {
    const messaging = this.messaging;
    if (!messaging) {
      return;
    }
    this.unreadLoading.set(true);
    try {
      await messaging.loadUnreadMessages();
    } finally {
      this.unreadLoading.set(false);
    }
  }

  onUnreadTableChange(change: STChange): void {
    if (change.type === "checkbox") {
      this.unreadSelectedIds.set((change.checkbox ?? []).map(item => item.id));
    }
  }

  async markUnreadRead(): Promise<void> {
    const messaging = this.messaging;
    const ids = this.unreadSelectedIds();
    const userId = geex.authentication.user()?.id;
    if (!messaging || !ids.length || !userId) {
      return;
    }
    if (!(await this.mutation.run(() => messaging.markMessagesRead(ids, userId), ok => ok === true))) return;
    this.notifyMessage.success(this.I18N.Messaging.markReadSuccess);
    this.unreadSelectedIds.set([]);
  }

  async executeMessageAction(key: string, item: UnreadMessageBrief): Promise<void> {
    try {
      if (await this.messageActions.execute(key, item, geex.authentication.user()?.id)) return;
    } catch { }
    this.notifyMessage.error(this.I18N.Messaging.actionFailed);
  }
}
