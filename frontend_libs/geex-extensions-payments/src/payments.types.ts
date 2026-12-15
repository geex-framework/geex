import type { GeexModule } from "@geexcode/geex-angular";

export interface PaymentItem {
  id: string;
  clientSn: string;
  status: string;
  amount?: number | null;
  subject?: string | null;
  provider?: string | null;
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
  amount: number;
  subject?: string | null;
  businessOrderId?: string | null;
  authCode?: string | null;
  channel?: "Pay" | "Precreate" | null;
  provider?: "Shouqianba" | "Virtual" | null;
}

export interface CreatePaymentResult {
  payment: PaymentItem;
  prepay?: { outTradeNo?: string | null; codeUrl?: string | null } | null;
}

export interface PaymentsModule extends GeexModule<{
  loadPayments(options?: { skip?: number; take?: number }): Promise<{
    items: PaymentItem[];
    totalCount: number;
  }>;
  loadPayment(clientSn: string): Promise<PaymentItem | null>;
  loadPaymentRefunds(options?: { skip?: number; take?: number }): Promise<{
    items: PaymentRefundItem[];
    totalCount: number;
  }>;
  closePayment(clientSn: string): Promise<PaymentState | null>;
  revokePayment(clientSn: string): Promise<PaymentState | null>;
  syncPayment(clientSn: string): Promise<PaymentState | null>;
  createPayment(input: CreatePaymentInput): Promise<CreatePaymentResult | null>;
  createPaymentRefund(clientSn: string, amount: number): Promise<PaymentRefundItem | null>;
  syncPaymentRefund(refundRequestNo: string): Promise<PaymentRefundItem | null>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    payments: PaymentsModule;
  }
}
