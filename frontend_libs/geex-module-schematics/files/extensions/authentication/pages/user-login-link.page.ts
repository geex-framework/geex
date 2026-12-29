import { Component, inject, OnInit, signal, ViewEncapsulation } from "@angular/core";
import { FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute, Router } from "@angular/router";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzTabChangeEvent } from "ng-zorro-antd/tabs";
import { CaptchaPurpose, PasswordLoginCaptcha, SmsCaptcha } from "@geexcode/geex-extensions-captcha";
import { geex, GEEX_I18N, rison, GeexMutation, passwordDigest } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { TenantSelectionComponent } from "../shared/tenant-selection.component";
import { authenticate, passwordLoginCaptchaRequired } from "../graphql/operations.gql";

@Component({
  selector: "auth-user-login-link",
  templateUrl: "./user-login-link.page.html",
  styleUrls: ["./user-login-link.page.scss"],
  standalone: true,
  imports: [SharedModule, TenantSelectionComponent],
  encapsulation: ViewEncapsulation.None,
})
export class UserLoginLinkPage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  geex = geex;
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
  private readonly fb = inject(FormBuilder).nonNullable;
  readonly linkForm = this.fb.group({
    userName: ["", [Validators.required]],
    password: ["", [Validators.required]],
    captcha: [""],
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
    passwordLoginCaptchaRequired,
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


  async linkExisting(): Promise<void> {
    if (this.submitting() || !this.imageCaptcha.canSubmit(this.linkForm.controls.captcha.value)) return;
    if (this.linkForm.invalid) {
      Object.values(this.linkForm.controls).forEach(c => {
        c.markAsDirty();
        c.updateValueAndValidity({ onlySelf: true, emitEvent: false });
      });
      return;
    }
    this.submitting.set(true);
    this.error = "";
    let linked = false;
    try {
      const authRes = await this.mutation.run(
        authenticate,
        {
          request: {
            userIdentifier: this.linkForm.value.userName.trim(),
            password: passwordDigest(this.linkForm.value.password),
            ...(this.imageCaptcha.required() ? { captchaKey: this.imageCaptcha.key(), captchaCode: this.linkForm.value.captcha } : {}),
          },
        },
        data => !!data.authenticate?.token,
      );
      const localToken = authRes?.authenticate?.token;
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
      linked = true;
    } catch (e: any) {
      this.error = e?.message ?? String(e);
    } finally {
      if (!linked) this.imageCaptcha.reload();
      this.submitting.set(false);
    }
  }

  async getCaptcha(): Promise<void> {
    if (geex.multiTenant && !geex.multiTenant.ready()) return;
    const phone = this.registerForm.controls.phoneNumber;
    if (phone.invalid) {
      this.msg.warning(this.I18N.Authentication.register.validation.phoneInvalid);
      return;
    }
    if (!this.submitting()) await this.sms.request(phone.value);
  }

  async registerAndLink(): Promise<void> {
    if (geex.multiTenant && !geex.multiTenant.ready()) return;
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
