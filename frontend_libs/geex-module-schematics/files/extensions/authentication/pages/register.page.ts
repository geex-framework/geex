import { Component, DestroyRef, inject, signal, ViewEncapsulation } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { type AbstractControl, FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute } from "@angular/router";
import { OAuthService } from "angular-oauth2-oidc";
import { NzMessageService } from "ng-zorro-antd/message";

import { GEEX_I18N, geex, GeexMutation, passwordDigest } from "@geexcode/geex-angular";
import { CaptchaProvider } from "@geexcode/geex-extensions-captcha";
import { SharedModule } from "@/shared/shared.module";
import { registerAndSignIn } from "../graphql/operations.gql";

@Component({
  selector: "auth-register",
  templateUrl: "./register.page.html",
  styleUrls: ["./register.page.scss"],
  standalone: true,
  encapsulation: ViewEncapsulation.None,
  imports: [SharedModule],
})
export class UserRegisterComponent {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  readonly submitting = signal(false);
  readonly count = signal(0);
  private readonly oauth = inject(OAuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly message = inject(NzMessageService);
  private readonly destroyRef = inject(DestroyRef);
  private captchaKey?: string;
  private timer?: ReturnType<typeof setInterval>;

  readonly form = inject(FormBuilder).nonNullable.group({
    email: ["", Validators.email],
    password: ["", [Validators.required, Validators.minLength(6)]],
    confirm: ["", [Validators.required, (control: AbstractControl) =>
      control.parent && control.value !== control.parent.get("password")?.value ? { mismatch: true } : null]],
    phoneNumber: ["", [Validators.required, Validators.pattern(/^1\d{10}$/)]],
    captcha: ["", Validators.required],
  });

  visible = false;
  readonly passwordProgressMap = { ok: "success", pass: "normal", pool: "exception" } as const;

  get status() {
    const length = this.form.controls.password.value.length;
    return length > 9 ? "ok" : length >= 6 ? "pass" : "pool";
  }

  get progress(): number {
    return Math.min(this.form.controls.password.value.length * 10, 100);
  }

  constructor() {
    const { phoneNumber, password, confirm } = this.form.controls;
    password.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => confirm.updateValueAndValidity());
    phoneNumber.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => this.resetCaptcha());
    this.destroyRef.onDestroy(() => clearInterval(this.timer));
  }

  private resetCaptcha(): void {
    clearInterval(this.timer);
    this.count.set(0);
    this.captchaKey = undefined;
    this.form.controls.captcha.reset();
  }

  async getCaptcha(): Promise<void> {
    if (this.count() || this.submitting() || this.mutation.pending()) return;
    const phone = this.form.controls.phoneNumber;
    if (phone.invalid) {
      phone.markAsDirty();
      phone.updateValueAndValidity();
      return;
    }
    const phoneNumber = phone.value;
    const captcha = await this.mutation.run(
      () => geex.captcha.generateCaptcha({ captchaProvider: CaptchaProvider.Sms, smsCaptchaPhoneNumber: phoneNumber }),
      value => !!value.key,
    );
    if (!captcha || this.destroyRef.destroyed || phone.value !== phoneNumber) return;
    this.resetCaptcha();
    this.captchaKey = captcha.key;
    this.count.set(60);
    this.timer = setInterval(() => {
      this.count.update(value => value - 1);
      if (!this.count()) clearInterval(this.timer);
    }, 1000);
  }

  async submit(): Promise<void> {
    if (this.submitting() || this.mutation.pending()) return;
    for (const control of Object.values(this.form.controls)) {
      control.markAsDirty();
      control.updateValueAndValidity({ emitEvent: false });
    }
    if (this.form.invalid) return;

    const captchaKey = this.captchaKey;
    if (!captchaKey) {
      this.message.warning(this.I18N.Authentication.register.validation.requestCode);
      return;
    }
    this.submitting.set(true);
    try {
      const { phoneNumber, email, captcha, password } = this.form.getRawValue();
      const valid = await this.mutation.run(
        () => geex.captcha.validateCaptcha({ captchaProvider: CaptchaProvider.Sms, captchaKey, captchaCode: captcha }),
        value => typeof value === "boolean",
      );
      if (this.destroyRef.destroyed || this.captchaKey !== captchaKey) return;
      if (valid === false) this.message.warning(this.I18N.Authentication.register.validation.invalidCode);
      if (!valid) return;

      this.resetCaptcha();
      const digest = passwordDigest(password);
      const result = await this.mutation.run(
        registerAndSignIn,
        {
          registerRequest: { password: digest, phoneNumber, username: phoneNumber, ...(email && { email }) },
          authenticateRequest: { password: digest, userIdentifier: phoneNumber },
        },
        data => data.register === true && !!data.authenticate?.token,
      );
      if (result && !this.destroyRef.destroyed) {
        const redirect = this.route.snapshot.queryParamMap.get("redirect_uri") ?? "/";
        this.oauth.initCodeFlow(redirect, { access_token: result.authenticate.token });
      }
    } finally {
      this.submitting.set(false);
    }
  }
}
