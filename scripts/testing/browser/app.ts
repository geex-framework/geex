import "@angular/compiler";
import "@delon/theme/default.min.css";
import { provideHttpClient, withInterceptorsFromDi } from "@angular/common/http";
import { Component, inject, provideZonelessChangeDetection } from "@angular/core";
import { bootstrapApplication } from "@angular/platform-browser";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter, RouterLink, RouterOutlet, withRouterConfig } from "@angular/router";
import { provideAlain } from "@delon/theme";
import {
  ArrowLeftOutline, AuditOutline, ClockCircleOutline, CopyOutline, DeleteOutline, DownloadOutline, EyeOutline,
  EditOutline, FileOutline, FileTextOutline, FolderOpenOutline, FolderOutline, LoadingOutline, LockOutline, PlusOutline,
  LoginOutline, PaperClipOutline, QuestionCircleOutline, ReloadOutline, SearchOutline, ShareAltOutline, StarFill,
  LinkOutline, MailOutline, MessageOutline, MobileOutline, SafetyCertificateOutline, SafetyOutline, SaveOutline, StarOutline, UploadOutline, UserAddOutline, UserOutline,
} from "@ant-design/icons-angular/icons";
import { NzButtonModule } from "ng-zorro-antd/button";
import {
  Geex, GeexAuthLogout, GeexI18nService, GeexStartupService, provideGeexApollo, provideGeexCommon, provideGeexHttp,
  geexExceptionRoutes, provideGeexDelonBase, provideGeexI18n, provideGeexMenus, provideGeexStartup,
} from "@geexcode/geex-angular";
import { provideGeexApprovalFlows } from "@geexcode/geex-extensions-approval-flows";
import { provideGeexAuthentication } from "@geexcode/geex-extensions-authentication";
import { provideGeexAuthenticationWechat } from "@geexcode/geex-extensions-authentication-wechat";
import { AuthorizeGuard, provideGeexAuthorization } from "@geexcode/geex-extensions-authorization";
import { provideGeexBackups } from "@geexcode/geex-extensions-backups";
import { provideGeexBlobStorage } from "@geexcode/geex-extensions-blob-storage";
import { provideGeexCaptcha } from "@geexcode/geex-extensions-captcha";
import { provideGeexIdentity } from "@geexcode/geex-extensions-identity";
import { provideGeexMessageActions, provideGeexMessaging } from "@geexcode/geex-extensions-messaging";
import { provideGeexMultiTenant } from "@geexcode/geex-extensions-multi-tenant";
import { provideGeexPayments } from "@geexcode/geex-extensions-payments";
import { AppPermission } from "@/gql";
import { approvalFlowsRoutes } from "@/modules/approval-flows/approval-flows.routes";
import { menuContribution as approvals } from "@/modules/approval-flows/approval-flows.menu";
import { messageActions } from "@/modules/approval-flows/message-actions";
import { UserLoginComponent } from "@/modules/authentication/pages/login.page";
import { UserRegisterComponent } from "@/modules/authentication/pages/register.page";
import { ForgotPasswordPage } from "@/modules/authentication/pages/forgot-password.page";
import { UserLoginLinkPage } from "@/modules/authentication/pages/user-login-link.page";
import { TenantRecoveryPage } from "@/modules/authentication/pages/tenant-recovery.page";
import { backupsRoutes } from "@/modules/backups/backups.routes";
import { menuContribution as backups } from "@/modules/backups/backups.menu";
import { messageActions as backupActions } from "@/modules/backups/message-actions";
import { meMenuContribution, menuContribution as identity } from "@/modules/identity/identity.menu";
import { identityRoutes } from "@/modules/identity/identity.routes";
import { messagingRoutes } from "@/modules/messaging/messaging.routes";
import { menuContribution } from "@/modules/messaging/messaging.menu";
import { multiTenantRoutes } from "@/modules/multi-tenant/multi-tenant.routes";
import { menuContribution as multiTenant } from "@/modules/multi-tenant/multi-tenant.menu";
import { paymentsRoutes } from "@/modules/payments/payments.routes";
import { menuContribution as payments } from "@/modules/payments/payments.menu";
import ApprovalFlows from "@/modules/approval-flows/i18n/zh-CN";
import Authentication from "@/modules/authentication/i18n/zh-CN";
import Backups from "@/modules/backups/i18n/zh-CN";
import BlobStorage from "@/modules/blob-storage/i18n/zh-CN";
import Favorites from "@/modules/favorites/i18n/zh-CN";
import Identity from "@/modules/identity/i18n/zh-CN";
import Messaging from "@/modules/messaging/i18n/zh-CN";
import MultiTenant from "@/modules/multi-tenant/i18n/zh-CN";
import MultiTenantEnglish from "@/modules/multi-tenant/i18n/en-US";
import Payments from "@/modules/payments/i18n/zh-CN";

@Component({
  selector: "test-app",
  imports: [RouterOutlet],
  template: "<router-outlet />",
})
class App {}

