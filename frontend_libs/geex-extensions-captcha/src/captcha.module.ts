import { Injector } from "@angular/core";
import { Apollo } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { GQL_GENERATE_CAPTCHA } from "./graphql";
import type {
  Captcha,
  CaptchaModule,
  GenerateCaptchaRequest,
} from "./captcha.types";

export function createCaptchaModule(injector: Injector): CaptchaModule {
  const apollo = () => injector.get(Apollo);

  return {
    documents: {
      generateCaptcha: GQL_GENERATE_CAPTCHA,
    },
    async generateCaptcha(request: GenerateCaptchaRequest): Promise<Captcha | null> {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_GENERATE_CAPTCHA,
          errorPolicy: "none",
          variables: { request },
        }),
      );
      return res.data?.generateCaptcha?.key ? res.data.generateCaptcha : null;
    },
    init: async () => undefined,
  };
}
