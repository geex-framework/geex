import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
export type authenticateVariables = Types.Exact<{
  request: Types.AuthenticateRequest;
}>;


export type authenticateResult = { __typename?: 'Mutation', authenticate: { __typename?: 'UserSession', token: string } };

export type registerAndSignInVariables = Types.Exact<{
  request: Types.RegisterUserRequest;
}>;


export type registerAndSignInResult = { __typename?: 'Mutation', register: { __typename?: 'UserSession', token: string } };

export type smsPasswordRecoveryAvailableVariables = Types.Exact<{ [key: string]: never; }>;


export type smsPasswordRecoveryAvailableResult = { __typename?: 'Query', smsPasswordRecoveryAvailable: boolean };

export type passwordLoginCaptchaRequiredVariables = Types.Exact<{ [key: string]: never; }>;


export type passwordLoginCaptchaRequiredResult = { __typename?: 'Query', passwordLoginCaptchaRequired: boolean };

export type resetPasswordBySmsVariables = Types.Exact<{
  request: Types.ResetPasswordBySmsRequest;
}>;


export type resetPasswordBySmsResult = { __typename?: 'Mutation', resetPasswordBySms: boolean };

export type accountSecurityVariables = Types.Exact<{ [key: string]: never; }>;


export type accountSecurityResult = { __typename?: 'Query', mySessions: Array<{ __typename?: 'AccountSession', id: string, loginProvider: Types.LoginProviderEnum, issuedAt: any, expiresAt: any, isCurrent: boolean }>, myRecentLogins: Array<{ __typename?: 'LoginActivity', signedInAt: any, loginProvider: Types.LoginProviderEnum, clientIp?: string | null }>, myLinkedLogins: Array<{ __typename?: 'LinkedLogin', id: string, loginProvider: Types.LoginProviderEnum, accountSuffix: string }> };

export type revokeMySessionVariables = Types.Exact<{
  id: Types.Scalars['String']['input'];
}>;


export type revokeMySessionResult = { __typename?: 'Mutation', revokeMySession: boolean };

export type unlinkLoginVariables = Types.Exact<{
  request: Types.UnlinkLoginRequest;
}>;


export type unlinkLoginResult = { __typename?: 'Mutation', unlinkLogin: boolean };

export type prepareWechatLinkVariables = Types.Exact<{
  code: Types.Scalars['String']['input'];
}>;


export type prepareWechatLinkResult = { __typename?: 'Mutation', resolveLogin: { __typename?: 'ResolveLoginResult', userLoginLinkToken?: string | null, displayName?: string | null } };


export const authenticate = gql`
    mutation authenticate($request: AuthenticateRequest!) {
  authenticate(request: $request) {
    token
  }
}
    ` as unknown as DocumentNode<authenticateResult, authenticateVariables>;
export const registerAndSignIn = gql`
    mutation registerAndSignIn($request: RegisterUserRequest!) {
  register(request: $request) {
    token
  }
}
    ` as unknown as DocumentNode<registerAndSignInResult, registerAndSignInVariables>;
export const smsPasswordRecoveryAvailable = gql`
    query smsPasswordRecoveryAvailable {
  smsPasswordRecoveryAvailable
}
    ` as unknown as DocumentNode<smsPasswordRecoveryAvailableResult, smsPasswordRecoveryAvailableVariables>;
export const passwordLoginCaptchaRequired = gql`
    query passwordLoginCaptchaRequired {
  passwordLoginCaptchaRequired
}
    ` as unknown as DocumentNode<passwordLoginCaptchaRequiredResult, passwordLoginCaptchaRequiredVariables>;
export const resetPasswordBySms = gql`
    mutation resetPasswordBySms($request: ResetPasswordBySmsRequest!) {
  resetPasswordBySms(request: $request)
}
    ` as unknown as DocumentNode<resetPasswordBySmsResult, resetPasswordBySmsVariables>;
export const accountSecurity = gql`
    query accountSecurity {
  mySessions {
    id
    loginProvider
    issuedAt
    expiresAt
    isCurrent
  }
  myRecentLogins {
    signedInAt
    loginProvider
    clientIp
  }
  myLinkedLogins {
    id
    loginProvider
    accountSuffix
  }
}
    ` as unknown as DocumentNode<accountSecurityResult, accountSecurityVariables>;
export const revokeMySession = gql`
    mutation revokeMySession($id: String!) {
  revokeMySession(id: $id)
}
    ` as unknown as DocumentNode<revokeMySessionResult, revokeMySessionVariables>;
export const unlinkLogin = gql`
    mutation unlinkLogin($request: UnlinkLoginRequest!) {
  unlinkLogin(request: $request)
}
    ` as unknown as DocumentNode<unlinkLoginResult, unlinkLoginVariables>;
export const prepareWechatLink = gql`
    mutation prepareWechatLink($code: String!) {
  resolveLogin(request: {loginProvider: WechatWeb, code: $code, forLink: true}) {
    userLoginLinkToken
    displayName
  }
}
    ` as unknown as DocumentNode<prepareWechatLinkResult, prepareWechatLinkVariables>;