import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { CreatePaymentInput, CreatePaymentResult, PaymentItem, PaymentRefundItem, PaymentState } from "./payments.types";

type PageVariables = { skip: number; take: number };
type ByClientSn = { request: { clientSn: string } };

export const GQL_PAYMENTS: TypedDocumentNode<{ payments: { items: PaymentItem[]; totalCount: number } }, PageVariables> = gql`
  query payments($skip: Int, $take: Int) {
    payments(skip: $skip, take: $take) {
      totalCount
      items {
        id
        clientSn
        status
        amount
        subject
        provider
      }
    }
  }
`;

export const GQL_PAYMENT: TypedDocumentNode<{ payment: PaymentItem | null }, { clientSn: string }> = gql`
  query payment($clientSn: String!) {
    payment(clientSn: $clientSn) {
      id
      clientSn
      status
      amount
      subject
      provider
    }
  }
`;

export const GQL_PAYMENT_REFUNDS: TypedDocumentNode<{ paymentRefunds: { items: PaymentRefundItem[]; totalCount: number } }, PageVariables> = gql`
  query paymentRefunds($skip: Int, $take: Int) {
    paymentRefunds(skip: $skip, take: $take) {
      totalCount
      items {
        id
        refundRequestNo
        clientSn
        status
        amount
      }
    }
  }
`;

export const GQL_CLOSE_PAYMENT: TypedDocumentNode<{ closePayment: PaymentState }, ByClientSn> = gql`
  mutation closePayment($request: ClosePaymentRequest!) {
    closePayment(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_REVOKE_PAYMENT: TypedDocumentNode<{ revokePayment: PaymentState }, ByClientSn> = gql`
  mutation revokePayment($request: RevokePaymentRequest!) {
    revokePayment(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_SYNC_PAYMENT: TypedDocumentNode<{ syncPayment: PaymentState }, ByClientSn> = gql`
  mutation syncPayment($request: SyncPaymentRequest!) {
    syncPayment(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_CREATE_PAYMENT: TypedDocumentNode<{ createPayment: CreatePaymentResult }, { request: CreatePaymentInput }> = gql`
  mutation createPayment($request: CreatePaymentRequest!) {
    createPayment(request: $request) {
      payment {
        id
        clientSn
        status
        amount
        subject
        provider
      }
      prepay {
        outTradeNo
        codeUrl
      }
    }
  }
`;

export const GQL_CREATE_PAYMENT_REFUND: TypedDocumentNode<{ createPaymentRefund: PaymentRefundItem }, { request: { clientSn: string; amount: number } }> = gql`
  mutation createPaymentRefund($request: CreatePaymentRefundRequest!) {
    createPaymentRefund(request: $request) {
      id
      refundRequestNo
      clientSn
      amount
      status
    }
  }
`;

export const GQL_SYNC_PAYMENT_REFUND: TypedDocumentNode<{ syncPaymentRefund: PaymentRefundItem }, { request: { refundRequestNo: string } }> = gql`
  mutation syncPaymentRefund($request: SyncPaymentRefundRequest!) {
    syncPaymentRefund(request: $request) {
      id
      refundRequestNo
      clientSn
      amount
      status
    }
  }
`;
