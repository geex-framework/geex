import { Component, DestroyRef, inject, signal, ViewEncapsulation } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { type AbstractControl, FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute } from "@angular/router";
import { OAuthService } from "angular-oauth2-oidc";
import { NzMessageService } from "ng-zorro-antd/message";

import { geex, GEEX_I18N, GeexMutation, passwordDigest } from "@geexcode/geex-angular";
import { CaptchaPurpose, SmsCaptcha } from "@geexcode/geex-extensions-captcha";
import { TenantSelectionComponent } from "../shared/tenant-selection.component";
import { SharedModule } from "@/shared/shared.module";
import { registerAndSignIn } from "../graphql/operations.gql";

@Component({
  selector: "auth-register",
  templateUrl: "./register.page.html",
  styleUrls: ["./register.page.scss"],
  standalone: true,
  encapsulation: ViewEncapsulation.None,
  imports: [SharedModule, TenantSelectionComponent],
})
export class UserRegisterComponent {
  readonly I18N = inject(GEEX_I18N);
  readonly tenant = geex?.multiTenant;
  readonly mutation = new GeexMutation();
  readonly submitting = signal(false);
  private readonly oauth = inject(OAuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly message = inject(NzMessageService);
  private readonly destroyRef = inject(DestroyRef);

  readonly form = inject(FormBuilder).nonNullable.group({
    email: ["", Validators.email],
    password: ["", [Validators.required, Validators.minLength(6)]],
    confirm: ["", [Validators.required, (control: AbstractControl) =>
      control.parent && control.value !== control.parent.get("password")?.value ? { mismatch: true } : null]],
    phoneNumber: ["", [Validators.required, Validators.pattern(SmsCaptcha.phonePattern)]],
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

  readonly sms = new SmsCaptcha(
    CaptchaPurpose.Register,
    this.form.controls.phoneNumber.valueChanges,
    () => this.form.controls.captcha.reset(),
  );

  constructor() {
    const { password, confirm } = this.form.controls;
    password.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => confirm.updateValueAndValidity());
  }

  async getCaptcha(): Promise<void> {
    if (this.tenant && !this.tenant.ready()) return;
    if (this.submitting() || this.mutation.pending()) return;
    const phone = this.form.controls.phoneNumber;
    if (phone.invalid) {
      phone.markAsDirty();
      phone.updateValueAndValidity();
      return;
    }
    await this.sms.request(phone.value);
  }

  async submit(): Promise<void> {
    if (this.tenant && !this.tenant.ready()) return;
    if (this.submitting() || this.sms.pending()) return;
    for (const control of Object.values(this.form.controls)) {
      control.markAsDirty();
      control.updateValueAndValidity({ emitEvent: false });
    }
    if (this.form.invalid) return;

    const captchaKey = this.sms.key();
    if (!captchaKey) {
      this.message.warning(this.I18N.Authentication.register.validation.requestCode);
      return;
    }
    this.submitting.set(true);
    try {
      const { phoneNumber, email, captcha, password } = this.form.getRawValue();
      const result = await this.mutation.run(
        registerAndSignIn,
        {
          request: {
            password: passwordDigest(password), phoneNumber, username: phoneNumber,
            captchaKey, captchaCode: captcha, ...(email && { email }),
          },
        },
        data => !!data.register?.token,
      );
      if (result && !this.destroyRef.destroyed) {
        const redirect = this.route.snapshot.queryParamMap.get("redirect_uri") ?? "/";
        this.oauth.initCodeFlow(redirect, { access_token: result.register.token });
      }
    } finally {
      this.submitting.set(false);
    }
  }
}
