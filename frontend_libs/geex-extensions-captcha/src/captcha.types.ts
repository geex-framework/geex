import type { GeexModule } from "@geexcode/geex-angular";
import type { DocumentNode } from "graphql";

export enum CaptchaProvider {
  Sms = "Sms",
  Image = "Image",
}

export interface Captcha {
  captchaType?: string | null;
  key: string;
  imageBase64?: string | null;
}

export enum CaptchaPurpose {
  PasswordLogin = "PasswordLogin",
  PasswordReset = "PasswordReset",
  Register = "Register",
  RegisterAndLinkLogin = "RegisterAndLinkLogin",
}

export type SmsCaptchaPurpose = CaptchaPurpose.Register | CaptchaPurpose.RegisterAndLinkLogin | CaptchaPurpose.PasswordReset;

export type GenerateCaptchaRequest =
  | { captchaProvider: CaptchaProvider.Image; purpose?: CaptchaPurpose.PasswordLogin; userIdentifier?: string }
  | { captchaProvider: CaptchaProvider.Sms; purpose?: SmsCaptchaPurpose; smsCaptchaPhoneNumber: string };

/** pims 旧契约：验证码校验请求（校验并消费）。 */
export interface ValidateCaptchaRequest {
  captchaProvider: CaptchaProvider;
  captchaKey: string;
  captchaCode: string;
}

export interface CaptchaModule extends GeexModule<{
  generateCaptcha(request: GenerateCaptchaRequest): Promise<Captcha | null>;
  /** pims 旧契约：校验并消费验证码。 */
  validateCaptcha(request: ValidateCaptchaRequest): Promise<boolean>;
  readonly documents: {
    generateCaptcha: DocumentNode;
    validateCaptcha: DocumentNode;
  };
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    captcha: CaptchaModule;
  }
}
