import { Injector } from "@angular/core";
import { Apollo, type TypedDocumentNode } from "apollo-angular";
import { RECONCILED_CREATE, requireListPage } from "@geexcode/geex-angular";
import { firstValueFrom } from "rxjs";
import {
  GQL_CLOSE_PAYMENT,
  GQL_CONFIRM_PAYMENT_REVIEW,
  GQL_CREATE_PAYMENT,
  GQL_CREATE_PAYMENT_REFUND,
  GQL_PAYMENT,
  GQL_PAYMENT_REFUNDS,
  GQL_PAYMENTS,
  GQL_REVOKE_PAYMENT,
  GQL_SYNC_PAYMENT,
  GQL_SYNC_PAYMENT_REFUND,
  type ReviewedPayment,
} from "./graphql";
import type { CreatePaymentInput, PaymentsModule, PaymentState } from "./payments.types";

export function createPaymentsModule(injector: Injector): PaymentsModule {
  const apollo = () => injector.get(Apollo);

  function reviewedAction<K extends string>(
    mutation: TypedDocumentNode<Record<K, PaymentState>, ReviewedPayment>, field: K, expected: string,
  ) {
    return async (clientSn: string, revision: string): Promise<PaymentState | null> => {
      if (!clientSn || typeof revision !== "string") return null;
      const res = await firstValueFrom(apollo().mutate({
        mutation, errorPolicy: "none", variables: { request: { clientSn, revision } },
      }));
      const payment = res.data?.[field];
      return payment?.id && payment.clientSn === clientSn && payment.status === expected ? payment : null;
    };
  }

  return {
    async loadPayments(options = {}) {
      const res = await firstValueFrom(
        apollo().query({
          query: GQL_PAYMENTS,
          variables: {
            skip: options.skip ?? 0,
            take: options.take ?? 20,
            filter: options.reviewOnly ? { status: { eq: "ReviewRequired" } } : undefined,
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      return requireListPage(res.data?.payments);
    },
    async loadPayment(clientSn: string) {
      const res = await firstValueFrom(
        apollo().query({
          query: GQL_PAYMENT,
          variables: { clientSn },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      const payment = res.data?.payment;
      return payment?.id && payment.clientSn === clientSn ? payment : null;
    },
    async loadPaymentRefunds(options = {}) {
      const res = await firstValueFrom(
        apollo().query({
          query: GQL_PAYMENT_REFUNDS,
          variables: { skip: options.skip ?? 0, take: options.take ?? 20 },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      return requireListPage(res.data?.paymentRefunds);
    },
    closePayment: reviewedAction(GQL_CLOSE_PAYMENT, "closePayment", "Closed"),
    revokePayment: reviewedAction(GQL_REVOKE_PAYMENT, "revokePayment", "Revoked"),
    confirmPaymentReview: reviewedAction(GQL_CONFIRM_PAYMENT_REVIEW, "confirmPaymentReview", "Succeeded"),
    async syncPayment(clientSn: string) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_SYNC_PAYMENT,
          errorPolicy: "none",
          variables: { request: { clientSn } },
        }),
      );
      const payment = res.data?.syncPayment;
      return payment?.id && payment.clientSn === clientSn && payment.status ? payment : null;
    },
    async createPayment(input: CreatePaymentInput) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CREATE_PAYMENT,
          context: RECONCILED_CREATE,
          errorPolicy: "none",
          variables: { request: input },
        }),
      );
      const created = res.data?.createPayment;
      return created?.payment?.id && created.payment.clientSn && created.payment.status && created.payment.requestNo === input.requestNo ? created : null;
    },
    async createPaymentRefund(input) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CREATE_PAYMENT_REFUND,
          context: RECONCILED_CREATE,
          errorPolicy: "none",
          variables: { request: input },
        }),
      );
      const refund = res.data?.createPaymentRefund;
      return refund?.id && refund.status && refund.refundRequestNo === input.refundRequestNo && refund.clientSn === input.clientSn ? refund : null;
    },
    async syncPaymentRefund(refundRequestNo: string, expectedId: string) {
      if (!expectedId || !refundRequestNo) return null;
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_SYNC_PAYMENT_REFUND,
          errorPolicy: "none",
          variables: { request: { refundRequestNo, expectedId } },
        }),
      );
      const refund = res.data?.syncPaymentRefund;
      return refund?.id === expectedId && refund.status && refund.refundRequestNo === refundRequestNo ? refund : null;
    },
    init: async () => undefined,
  };
}
