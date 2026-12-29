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
import { ArrayService } from "@delon/util";
import type { STChange, STColumn } from "@delon/abc/st";
import { NzFormatEmitEvent, NzTreeNode } from "ng-zorro-antd/tree";
import { NzMessageService } from "ng-zorro-antd/message";

import { RoutedComponent, geex } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { ChangePasswordRequest } from "@/gql";
import { changePassword } from "../../graphql/user.operations.gql";
import { type User, withOrgParents } from "@geexcode/geex-extensions-identity";
import { generatePersonalAccessToken } from "../../graphql/me.operations.gql";
import { deliveryKey, GeexMessageActions, type ReceivedMessage, type MessagingModule } from "@geexcode/geex-extensions-messaging";
import { FavoritesSectionComponent } from "@geexcode/geex-extensions-favorites";

@Component({
  selector: "app-my-profile",
  templateUrl: "./my-profile.page.html",
  standalone: true,
  styles: [":host ::ng-deep #profile-wechat-qr > svg { max-width: 100%; height: auto; }"],
  imports: [GeexPageHeaderComponent, SharedModule, FavoritesSectionComponent],
})
export class MyProfilePage extends RoutedComponent<Record<never, never>> {
  override routeParamsMappings = {};
  override async onRouted(): Promise<void> {
    await Promise.all([this.loadUnreadMessages(), this.loadSecurity()]);
  }
  readonly userData$: Signal<User | null> = geex.authentication.user;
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
  readonly unreadRefreshFailed = computed(() => this.messaging?.unreadRefreshFailed() ?? false);
  private readonly checkedDeliveries = signal<string[]>([]);
  readonly unreadSelected = computed(() => {
    const keys = new Set(this.checkedDeliveries());
    return this.unreadMessages().filter(row => keys.has(deliveryKey(row)));
  });
  readonly messagingEnabled = computed(() => this.messaging != null);
  readonly unreadMessages = computed(() => this.messaging?.unreadMessages().map(message => ({ ...message })) ?? []);
  readonly unreadColumns = computed<STColumn<ReceivedMessage>[]>(() => [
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
    if (this.mutation.pending()) return;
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

  private arrService = inject(ArrayService);
  private readonly messageActions = inject(GeexMessageActions);
  private readonly notifyMessage = inject(NzMessageService);

  private get messaging(): MessagingModule | undefined {
    return geex.messaging;
  }

  constructor() {
    super();
    this.nodes$ = computed(() => {
      const userData = this.userData$();
      if (userData == undefined) {
        return [];
      }
      const orgs = userData.orgs.flatMap(org => [org, ...org.allParentOrgs]).distinctBy(org => org.code);
      const data = withOrgParents(orgs).map(({ org, parent }) => ({
        code: org.code,
        name: org.name,
        expanded: !parent,
        pCode: parent?.code,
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
    if (this.mutation.pending()) return;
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
    if (this.mutation.pending()) return;
    this.isTokenModalVisible$.set(false);
    this.generatedToken$.set("");
    this.tokenExpireDays$.set(30);
  }

  async copyToken(): Promise<void> {
    const token = this.generatedToken$();
    if (!token) return;
    try {
      await navigator.clipboard.writeText(token);
      this.msgSrv.success(this.I18N.Identity.profile.tokenCopied);
    } catch {
      this.msgSrv.error(this.I18N.Identity.profile.tokenCopyFailed);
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
    } catch {
      this.notifyMessage.error(this.I18N.Messaging.unreadFailed);
    } finally {
      this.unreadLoading.set(false);
    }
  }

  onUnreadTableChange(change: STChange): void {
    if (change.type === "checkbox") {
      this.checkedDeliveries.set((change.checkbox ?? []).map(item => deliveryKey(item)));
    }
  }

  async markUnreadRead(): Promise<void> {
    const messaging = this.messaging;
    const receipts = this.unreadSelected().map(row => row.receipt);
    const userId = geex.authentication.user()?.id;
    if (!messaging || !receipts.length || !userId) {
      return;
    }
    if (!await messaging.acknowledge(this.mutation, receipts, userId, () => this.checkedDeliveries.set([]))) return;
    this.notifyMessage.success(this.I18N.Messaging.markReadSuccess);
  }

  async executeMessageAction(key: string, item: ReceivedMessage): Promise<void> {
    try {
      if (await this.messageActions.execute(key, item, geex.authentication.user()?.id, this.mutation)) return;
    } catch {
      // Both rejections and an unavailable action use the same failure message below.
    }
    this.notifyMessage.error(this.I18N.Messaging.actionFailed);
  }
}
