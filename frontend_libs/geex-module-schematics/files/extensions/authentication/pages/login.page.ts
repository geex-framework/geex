import { Component, inject, Injector, OnDestroy, OnInit, signal, Signal, ViewEncapsulation } from "@angular/core";
import { AbstractControl, FormBuilder, FormGroup, Validators } from "@angular/forms";
import { ActivatedRoute, Router } from "@angular/router";

import { OAuthErrorEvent, OAuthService } from "angular-oauth2-oidc";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzTabChangeEvent } from "ng-zorro-antd/tabs";

import { geex, GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { CaptchaProvider } from "@geexcode/geex-extensions-captcha";
import { ACLService } from "@delon/acl";
import { _HttpClient, ModalHelper, SettingsService } from "@delon/theme";
import { CookieService } from "@delon/util";
import { environment } from "@/environment";
import { authenticate } from "../graphql/operations.gql";
import type { Tenant } from "@geexcode/geex-extensions-identity";
import { SharedModule } from "@/shared/shared.module";

import { TenantSwitcherComponent } from "@/modules/multi-tenant/components/tenant-switcher/tenant-switcher.component";
import { passwordDigest } from "@geexcode/geex-angular";

@Component({
  selector: "auth-login",
  templateUrl: "./login.page.html",
  styleUrls: ["./login.page.scss"],
  standalone: true,
  imports: [SharedModule],
  encapsulation: ViewEncapsulation.None,
})
export class UserLoginComponent implements OnInit, OnDestroy {
  readonly I18N = inject(GEEX_I18N);
  geex = geex;
  readonly mutation = new GeexMutation();
  submitting = signal(false);
  oauthLoading = signal(false);
  captchaLoading = signal(false);
  captchaKey = "";
  captchaImageBase64 = "";
  isMobile = geex.ui.isMobile;
  wechatEnabled = !!environment.auth.wechatWeb?.appId;

  constructor(
    fb: FormBuilder,
    private injector: Injector,
    private router: Router,
    private route: ActivatedRoute,
    private settingsService: SettingsService,
    private aclService: ACLService,
    private modalHelper: ModalHelper,
    public http: _HttpClient,
    public msg: NzMessageService,
    private cookie: CookieService,
    private oauthService: OAuthService,
  ) {
    this.form = fb.group({
      userName: ["superAdmin", [Validators.required]],
      password: ["superAdmin", [Validators.required]],
      captcha: [null, [Validators.required]],
      remember: [true],
    });
    this.tenant$ = geex.multiTenant.current;
  }

  tenant$: Signal<Tenant>;
  get userName(): AbstractControl {
    return this.form.controls.userName;
  }
  get password(): AbstractControl {
    return this.form.controls.password;
  }
  get captcha(): AbstractControl {
    return this.form.controls.captcha;
  }
  form: FormGroup;
  error = "";
  type = 0;

  switch({ index }: NzTabChangeEvent): void {
    this.type = index!;
    if (this.wechatEnabled && this.type === 1) {
      void this.renderWechatQr();
    }
  }

  async ngOnInit(): Promise<void> {
    void this.refreshImageCaptcha();
    try {
      const queryParamMap = this.route.snapshot.queryParamMap;
      const state = queryParamMap.get("state") ?? "";
      const isWechatCallback = state === "WechatWeb" || state.startsWith("WechatWeb");

      if (queryParamMap.has("code") || queryParamMap.has("error")) {
        this.oauthLoading.set(true);
      }

      if (queryParamMap.has("code") && isWechatCallback) {
        try {
          const code = queryParamMap.get("code")!;
          const result = await geex.authenticationWechat.resolveLogin({
            loginProvider: "WechatWeb",
            code,
          });
          if (result.isLinked && result.session?.token) {
            geex.authenticationWechat.establishSession({
              token: result.session.token,
              returnUrl: this.route.snapshot.queryParamMap.get("redirect_uri") ?? "/",
            });
            return;
          }

          await this.router.navigate(["/authentication/user-login-link"], {
            queryParams: {
              userLoginLinkToken: result.userLoginLinkToken,
              displayName: result.displayName,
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
                await this.router.navigate([target]);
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

  async renderWechatQr(): Promise<void> {
    try {
      await geex.authenticationWechat.renderQr({
        webAppId: environment.auth.wechatWeb!.appId,
        redirectUri: environment.auth.wechatWeb!.redirectUri,
        containerId: "wechat_login_container",
        state: "WechatWeb",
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

  async refreshImageCaptcha(): Promise<void> {
    if (this.captchaLoading()) return;
    this.captchaLoading.set(true);
    try {
      const captcha = await geex.captcha.generateCaptcha({
        captchaProvider: CaptchaProvider.Image,
      });
      this.captchaKey = captcha?.key ?? "";
      this.captchaImageBase64 = captcha?.imageBase64
        ? `data:image/png;base64,${captcha.imageBase64}`
        : "";
      this.captcha.reset();
    } catch (e) {
      console.error(e);
      this.msg.error(this.I18N.Authentication.login.captchaLoadFailed);
    } finally {
      this.captchaLoading.set(false);
    }
  }

  async submit() {
    if (this.submitting()) return;
    this.submitting.set(true);
    this.error = "";
    Object.keys(this.form.controls).forEach(key => {
      this.form.controls[key].markAsDirty();
      this.form.controls[key].updateValueAndValidity();
    });
    if (this.form.invalid) {
      this.submitting.set(false);
      return;
    }

    try {
      const valid = await geex.captcha.validateCaptcha({
        captchaProvider: CaptchaProvider.Image,
        captchaKey: this.captchaKey,
        captchaCode: this.captcha.value,
      });
      if (!valid) {
        this.error = this.I18N.Authentication.login.captchaInvalid;
        await this.refreshImageCaptcha();
        return;
      }

      const result = await this.mutation.run(
        authenticate,
        { request: { userIdentifier: this.userName.value.trim(), password: passwordDigest(this.password.value) } },
        data => !!data.authenticate?.token,
      );
      if (!result) {
        await this.refreshImageCaptcha();
        return;
      }
      const redirect = this.route.snapshot.queryParamMap.get("redirect_uri") ?? "/";
      this.oauthService.initCodeFlow(redirect, { access_token: result.authenticate.token });
    } catch (error) {
      this.error = error;
      await this.refreshImageCaptcha();
    } finally {
      setTimeout(() => {
        this.submitting.set(false);
      }, 2000);
    }
  }

  ngOnDestroy(): void {}

  async showTenantSwitcher() {
    const modal = this.modalHelper.create(TenantSwitcherComponent, {}, TenantSwitcherComponent.formOptions);
    await modal.firstValuePromise();
  }
}
