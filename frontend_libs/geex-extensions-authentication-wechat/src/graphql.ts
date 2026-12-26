import { TypedDocumentNode as DocumentNode } from "@graphql-typed-document-node/core";
import gql from "graphql-tag";
import type { RegisterAndLinkLoginRequest, ResolveLoginResult, WechatLoginProvider } from "./authentication-wechat.types";

export type UserSessionResult = {
  token?: string | null;
  userId: string;
  loginProvider: string;
};

export type ResolveLoginVariables = {
  loginProvider: WechatLoginProvider;
  code: string;
};

export type ResolveLoginMutationResult = {
  resolveLogin: ResolveLoginResult;
};

export type LinkLoginVariables = {
  userLoginLinkToken: string;
};

export type LinkLoginResult = {
  linkLogin: UserSessionResult;
};

export type RegisterAndLinkLoginVariables = { request: RegisterAndLinkLoginRequest };

export type RegisterAndLinkLoginResult = {
  registerAndLinkLogin: UserSessionResult;
};

export const RESOLVE_LOGIN: DocumentNode<ResolveLoginMutationResult, ResolveLoginVariables> = gql`
  mutation resolveLogin($loginProvider: LoginProviderEnum!, $code: String!) {
    resolveLogin(request: { loginProvider: $loginProvider, code: $code }) {
      isLinked
      userLoginLinkToken
      displayName
      session {
        token
        userId
        loginProvider
      }
    }
  }
`;

export const LINK_LOGIN: DocumentNode<LinkLoginResult, LinkLoginVariables> = gql`
  mutation linkLogin($userLoginLinkToken: String!) {
    linkLogin(request: { userLoginLinkToken: $userLoginLinkToken }) {
      token
      userId
      loginProvider
    }
  }
`;

export const REGISTER_AND_LINK_LOGIN: DocumentNode<RegisterAndLinkLoginResult, RegisterAndLinkLoginVariables> = gql`
  mutation registerAndLinkLogin($request: RegisterAndLinkLoginRequest!) {
    registerAndLinkLogin(request: $request) {
      token
      userId
      loginProvider
    }
  }
`;
