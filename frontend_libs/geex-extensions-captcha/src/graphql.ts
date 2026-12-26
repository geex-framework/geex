import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { Captcha, GenerateCaptchaRequest } from "./captcha.types";

export const GQL_GENERATE_CAPTCHA: TypedDocumentNode<{ generateCaptcha: Captcha }, { request: GenerateCaptchaRequest }> = gql`
  mutation generateCaptcha($request: SendCaptchaRequest!) {
    generateCaptcha(request: $request) {
      captchaType
      key
      imageBase64
    }
  }
`;
