import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
export type PaymentBrief = { __typename?: 'Payment', id: string, clientSn: string, status: Types.PaymentStatusEnum, amount: any, subject: string, provider: Types.PaymentProviderEnum };

export type PaymentRefundBrief = { __typename?: 'PaymentRefund', id: string, refundRequestNo: string, clientSn: string, status: Types.PaymentRefundStatusEnum, amount: any };

export type paymentsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
}>;


export type paymentsResult = { __typename?: 'Query', payments?: { __typename?: 'PaymentsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'Payment', id: string, clientSn: string, status: Types.PaymentStatusEnum, amount: any, subject: string, provider: Types.PaymentProviderEnum } | null> | null } | null };

export type paymentRefundsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
}>;


export type paymentRefundsResult = { __typename?: 'Query', paymentRefunds?: { __typename?: 'PaymentRefundsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'PaymentRefund', id: string, refundRequestNo: string, clientSn: string, status: Types.PaymentRefundStatusEnum, amount: any } | null> | null } | null };

export type closePaymentVariables = Types.Exact<{
  request: Types.ClosePaymentRequest;
}>;


export type closePaymentResult = { __typename?: 'Mutation', payment: { __typename?: 'Payment', clientSn: string, status: Types.PaymentStatusEnum } };

export type revokePaymentVariables = Types.Exact<{
  request: Types.RevokePaymentRequest;
}>;


export type revokePaymentResult = { __typename?: 'Mutation', payment: { __typename?: 'Payment', clientSn: string, status: Types.PaymentStatusEnum } };

export type syncPaymentVariables = Types.Exact<{
  request: Types.SyncPaymentRequest;
}>;


export type syncPaymentResult = { __typename?: 'Mutation', payment: { __typename?: 'Payment', clientSn: string, status: Types.PaymentStatusEnum } };

export type syncPaymentRefundVariables = Types.Exact<{
  request: Types.SyncPaymentRefundRequest;
}>;


export type syncPaymentRefundResult = { __typename?: 'Mutation', syncPaymentRefund: { __typename?: 'PaymentRefund', refundRequestNo: string, status: Types.PaymentRefundStatusEnum } };

export type createPaymentVariables = Types.Exact<{
  request: Types.CreatePaymentRequest;
}>;


export type createPaymentResult = { __typename?: 'Mutation', createPayment: { __typename?: 'CreatePaymentResult', payment: { __typename?: 'Payment', id: string, clientSn: string, status: Types.PaymentStatusEnum, amount: any, subject: string, provider: Types.PaymentProviderEnum }, prepay: { __typename?: 'PaymentPrepayResult', outTradeNo: string, codeUrl?: string | null } } };

export type createPaymentRefundVariables = Types.Exact<{
  request: Types.CreatePaymentRefundRequest;
}>;


export type createPaymentRefundResult = { __typename?: 'Mutation', createPaymentRefund: { __typename?: 'PaymentRefund', refundRequestNo: string, clientSn: string, amount: any, status: Types.PaymentRefundStatusEnum } };

export const PaymentBrief = gql`
    fragment PaymentBrief on IPayment {
  id
  clientSn
  status
  amount
  subject
  provider
}
    ` as unknown as DocumentNode<PaymentBrief, unknown>;
export const PaymentRefundBrief = gql`
    fragment PaymentRefundBrief on IPaymentRefund {
  id
  refundRequestNo
  clientSn
  status
  amount
}
    ` as unknown as DocumentNode<PaymentRefundBrief, unknown>;
export const payments = gql`
    query payments($skip: Int, $take: Int) {
  payments(skip: $skip, take: $take) {
    totalCount
    items {
      ...PaymentBrief
    }
  }
}
    ${PaymentBrief}` as unknown as DocumentNode<paymentsResult, paymentsVariables>;
export const paymentRefunds = gql`
    query paymentRefunds($skip: Int, $take: Int) {
  paymentRefunds(skip: $skip, take: $take) {
    totalCount
    items {
      ...PaymentRefundBrief
    }
  }
}
    ${PaymentRefundBrief}` as unknown as DocumentNode<paymentRefundsResult, paymentRefundsVariables>;
export const closePayment = gql`
    mutation closePayment($request: ClosePaymentRequest!) {
  payment: closePayment(request: $request) {
    clientSn
    status
  }
}
    ` as unknown as DocumentNode<closePaymentResult, closePaymentVariables>;
export const revokePayment = gql`
    mutation revokePayment($request: RevokePaymentRequest!) {
  payment: revokePayment(request: $request) {
    clientSn
    status
  }
}
    ` as unknown as DocumentNode<revokePaymentResult, revokePaymentVariables>;
export const syncPayment = gql`
    mutation syncPayment($request: SyncPaymentRequest!) {
  payment: syncPayment(request: $request) {
    clientSn
    status
  }
}
    ` as unknown as DocumentNode<syncPaymentResult, syncPaymentVariables>;
export const syncPaymentRefund = gql`
    mutation syncPaymentRefund($request: SyncPaymentRefundRequest!) {
  syncPaymentRefund(request: $request) {
    refundRequestNo
    status
  }
}
    ` as unknown as DocumentNode<syncPaymentRefundResult, syncPaymentRefundVariables>;
export const createPayment = gql`
    mutation createPayment($request: CreatePaymentRequest!) {
  createPayment(request: $request) {
    payment {
      ...PaymentBrief
    }
    prepay {
      outTradeNo
      codeUrl
    }
  }
}
    ${PaymentBrief}` as unknown as DocumentNode<createPaymentResult, createPaymentVariables>;
export const createPaymentRefund = gql`
    mutation createPaymentRefund($request: CreatePaymentRefundRequest!) {
  createPaymentRefund(request: $request) {
    refundRequestNo
    clientSn
    amount
    status
  }
}
    ` as unknown as DocumentNode<createPaymentRefundResult, createPaymentRefundVariables>;