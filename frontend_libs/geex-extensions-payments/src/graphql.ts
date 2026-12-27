import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { CreatePaymentInput, CreatePaymentRefundInput, CreatePaymentResult, PaymentItem, PaymentRefundItem, PaymentState } from "./payments.types";

type PageVariables = { skip: number; take: number };
export type ReviewedPayment = { request: Pick<PaymentItem, "clientSn" | "revision"> };

const PAYMENT_FIELDS: TypedDocumentNode<PaymentItem, Record<string, never>> = gql`
  fragment PaymentFields on IPayment {
    id
    revision
    requestNo
    clientSn
    businessOrderId
    managedByOrder
    status
    amount
    refundedAmount
    reservedRefundAmount
    remainingRefundableAmount
    reviewReason
    reviewStartedAt
    reviewConfirmedAt
    subject
    provider
    channel
    expireAt
  }
`;

type PaymentPageVariables = PageVariables & { filter?: { status: { eq: "ReviewRequired" } } };
export const GQL_PAYMENTS: TypedDocumentNode<{ payments: { items: PaymentItem[]; totalCount: number } }, PaymentPageVariables> = gql`
  ${PAYMENT_FIELDS}
  query payments($skip: Int, $take: Int, $filter: IPaymentFilterInput) {
    payments(skip: $skip, take: $take, filter: $filter) {
      totalCount
      items {
        ...PaymentFields
      }
    }
  }
`;

export const GQL_PAYMENT: TypedDocumentNode<{ payment: PaymentItem | null }, { clientSn: string }> = gql`
  ${PAYMENT_FIELDS}
  query payment($clientSn: String!) {
    payment(clientSn: $clientSn) {
      ...PaymentFields
      codeUrl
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

export const GQL_CLOSE_PAYMENT: TypedDocumentNode<{ closePayment: PaymentState }, ReviewedPayment> = gql`
  mutation closePayment($request: ClosePaymentRequest!) {
    closePayment(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_REVOKE_PAYMENT: TypedDocumentNode<{ revokePayment: PaymentState }, ReviewedPayment> = gql`
  mutation revokePayment($request: RevokePaymentRequest!) {
    revokePayment(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_SYNC_PAYMENT: TypedDocumentNode<{ syncPayment: PaymentItem }, { request: { clientSn: string } }> = gql`
  ${PAYMENT_FIELDS}
  mutation syncPayment($request: SyncPaymentRequest!) {
    syncPayment(request: $request) {
      ...PaymentFields
      codeUrl
    }
  }
`;

export const GQL_CONFIRM_PAYMENT_REVIEW: TypedDocumentNode<{ confirmPaymentReview: PaymentState }, ReviewedPayment> = gql`
  mutation confirmPaymentReview($request: ConfirmPaymentReviewRequest!) {
    confirmPaymentReview(request: $request) {
      id
      clientSn
      status
    }
  }
`;

export const GQL_CREATE_PAYMENT: TypedDocumentNode<{ createPayment: CreatePaymentResult }, { request: CreatePaymentInput }> = gql`
  ${PAYMENT_FIELDS}
  mutation createPayment($request: CreatePaymentRequest!) {
    createPayment(request: $request) {
      payment {
        ...PaymentFields
      }
      prepay {
        outTradeNo
        codeUrl
      }
    }
  }
`;

export const GQL_CREATE_PAYMENT_REFUND: TypedDocumentNode<{ createPaymentRefund: PaymentRefundItem }, { request: CreatePaymentRefundInput }> = gql`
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

export const GQL_SYNC_PAYMENT_REFUND: TypedDocumentNode<{ syncPaymentRefund: PaymentRefundItem }, { request: { refundRequestNo: string; expectedId: string } }> = gql`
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
