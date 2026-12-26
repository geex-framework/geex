import { Component, inject, ViewEncapsulation } from "@angular/core";
import { toSignal } from "@angular/core/rxjs-interop";
import { FormBuilder, Validators } from "@angular/forms";
import { ActivatedRoute, Router } from "@angular/router";
import { GEEX_I18N, GeexMutation, geex, passwordDigest } from "@geexcode/geex-angular";
import { CaptchaPurpose, SmsCaptcha } from "@geexcode/geex-extensions-captcha";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";
import { catchError, map, of } from "rxjs";

import { SharedModule } from "@/shared/shared.module";
import { resetPasswordBySms, smsPasswordRecoveryAvailable } from "../graphql/operations.gql";

@Component({
  selector: "auth-forgot-password",
  standalone: true,
  imports: [SharedModule],
  templateUrl: "./forgot-password.page.html",
  styleUrls: ["./register.page.scss"],
  encapsulation: ViewEncapsulation.None,
})
export class ForgotPasswordPage {
  readonly I18N = inject(GEEX_I18N);
  readonly tenant = geex.multiTenant.current;
  readonly mutation = new GeexMutation();
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly message = inject(NzMessageService);
  readonly available = toSignal(inject(Apollo).query({
    query: smsPasswordRecoveryAvailable, fetchPolicy: "no-cache",
  }).pipe(map(result => result.data?.smsPasswordRecoveryAvailable ?? null), catchError(() => of(null))));

  readonly form = inject(FormBuilder).nonNullable.group({
    phoneNumber: ["", [Validators.required, Validators.pattern(SmsCaptcha.phonePattern)]],
    captcha: ["", Validators.required],
    password: ["", [Validators.required, Validators.minLength(6)]],
    confirm: ["", Validators.required],
  }, { validators: group => group.value.password === group.value.confirm ? null : { mismatch: true } });
  readonly sms = new SmsCaptcha(
    CaptchaPurpose.PasswordReset,
    this.form.controls.phoneNumber.valueChanges,
    () => this.form.controls.captcha.reset(),
  );

  async submit(): Promise<void> {
    const captchaKey = this.sms.key();
    if (!this.available() || !captchaKey || this.form.invalid || this.sms.pending() || this.mutation.pending()) return;
    const { phoneNumber, password, captcha } = this.form.getRawValue();
    const result = await this.mutation.run(
      resetPasswordBySms,
      { request: { phoneNumber, password: passwordDigest(password), captchaKey, captchaCode: captcha } },
      data => data.resetPasswordBySms === true,
    );
    if (!result) return;
    this.message.success(this.I18N.Authentication.recovery.success);
    await this.router.navigate(["../login"], { relativeTo: this.route, queryParamsHandling: "preserve", replaceUrl: true });
  }
}
