import { Component, inject, OnInit, signal, ViewEncapsulation } from "@angular/core";
import { FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute, Router } from "@angular/router";
import { ModalHelper } from "@delon/theme";
import { geex, GEEX_I18N, GEEX_PROFILE_PATH, GeexMutation, passwordDigest } from "@geexcode/geex-angular";
import { GeexOAuthStorage } from "@geexcode/geex-extensions-authentication";
import { PasswordLoginCaptcha } from "@geexcode/geex-extensions-captcha";
import { OAuthErrorEvent, OAuthService } from "angular-oauth2-oidc";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzTabChangeEvent } from "ng-zorro-antd/tabs";
import { startWith } from "rxjs";

import { environment } from "@/environment";
import { SharedModule } from "@/shared/shared.module";
import { TenantSwitcherComponent } from "@/modules/multi-tenant/components/tenant-switcher/tenant-switcher.component";
import { authenticate, prepareWechatLink } from "../graphql/operations.gql";
import { consumeWechatLink, consumeWechatLogin, startWechatLogin, wechatLinkPrefix } from "../shared/wechat-link";

@Component({
  selector: "auth-login",
  templateUrl: "./login.page.html",
  styleUrls: ["./login.page.scss"],
  standalone: true,
  imports: [SharedModule],
  encapsulation: ViewEncapsulation.None,
})
export class UserLoginComponent implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly geex = geex;
  readonly mutation = new GeexMutation();
  readonly submitting = signal(false);
  readonly oauthLoading = signal(false);
  readonly isMobile = geex.ui.isMobile;
  readonly tenant$ = geex.multiTenant.current;
  readonly msg = inject(NzMessageService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly modalHelper = inject(ModalHelper);
  private readonly profilePath = inject(GEEX_PROFILE_PATH);
  private readonly oauthService = inject(OAuthService);
  private readonly oauthStorage = inject(GeexOAuthStorage);
  error = "";

  readonly form = inject(FormBuilder).nonNullable.group({
    userName: ["superAdmin", Validators.required],
    password: ["superAdmin", Validators.required],
    captcha: ["", Validators.required],
    remember: [true],
  });
  readonly imageCaptcha = new PasswordLoginCaptcha(
    this.form.controls.userName.valueChanges.pipe(startWith(this.form.controls.userName.value)),
    () => this.form.controls.captcha.reset(),
  );

  readonly wechatEnabled = !!environment.auth.wechatWeb?.appId;

  switch({ index }: NzTabChangeEvent): void {
    if (this.wechatEnabled && index === 1) void this.renderWechatQr();
  }

  async ngOnInit(): Promise<void> {
    try {
      const queryParamMap = this.route.snapshot.queryParamMap;
      const state = queryParamMap.get("state") ?? "";
      const isWechatCallback = state.startsWith("WechatWeb");

      if (queryParamMap.has("code") || queryParamMap.has("error")) {
        this.oauthLoading.set(true);
      }

      if (state.startsWith(wechatLinkPrefix)) {
        try {
          const userId = geex.authentication.user()?.id;
          const code = queryParamMap.get("code");
          if (!consumeWechatLink(userId ?? "", state) || !userId || !code) {
            this.msg.error(this.I18N.Authentication.security.linkExpired);
            return;
          }
          const prepared = await this.mutation.run(prepareWechatLink, { code }, data => !!data.resolveLogin.userLoginLinkToken);
          const ticket = prepared?.resolveLogin.userLoginLinkToken;
          if (!ticket) return;
          const linked = await this.mutation.run(() => geex.authenticationWechat.linkLogin(ticket), session => session.userId === userId);
          if (linked) this.msg.success(this.I18N.Authentication.security.linked);
        } finally {
          this.oauthLoading.set(false);
          await this.router.navigateByUrl(this.profilePath, { replaceUrl: true });
        }
        return;
      }

      if (queryParamMap.has("code") && isWechatCallback) {
        try {
          const code = queryParamMap.get("code");
          const returnUrl = consumeWechatLogin(state);
          if (!code || !returnUrl) {
            this.msg.error(this.I18N.Authentication.login.sessionNotEstablished);
            return;
          }
          const result = await geex.authenticationWechat.resolveLogin({
            loginProvider: "WechatWeb",
            code,
          });
          if (result.isLinked && result.session?.token) {
            geex.authenticationWechat.establishSession({
              token: result.session.token,
              returnUrl,
            });
            return;
          }

          await this.router.navigate(["/authentication/user-login-link"], {
            queryParams: {
              userLoginLinkToken: result.userLoginLinkToken,
              displayName: result.displayName,
              returnUrl,
            },
          });
          return;
        } finally {
          this.oauthLoading.set(false);
        }
      }

      if (!isWechatCallback) {
        try {
          let user: unknown;
          try {
            user = geex.authentication.user();
          } catch {
            user = undefined;
          }
          const hasToken = this.oauthService.hasValidAccessToken();
          if (hasToken && user) {
            this.oauthLoading.set(true);
            const oauthState = this.oauthService.state;
            if (oauthState) {
              const target = decodeURIComponent(oauthState);
              if (target.startsWith("http")) {
                location.href = target;
              } else {
                await this.router.navigateByUrl(target, { replaceUrl: true });
              }
              return;
            }
            await this.router.navigate(["/"]);
            return;
          }
          if (hasToken && !user) {
            this.oauthService.logOut(true);
            this.msg.error(this.I18N.Authentication.login.sessionNotEstablished);
            return;
          }
          if (queryParamMap.has("code")) {
            this.msg.error(this.I18N.Authentication.login.sessionNotEstablished);
            return;
          }
        } finally {
          this.oauthLoading.set(false);
        }
      }

      if (queryParamMap.has("error")) {
        const error = queryParamMap.get("error");
        if (error) {
          const description = decodeURIComponent(queryParamMap.get("error_description") ?? error);
          this.msg.error(description);
          await this.router.navigate([], {
            relativeTo: this.route,
            queryParams: {},
            replaceUrl: true,
          });
        }
        this.oauthLoading.set(false);
      }
    } catch (err) {
      console.error("OAuth 回调处理失败", err);
      this.oauthLoading.set(false);

      if (err instanceof OAuthErrorEvent) {
        const error = err.params["error"];
        if (error) {
          const description = decodeURIComponent(err.params["error_description"] ?? error);
          this.msg.error(description);
          await this.router.navigate([], {
            relativeTo: this.route,
            queryParams: {},
            replaceUrl: true,
          });
        }
      } else {
        this.msg.error((err as any)?.message ?? this.I18N.Authentication.login.loginFailed);
      }
    }
  }

  private get returnUrl(): string {
    return this.route.snapshot.queryParamMap.get("redirect_uri") || "/";
  }

  async renderWechatQr(): Promise<void> {
    try {
      await geex.authenticationWechat.renderQr({
        webAppId: environment.auth.wechatWeb!.appId,
        redirectUri: environment.auth.wechatWeb!.redirectUri,
        containerId: "wechat_login_container",
        state: startWechatLogin(this.returnUrl),
      });
      this.normalizeWechatQrSvg();
    } catch (e) {
      console.error(e);
      this.msg.error(this.I18N.Authentication.login.wechatLoadFailed);
    }
  }

  private normalizeWechatQrSvg(): void {
    const svg = document.querySelector<SVGSVGElement>("#wechat_login_container > svg");
    if (!svg) {
      return;
    }
    const width = Number.parseFloat(svg.getAttribute("width") ?? "");
    const height = Number.parseFloat(svg.getAttribute("height") ?? "");
    if (!svg.getAttribute("viewBox") && width > 0 && height > 0) {
      svg.setAttribute("viewBox", `0 0 ${width} ${height}`);
    }
    svg.removeAttribute("width");
    svg.removeAttribute("height");
    svg.setAttribute("preserveAspectRatio", "xMidYMid meet");
  }

  async submit(): Promise<void> {
    const captchaKey = this.imageCaptcha.key();
    if (this.submitting() || this.form.invalid || !captchaKey) return;
    this.submitting.set(true);
    this.error = "";
    try {
      const { userName, password, captcha, remember } = this.form.getRawValue();
      const result = await this.mutation.run(
        authenticate,
        { request: { userIdentifier: userName.trim(), password: passwordDigest(password), captchaKey, captchaCode: captcha } },
        data => !!data.authenticate?.token,
      );
      if (!result) {
        this.imageCaptcha.reload();
        return;
      }
      this.oauthService.initCodeFlow(this.returnUrl, this.oauthStorage.loginParameters(remember, result.authenticate.token));
    } finally {
      this.submitting.set(false);
    }
  }

  async showTenantSwitcher() {
    const modal = this.modalHelper.create(TenantSwitcherComponent, {}, TenantSwitcherComponent.formOptions);
    await modal.firstValuePromise();
  }
}
