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
  | { captchaProvider: CaptchaProvider.Image; purpose: CaptchaPurpose.PasswordLogin; userIdentifier: string }
  | { captchaProvider: CaptchaProvider.Sms; purpose: SmsCaptchaPurpose; smsCaptchaPhoneNumber: string };

export interface CaptchaModule extends GeexModule<{
  generateCaptcha(request: GenerateCaptchaRequest): Promise<Captcha | null>;
  readonly documents: {
    generateCaptcha: DocumentNode;
  };
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    captcha: CaptchaModule;
  }
}
