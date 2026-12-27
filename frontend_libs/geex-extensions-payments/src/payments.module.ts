import { Injector } from "@angular/core";
import { Apollo } from "apollo-angular";
import { requireListPage } from "@geexcode/geex-angular";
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
} from "./graphql";
import type { CreatePaymentInput, PaymentsModule } from "./payments.types";

export function createPaymentsModule(injector: Injector): PaymentsModule {
  const apollo = () => injector.get(Apollo);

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
    async closePayment(clientSn: string, revision: string) {
      if (!clientSn || typeof revision !== "string") return null;
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CLOSE_PAYMENT,
          errorPolicy: "none",
          variables: { request: { clientSn, revision } },
        }),
      );
      const payment = res.data?.closePayment;
      return payment?.id && payment.clientSn === clientSn && payment.status === "Closed" ? payment : null;
    },
    async revokePayment(clientSn: string, revision: string) {
      if (!clientSn || typeof revision !== "string") return null;
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_REVOKE_PAYMENT,
          errorPolicy: "none",
          variables: { request: { clientSn, revision } },
        }),
      );
      const payment = res.data?.revokePayment;
      return payment?.id && payment.clientSn === clientSn && payment.status === "Revoked" ? payment : null;
    },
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
    async confirmPaymentReview(clientSn) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CONFIRM_PAYMENT_REVIEW,
          errorPolicy: "none",
          variables: { clientSn },
        }),
      );
      const payment = res.data?.confirmPaymentReview;
      return payment?.id && payment.clientSn === clientSn && payment.status === "Succeeded" ? payment : null;
    },
    async createPayment(input: CreatePaymentInput) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CREATE_PAYMENT,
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
