import "@angular/compiler";
import "@delon/theme/default.min.css";
import { provideHttpClient, withInterceptorsFromDi } from "@angular/common/http";
import { Component, inject, provideZonelessChangeDetection } from "@angular/core";
import { bootstrapApplication } from "@angular/platform-browser";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter, RouterLink, RouterOutlet, withRouterConfig } from "@angular/router";
import { provideAlain } from "@delon/theme";
import {
  ArrowLeftOutline, AuditOutline, CopyOutline, DeleteOutline, DownloadOutline, EyeOutline,
  FileOutline, FileTextOutline, FolderOpenOutline, FolderOutline, LoadingOutline, LockOutline,
  LoginOutline, PaperClipOutline, ReloadOutline, SearchOutline, ShareAltOutline, StarFill,
  StarOutline, UploadOutline, UserOutline,
} from "@ant-design/icons-angular/icons";
import { NzButtonModule } from "ng-zorro-antd/button";
import {
  Geex, GeexAuthLogout, GeexStartupService, provideGeexApollo, provideGeexCommon, provideGeexHttp,
  provideGeexDelonBase, provideGeexI18n, provideGeexMenus, provideGeexStartup,
} from "@geexcode/geex-angular";
import { provideGeexApprovalFlows } from "@geexcode/geex-extensions-approval-flows";
import { provideGeexAuthentication } from "@geexcode/geex-extensions-authentication";
import { AuthorizeGuard, provideGeexAuthorization } from "@geexcode/geex-extensions-authorization";
import { provideGeexBlobStorage } from "@geexcode/geex-extensions-blob-storage";
import { provideGeexCaptcha } from "@geexcode/geex-extensions-captcha";
import { provideGeexIdentity } from "@geexcode/geex-extensions-identity";
import { provideGeexMessageActions, provideGeexMessaging } from "@geexcode/geex-extensions-messaging";
import { provideGeexMultiTenant } from "@geexcode/geex-extensions-multi-tenant";
import { approvalFlowsRoutes } from "@/modules/approval-flows/approval-flows.routes";
import { menuContribution as approvals } from "@/modules/approval-flows/approval-flows.menu";
import { messageActions } from "@/modules/approval-flows/message-actions";
import { UserLoginComponent } from "@/modules/authentication/pages/login.page";
import { TenantRecoveryPage } from "@/modules/authentication/pages/tenant-recovery.page";
import { meMenuContribution } from "@/modules/identity/identity.menu";
import { meRoutes } from "@/modules/identity/pages/me/me.routes";
import { messagingRoutes } from "@/modules/messaging/messaging.routes";
import { menuContribution } from "@/modules/messaging/messaging.menu";
import ApprovalFlows from "@/modules/approval-flows/i18n/zh-CN";
import Authentication from "@/modules/authentication/i18n/zh-CN";
import BlobStorage from "@/modules/blob-storage/i18n/zh-CN";
import Favorites from "@/modules/favorites/i18n/zh-CN";
import Identity from "@/modules/identity/i18n/zh-CN";
import Messaging from "@/modules/messaging/i18n/zh-CN";
import MultiTenant from "@/modules/multi-tenant/i18n/zh-CN";

@Component({
  selector: "test-app",
  imports: [RouterLink, RouterOutlet, NzButtonModule],
  template: `
    @if (!startup.tenantRecovery && geex.authentication.user(); as user) {
      <nav>
        <strong>{{ user.username }}</strong>
        <a routerLink="/messaging/unread">未读消息 ({{ geex.messaging.unreadMessages().length }})</a>
        <a routerLink="/messaging/admin">消息管理</a>
        <a routerLink="/approval-flows/inbox">审批事项</a>
        <a routerLink="/identity/me">个人中心</a>
        <button nz-button (click)="session.logout()">退出登录</button>
      </nav>
    }
    <main><router-outlet /></main>
  `,
})
class App {
  readonly startup = inject(GeexStartupService);
  readonly geex = inject(Geex);
  readonly session = inject(GeexAuthLogout);
}

const origin = location.origin;
const login = origin + "/authentication/login";
await bootstrapApplication(App, {
  providers: [
    provideZonelessChangeDetection(), provideNoopAnimations(), provideHttpClient(withInterceptorsFromDi()),
    provideRouter([
      { path: "**", canMatch: [() => !!inject(GeexStartupService).tenantRecovery], component: TenantRecoveryPage },
      { path: "authentication/login", component: UserLoginComponent },
      { path: "identity/me", canActivate: [AuthorizeGuard], children: meRoutes },
      { path: "messaging", canActivate: [AuthorizeGuard], children: messagingRoutes },
      { path: "approval-flows", canActivate: [AuthorizeGuard], children: approvalFlowsRoutes },
      { path: "", redirectTo: "/messaging/unread", pathMatch: "full" },
    ], withRouterConfig({ onSameUrlNavigation: "reload" })),
    provideAlain({
      config: { st: { page: { front: false, showSize: true } } },
      icons: [
        ArrowLeftOutline, AuditOutline, CopyOutline, DeleteOutline, DownloadOutline, EyeOutline,
        FileOutline, FileTextOutline, FolderOpenOutline, FolderOutline, LoadingOutline, LockOutline,
        LoginOutline, PaperClipOutline, ReloadOutline, SearchOutline, ShareAltOutline, StarFill,
        StarOutline, UploadOutline, UserOutline,
      ],
    }),
    provideGeexDelonBase({ appPermission: {} }),
    provideGeexI18n({
      "zh-cn": {
        ApprovalFlows, Authentication, BlobStorage, Favorites, Identity, Messaging, MultiTenant,
        Common: {
          menu: { profile: "个人中心" },
          action: { confirm: "确认", cancel: "取消", create: "新建", edit: "编辑", delete: "删除", refresh: "刷新" },
          filter: { all: "全部" }, message: { operationSuccess: "操作成功" },
        },
      },
    }),
    provideGeexMenus([...menuContribution, ...approvals, ...meMenuContribution]),
    provideGeexHttp({ apiBaseUrl: origin }), provideGeexApollo({ baseUrl: origin }),
    provideGeexCommon(), provideGeexMultiTenant(), provideGeexAuthentication(),
    provideGeexIdentity(), provideGeexAuthorization(), provideGeexCaptcha(), provideGeexMessaging(),
    provideGeexBlobStorage(), provideGeexApprovalFlows(), provideGeexMessageActions(messageActions),
    provideGeexStartup({ oauth: { getConfig: () => ({
      issuer: origin + "/", clientId: "geex_browser", responseType: "code",
      redirectUri: login, postLogoutRedirectUri: login, scope: "openid profile offline_access",
    }) } }),
  ],
});
