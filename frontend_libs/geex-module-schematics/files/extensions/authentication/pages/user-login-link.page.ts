import { Component, inject, OnInit, signal, ViewEncapsulation } from "@angular/core";
import { FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute, Router } from "@angular/router";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzTabChangeEvent } from "ng-zorro-antd/tabs";
import { CaptchaPurpose, PasswordLoginCaptcha, SmsCaptcha } from "@geexcode/geex-extensions-captcha";
import { geex, GEEX_I18N, rison, GeexMutation, passwordDigest } from "@geexcode/geex-angular";
import { ModalHelper } from "@delon/theme";
import { SharedModule } from "@/shared/shared.module";
import { TenantSwitcherComponent } from "@/modules/multi-tenant/components/tenant-switcher/tenant-switcher.component";
import { authenticate } from "../graphql/operations.gql";

@Component({
  selector: "auth-user-login-link",
  templateUrl: "./user-login-link.page.html",
  styleUrls: ["./user-login-link.page.scss"],
  standalone: true,
  imports: [SharedModule],
  encapsulation: ViewEncapsulation.None,
})
export class UserLoginLinkPage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  geex = geex;
  readonly tenant$ = geex.multiTenant.current;
  userLoginLinkToken = "";
  displayName = "";
  private returnUrl = "/";
  readonly mutation = new GeexMutation();
  submitting = signal(false);
  error = "";
  type = 0;
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly msg = inject(NzMessageService);
  private readonly modalHelper = inject(ModalHelper);
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly linkForm = this.fb.group({
    userName: ["", [Validators.required]],
    password: ["", [Validators.required]],
    captcha: ["", Validators.required],
  });
  readonly registerForm = this.fb.group({
    userName: ["", [Validators.required]],
    password: ["", [Validators.required, Validators.minLength(6)]],
    email: ["", Validators.email],
    phoneNumber: ["", Validators.pattern(SmsCaptcha.phonePattern)],
    captcha: [""],
  });
  readonly imageCaptcha = new PasswordLoginCaptcha(
    this.linkForm.controls.userName.valueChanges,
    () => this.linkForm.controls.captcha.reset(),
  );
  readonly sms = new SmsCaptcha(
    CaptchaPurpose.RegisterAndLinkLogin,
    this.registerForm.controls.phoneNumber.valueChanges,
    () => this.registerForm.controls.captcha.reset(),
  );

  ngOnInit(): void {
    this.userLoginLinkToken = rison.decode_query_param(
      this.route.snapshot.queryParamMap.get("userLoginLinkToken"),
    );
    this.displayName = rison.decode_query_param(this.route.snapshot.queryParamMap.get("displayName"));
    this.returnUrl = rison.decode_query_param(this.route.snapshot.queryParamMap.get("returnUrl")) || "/";
    if (!this.userLoginLinkToken) {
      this.msg.error(this.I18N.Authentication.linkAccount.missingToken);
      void this.router.navigate(["/authentication/login"]);
    }
  }

  switch({ index }: NzTabChangeEvent): void {
    this.type = index!;
    this.error = "";
  }

  async showTenantSwitcher() {
    const modal = this.modalHelper.create(TenantSwitcherComponent, {}, TenantSwitcherComponent.formOptions);
    await modal.firstValuePromise();
  }

  async linkExisting(): Promise<void> {
    const captchaKey = this.imageCaptcha.key();
    if (this.submitting() || !captchaKey) return;
    if (this.linkForm.invalid) {
      Object.values(this.linkForm.controls).forEach(c => {
        c.markAsDirty();
        c.updateValueAndValidity({ onlySelf: true, emitEvent: false });
      });
      return;
    }
    this.submitting.set(true);
    this.error = "";
    try {
      const authRes = await this.mutation.run(
        authenticate,
        {
          request: {
            userIdentifier: this.linkForm.value.userName.trim(),
            password: passwordDigest(this.linkForm.value.password),
            captchaKey, captchaCode: this.linkForm.value.captcha,
          },
        },
        data => !!data.authenticate?.token,
      );
      const localToken = authRes?.authenticate?.token;
      this.imageCaptcha.reload();
      if (!localToken) {
        this.error = this.I18N.Authentication.linkAccount.localLoginFailed;
        return;
      }

      const session = await geex.authenticationWechat.linkLogin(this.userLoginLinkToken, {
        headers: {
          Authorization: `Local ${localToken}`,
        },
      });
      if (!session?.token) {
        this.error = this.I18N.Authentication.linkAccount.linkFailed;
        return;
      }
      geex.authenticationWechat.establishSession({ token: session.token, returnUrl: this.returnUrl });
    } catch (e: any) {
      this.error = e?.message ?? String(e);
    } finally {
      this.submitting.set(false);
    }
  }

  async getCaptcha(): Promise<void> {
    const phone = this.registerForm.controls.phoneNumber;
    if (phone.invalid) {
      this.msg.warning(this.I18N.Authentication.register.validation.phoneInvalid);
      return;
    }
    if (!this.submitting()) await this.sms.request(phone.value);
  }

  async registerAndLink(): Promise<void> {
    if (this.submitting() || this.sms.pending()) return;
    const { phoneNumber, captcha } = this.registerForm.getRawValue();
    const captchaKey = this.sms.key();
    const phoneChallenge = phoneNumber && captchaKey && captcha ? { phoneNumber, captchaKey, captchaCode: captcha } : undefined;
    if (phoneNumber && !phoneChallenge) {
      const validation = this.I18N.Authentication.register.validation;
      this.msg.warning(captchaKey ? validation.captchaRequired : validation.requestCode);
      return;
    }
    if (this.registerForm.invalid) {
      Object.values(this.registerForm.controls).forEach(c => {
        c.markAsDirty();
        c.updateValueAndValidity({ onlySelf: true, emitEvent: false });
      });
      return;
    }
    this.submitting.set(true);
    this.error = "";
    try {
      const registration = {
        userLoginLinkToken: this.userLoginLinkToken,
        username: this.registerForm.value.userName.trim(),
        password: passwordDigest(this.registerForm.value.password),
        email: this.registerForm.value.email?.trim() || undefined,
        nickname: this.displayName || undefined,
      };
      const session = await geex.authenticationWechat.registerAndLinkLogin(
        phoneChallenge ? { ...registration, ...phoneChallenge } : registration,
      );
      if (!session?.token) {
        this.error = this.I18N.Authentication.linkAccount.registerLinkFailed;
        return;
      }
      geex.authenticationWechat.establishSession({ token: session.token, returnUrl: this.returnUrl });
    } catch (e: any) {
      this.error = e?.message ?? String(e);
    } finally {
      this.submitting.set(false);
    }
  }
}
