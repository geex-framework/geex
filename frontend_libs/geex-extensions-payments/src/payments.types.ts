import type { GeexModule } from "@geexcode/geex-angular";

export interface PaymentItem {
  revision: string;
  id: string;
  requestNo: string;
  clientSn: string;
  status: string;
  amount: number;
  refundedAmount: number;
  reservedRefundAmount: number;
  remainingRefundableAmount: number;
  managedByOrder: boolean;
  reviewReason?: string | null;
  reviewStartedAt?: string | null;
  reviewConfirmedAt?: string | null;
  businessOrderId?: string | null;
  subject?: string | null;
  provider?: string | null;
  channel: "Precreate" | "Pay";
  expireAt?: string | null;
  /** Available for a single loaded or synchronized payment. List queries omit this value. */
  codeUrl?: string | null;
}

export type PaymentState = Pick<PaymentItem, "id" | "clientSn" | "status">;

export interface PaymentRefundItem {
  id: string;
  refundRequestNo: string;
  clientSn: string;
  status: string;
  amount?: number | null;
}

export interface CreatePaymentInput {
  requestNo: string;
  amount: number;
  subject: string;
  businessOrderId?: string | null;
  authCode?: string | null;
  channel?: "Pay" | "Precreate" | null;
  provider?: "Shouqianba" | "Virtual" | null;
}

export interface CreatePaymentRefundInput {
  revision: string;
  refundRequestNo: string;
  clientSn: string;
  amount: number;
}

export interface CreatePaymentResult {
  payment: PaymentItem;
  prepay?: { outTradeNo?: string | null; codeUrl?: string | null } | null;
}

export interface PaymentsModule extends GeexModule<{
  loadPayments(options?: { skip?: number; take?: number; reviewOnly?: boolean }): Promise<{
    items: PaymentItem[];
    totalCount: number;
  }>;
  loadPayment(clientSn: string): Promise<PaymentItem | null>;
  loadPaymentRefunds(options?: { skip?: number; take?: number }): Promise<{
    items: PaymentRefundItem[];
    totalCount: number;
  }>;
  closePayment(clientSn: string, revision: string): Promise<PaymentState | null>;
  revokePayment(clientSn: string, revision: string): Promise<PaymentState | null>;
  syncPayment(clientSn: string): Promise<PaymentItem | null>;
  confirmPaymentReview(clientSn: string, revision: string): Promise<PaymentState | null>;
  createPayment(input: CreatePaymentInput): Promise<CreatePaymentResult | null>;
  createPaymentRefund(input: CreatePaymentRefundInput): Promise<PaymentRefundItem | null>;
  syncPaymentRefund(refundRequestNo: string, expectedId: string): Promise<PaymentRefundItem | null>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    payments: PaymentsModule;
  }
}
