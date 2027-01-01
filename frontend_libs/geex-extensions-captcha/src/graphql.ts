import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { Captcha, GenerateCaptchaRequest, ValidateCaptchaRequest } from "./captcha.types";

export const GQL_GENERATE_CAPTCHA: TypedDocumentNode<{ generateCaptcha: Captcha }, { request: GenerateCaptchaRequest }> = gql`
  mutation generateCaptcha($request: SendCaptchaRequest!) {
    generateCaptcha(request: $request) {
      captchaType
      key
      imageBase64
    }
  }
`;

export const GQL_VALIDATE_CAPTCHA: TypedDocumentNode<{ validateCaptcha: boolean }, { request: ValidateCaptchaRequest }> = gql`
  mutation validateCaptcha($request: ValidateCaptchaRequest!) {
    validateCaptcha(request: $request)
  }
`;