// Public pages (including the one reached after a revoked session) have no authenticated profile.
@Component({
  imports: [RouterLink, RouterOutlet, NzButtonModule],
  template: `
    @if (geex.authentication.user(); as user) {
      <nav>
        <strong>{{ user.username }}</strong>
        <a routerLink="/messaging/unread">未读消息 ({{ geex.messaging.unreadMessages().length }})</a>
        <a routerLink="/messaging/admin">消息管理</a>
        <a routerLink="/approval-flows/inbox">审批事项</a>
        <a routerLink="/identity/me">个人中心</a>
        <button nz-button (click)="language.use('en-us')">English</button>
        <button nz-button (click)="language.use('zh-cn')">简体中文</button>
        <button nz-button (click)="session.logout()">退出登录</button>
      </nav>
    }
    <main><router-outlet /></main>
  `,
})
class SignedInLayout {
  readonly geex = inject(Geex);
  readonly session = inject(GeexAuthLogout);
  readonly language = inject(GeexI18nService);
}

const origin = location.origin;
const login = origin + "/authentication/login";
await bootstrapApplication(App, {
  providers: [
    provideZonelessChangeDetection(), provideNoopAnimations(), provideHttpClient(withInterceptorsFromDi()),
    provideRouter([
      { path: "**", canMatch: [() => !!inject(GeexStartupService).tenantRecovery], component: TenantRecoveryPage },
      { path: "authentication/login", component: UserLoginComponent },
      { path: "authentication/register", component: UserRegisterComponent },
      { path: "exception", children: geexExceptionRoutes },
      { path: "authentication/forgot-password", component: ForgotPasswordPage },
      { path: "authentication/user-login-link", component: UserLoginLinkPage },
      { path: "identity", component: SignedInLayout, canActivate: [AuthorizeGuard], children: identityRoutes },
      { path: "messaging", component: SignedInLayout, canActivate: [AuthorizeGuard], children: messagingRoutes },
      { path: "approval-flows", component: SignedInLayout, canActivate: [AuthorizeGuard], children: approvalFlowsRoutes },
      { path: "backups", component: SignedInLayout, canActivate: [AuthorizeGuard], children: backupsRoutes },
      { path: "multi-tenant", component: SignedInLayout, canActivate: [AuthorizeGuard], children: multiTenantRoutes },
      { path: "payments", component: SignedInLayout, canActivate: [AuthorizeGuard], children: paymentsRoutes },
      { path: "", redirectTo: "/messaging/unread", pathMatch: "full" },
      { path: "**", redirectTo: "/exception/404" },
    ], withRouterConfig({ onSameUrlNavigation: "reload" })),
    provideAlain({
      config: { st: { page: { front: false, showSize: true } } },
      icons: [
        ArrowLeftOutline, AuditOutline, ClockCircleOutline, CopyOutline, DeleteOutline, DownloadOutline, EyeOutline,
        EditOutline, FileOutline, FileTextOutline, FolderOpenOutline, FolderOutline, LoadingOutline, LockOutline, PlusOutline,
        LoginOutline, PaperClipOutline, QuestionCircleOutline, ReloadOutline, SearchOutline, ShareAltOutline, StarFill,
        LinkOutline, MailOutline, MessageOutline, MobileOutline, SafetyCertificateOutline, SafetyOutline, SaveOutline, StarOutline, UploadOutline, UserAddOutline, UserOutline,
      ],
    }),
    provideGeexDelonBase({ appPermission: AppPermission }),
    provideGeexI18n({
      "en-us": {
        MultiTenant: MultiTenantEnglish,
        Common: {
          menu: { multiTenant: "Tenants" }, list: { name: "Name", actions: "Actions" },
          action: { new: "New", edit: "Edit", enable: "Enable", disable: "Disable", refresh: "Refresh" },
        },
      },
      "zh-cn": {
        ApprovalFlows, Authentication, Backups, BlobStorage, Favorites, Identity, Messaging, MultiTenant, Payments,
        permissions: { identity: "身份管理", identity_query_users: "查询用户" },
        Common: {
          menu: { profile: "个人中心", identity: "用户身份管理", identityUser: "用户管理", identityRole: "角色管理", identityOrg: "组织架构", multiTenant: "租户配置" },
          list: { name: "名称", actions: "操作" }, yesNo: { yes: "是", no: "否" },
          action: { confirm: "确认", cancel: "取消", create: "新建", new: "新建", enable: "启用", disable: "停用", edit: "编辑", delete: "删除", refresh: "刷新" },
          transfer: { notOwned: "未分配", owned: "已分配", itemUnit: "项", itemsUnit: "项" },
          filter: { all: "全部" }, message: { operationSuccess: "操作成功" },
        },
      },
    }),
    provideGeexMenus([...menuContribution, ...approvals, ...meMenuContribution, ...identity, ...multiTenant, ...backups, ...payments]),
    provideGeexHttp({ apiBaseUrl: origin }), provideGeexApollo({ baseUrl: origin }),
    provideGeexCommon(), provideGeexMultiTenant(), provideGeexAuthentication(),
    provideGeexAuthenticationWechat({ webAppId: "test-wechat", redirectUri: login }),
    provideGeexIdentity(), provideGeexAuthorization(), provideGeexCaptcha(), provideGeexMessaging(),
    provideGeexBlobStorage(), provideGeexBackups(), provideGeexPayments(), provideGeexApprovalFlows(),
    provideGeexMessageActions([...messageActions, ...backupActions]),
    provideGeexStartup({ oauth: { getConfig: () => ({
      issuer: origin + "/", clientId: "geex_browser", responseType: "code",
      redirectUri: login, postLogoutRedirectUri: login, scope: "openid profile offline_access",
    }) } }),
  ],
});
