import { Component, signal, inject, Injector, OnDestroy, ViewEncapsulation } from "@angular/core";
import { AbstractControl, FormBuilder, FormControl, FormGroup, Validators } from "@angular/forms";
import { Router } from "@angular/router";
import { NzSafeAny } from "ng-zorro-antd/core/types";
import { NzMessageService } from "ng-zorro-antd/message";

import { GEEX_I18N, geex, GeexMutation } from "@geexcode/geex-angular";
import { CaptchaProvider } from "@geexcode/geex-extensions-captcha";
import { SharedModule } from "@/shared/shared.module";
import { registerAndSignIn } from "../graphql/operations.gql";
import { passwordDigest } from "@geexcode/geex-angular";
@Component({
  selector: "auth-register",
  templateUrl: "./register.page.html",
  styleUrls: ["./register.page.scss"],
  standalone: true,
  encapsulation: ViewEncapsulation.None,
  imports: [SharedModule],
})
export class UserRegisterComponent implements OnDestroy {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  readonly submitting = signal(false);
  captchaKey = "";
  constructor(
    fb: FormBuilder,
    private router: Router,
    public msg: NzMessageService,
  ) {
    this.form = fb.group({
      mail: [null, [Validators.required, Validators.email]],
      password: [null, [Validators.required, Validators.minLength(6), UserRegisterComponent.checkPassword.bind(this)]],
      confirm: [null, [Validators.required, Validators.minLength(6), UserRegisterComponent.passwordEquar]],
      mobilePrefix: ["+86"],
      mobile: [null, [Validators.required, Validators.pattern(/^1\d{10}$/)]],
      captcha: [null, [Validators.required]],
    });
  }

  // #region fields

  get mail(): AbstractControl {
    return this.form.controls.mail;
  }
  get password(): AbstractControl {
    return this.form.controls.password;
  }
  get confirm(): AbstractControl {
    return this.form.controls.confirm;
  }
  get mobile(): AbstractControl {
    return this.form.controls.mobile;
  }
  get captcha(): AbstractControl {
    return this.form.controls.captcha;
  }
  form: FormGroup;
  error = "";
  type = 0;
  visible = false;
  status = "pool";
  progress = 0;
  passwordProgressMap: { [key: string]: "success" | "normal" | "exception" } = {
    ok: "success",
    pass: "normal",
    pool: "exception",
  };

  // #endregion

  // #region get captcha

  count = 0;
  interval$: any;

  static checkPassword(control: FormControl): NzSafeAny {
    if (!control) {
      return null;
    }
    // eslint-disable-next-line @typescript-eslint/no-this-alias
    const self: any = this;
    self.visible = !!control.value;
    if (control.value && control.value.length > 9) {
      self.status = "ok";
    } else if (control.value && control.value.length > 5) {
      self.status = "pass";
    } else {
      self.status = "pool";
    }

    if (self.visible) {
      self.progress = control.value.length * 10 > 100 ? 100 : control.value.length * 10;
    }
  }

  static passwordEquar(control: FormControl): { equar: boolean } | null {
    if (!control || !control.parent!) {
      return null;
    }
    if (control.value !== control.parent!.get("password")!.value) {
      return { equar: true };
    }
    return null;
  }

  async getCaptcha(): Promise<void> {
    if (this.count > 0 || this.submitting() || this.mutation.pending()) return;
    if (this.mobile.invalid) {
      this.mobile.markAsDirty({ onlySelf: true });
      this.mobile.updateValueAndValidity({ onlySelf: true });
      return;
    }
    const captcha = await this.mutation.run(
      () => geex.captcha.generateCaptcha({ captchaProvider: CaptchaProvider.Sms, smsCaptchaPhoneNumber: this.mobile.value }),
      value => !!value.key,
    );
    if (!captcha) return;
    this.captchaKey = captcha.key;
    this.count = 59;
    this.interval$ = setInterval(() => {
      this.count -= 1;
      if (this.count <= 0) {
        clearInterval(this.interval$);
      }
    }, 1000);
  }

  // #endregion

  async submit(): Promise<void> {
    if (this.submitting() || this.mutation.pending()) return;
    this.error = "";
    Object.keys(this.form.controls).forEach(key => {
      this.form.controls[key].markAsDirty();
      this.form.controls[key].updateValueAndValidity();
    });
    if (this.form.invalid) {
      return;
    }

    this.submitting.set(true);
    try {
      const phoneNumber = this.mobile.value;
      const password = passwordDigest(this.password.value);
      const valid = await this.mutation.run(
        () => geex.captcha.validateCaptcha({
          captchaProvider: CaptchaProvider.Sms,
          captchaKey: this.captchaKey,
          captchaCode: this.captcha.value,
        }),
        ok => ok === true,
      );
      if (!valid) return;
      const result = await this.mutation.run(
        registerAndSignIn,
        {
          registerRequest: { password, phoneNumber, username: phoneNumber },
          authenticateRequest: { password, userIdentifier: phoneNumber },
        },
        data => data.register === true && !!data.authenticate?.token,
      );
      if (result) {
        await this.router.navigate(["authentication", "register-result"], { queryParams: { token: result.authenticate.token } });
      }
    } finally {
      this.submitting.set(false);
    }
  }

  ngOnDestroy(): void {
    if (this.interval$) {
      clearInterval(this.interval$);
    }
  }
}
