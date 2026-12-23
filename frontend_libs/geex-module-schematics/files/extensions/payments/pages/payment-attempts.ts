export type PaymentAttempt =
  | { kind: "payment"; requestNo: string; amount: number; subject: string; businessOrderId?: string }
  | { kind: "refund"; requestNo: string; amount: number; clientSn: string; revision: string };

function normalize(value: PaymentAttempt | null): PaymentAttempt {
  if (value && typeof value.requestNo === "string" && value.requestNo && Number.isFinite(value.amount) && value.amount > 0) {
    const { requestNo, amount } = value;
    if (value.kind === "payment" && typeof value.subject === "string" && value.subject.trim() &&
        (value.businessOrderId === undefined || typeof value.businessOrderId === "string")) {
      return { kind: value.kind, requestNo, amount, subject: value.subject, businessOrderId: value.businessOrderId };
    }
    if (value.kind === "refund" && typeof value.clientSn === "string" && value.clientSn.trim() && typeof value.revision === "string") {
      return { kind: value.kind, requestNo, amount, clientSn: value.clientSn, revision: value.revision };
    }
  }
  throw new Error("Unreadable payment request");
}

export class PaymentAttempts {
  private readonly prefix: string;

  constructor(readonly scope: string, readonly kind: PaymentAttempt["kind"]) {
    this.prefix = `geex.payments.v1:${scope}:${kind}:`;
  }

  pending(): PaymentAttempt[] {
    const attempts: PaymentAttempt[] = [];
    for (let i = 0; i < localStorage.length; ++i) {
      const key = localStorage.key(i);
      if (!key?.startsWith(this.prefix)) continue;
      const attempt = normalize(JSON.parse(localStorage.getItem(key) ?? "null"));
      if (attempt.kind !== this.kind || key !== this.prefix + attempt.requestNo) throw new Error("Mismatched payment request");
      attempts.push(attempt);
    }
    return attempts;
  }

  // 同一浏览器的另一个页签可能已先提交. 仅排除经办人选择另办时亲自看过的请求.
  async register(attempt: PaymentAttempt, independentOf: readonly string[]): Promise<PaymentAttempt | undefined> {
    const register = () => {
      const previous = this.pending().find(row => !independentOf.includes(row.requestNo));
      if (previous) return previous;
      const key = this.prefix + attempt.requestNo;
      const json = JSON.stringify(normalize(attempt));
      localStorage.setItem(key, json);
      if (localStorage.getItem(key) !== json) throw new Error("Payment request was not persisted");
      return undefined;
    };
    const locks = globalThis.navigator?.locks;
    return locks ? locks.request(this.prefix, register) : register();
  }

  complete(requestNo: string): void {
    localStorage.removeItem(this.prefix + requestNo);
  }
}
