import { computed, Component, DestroyRef, inject, signal, TemplateRef, viewChild } from "@angular/core";
import { Validators } from "@angular/forms";
import { NzQRCodeModule } from "ng-zorro-antd/qr-code";
import { PaymentAttempts, type PaymentAttempt } from "./payment-attempts";
import type { STColumn } from "@delon/abc/st";
import { geex, GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { PaymentItem, PaymentRefundItem } from "@geexcode/geex-extensions-payments";

type Params = {
  pi: number;
  ps: number;
  refund: boolean;
  reviewOnly: boolean;
  otherPi: number;
  otherPs: number;
};

@Component({
  selector: "app-payments-list",
  standalone: true,
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent, NzQRCodeModule],
  host: {
    "(document:visibilitychange)": "recheckCheckout()",
    "(window:pageshow)": "recheckCheckout()",
    "(window:focus)": "recheckCheckout()",
  },
  templateUrl: "./payments-list.page.html",
})
export class PaymentsListPage extends RoutedListComponent<Params, PaymentItem | PaymentRefundItem> {
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    refund: { position: "queryParams", default: false },
    reviewOnly: { position: "queryParams", default: false },
    otherPi: { position: "queryParams", default: 1 },
    otherPs: { position: "queryParams", default: 10 },
  };
  private readonly paymentTitleTpl = viewChild.required<TemplateRef<unknown>>("paymentTitleTpl");
  private readonly createPaymentTpl = viewChild.required<TemplateRef<unknown>>("createPaymentTpl");
  private readonly createRefundTpl = viewChild.required<TemplateRef<unknown>>("createRefundTpl");
  readonly columns = computed(() => this.params().refund ? this.refundColumns() : this.paymentColumns());
  readonly createPaymentForm = this.fb.nonNullable.group({
    amount: [0, [Validators.required, Validators.min(0.01)]],
    subject: ["", [Validators.required, Validators.pattern(/\S/)]],
    businessOrderId: [""],
  });
  readonly createRefundForm = this.fb.nonNullable.group({
    clientSn: ["", [Validators.required, Validators.pattern(/\S/)]],
    amount: [0, [Validators.required, Validators.min(0.01)]],
  });

  readonly paymentColumns = computed<STColumn<PaymentItem>[]>(() => [
    { title: this.I18N.Payments.columnClientSn, index: "clientSn", width: 232, fixed: "left" },
    { title: this.I18N.Payments.fieldBusinessOrderId, index: "businessOrderId", width: 224 },
    { title: this.I18N.Payments.columnStatus, width: 132, className: "text-center", format: item => item.status === "ReviewRequired" ? this.I18N.Payments.reviewRequired : item.status },
    { title: this.I18N.Payments.previousStatus, index: "reviewReason", width: 156, className: "text-center" },
    { title: this.I18N.Payments.columnAmount, index: "amount", type: "number" },
    { title: this.I18N.Payments.refunded, index: "refundedAmount", type: "number" },
    { title: this.I18N.Payments.reserved, index: "reservedRefundAmount", type: "number" },
    { title: this.I18N.Payments.remaining, index: "remainingRefundableAmount", type: "number" },
    { title: this.I18N.Payments.columnSubject, index: "subject", width: 220 },
    { title: this.I18N.Payments.columnProvider, index: "provider", width: 148, className: "text-center" },
    {
      title: this.I18N.Payments.columnActions,
      fixed: "right",
      buttons: [
        {
          text: this.I18N.Payments.showCode,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => this.canShowCode(item),
          click: item => this.openCode(item),
        },
        {
          text: this.I18N.Payments.sync,
          acl: this.AppPermission.Payments_admin_processPayments,
          click: item => this.syncPayment(item),
        },
        {
          text: this.I18N.Payments.verify,
          acl: this.AppPermission.Payments_mutation_confirmPaymentReview,
          iif: item => this.canReview(item),
          click: item => this.confirmPaymentAction("confirmPaymentReview", item),
        },
        {
          text: this.I18N.Payments.close,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => this.canCancel(item),
          click: item => this.confirmPaymentAction("closePayment", item),
        },
        {
          text: this.I18N.Payments.revoke,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => this.canCancel(item),
          click: item => this.confirmPaymentAction("revokePayment", item),
        },
      ],
    },
  ]);

  readonly refundColumns = computed<STColumn<PaymentRefundItem>[]>(() => [
    { title: this.I18N.Payments.columnRefundNo, index: "refundRequestNo", width: 252, fixed: "left" },
    { title: this.I18N.Payments.columnClientSn, index: "clientSn", width: 232 },
    { title: this.I18N.Payments.columnStatus, index: "status", width: 132, className: "text-center" },
    { title: this.I18N.Payments.columnAmount, index: "amount", type: "number" },
    {
      title: this.I18N.Payments.columnActions,
      buttons: [
        {
          text: this.I18N.Payments.syncRefund,
          acl: this.AppPermission.Payments_admin_processRefunds,
          click: item => this.runRefundSync(item),
        },
      ],
    },
  ]);

  override async onRouted(params: Params) {
    this.title.set(this.I18N.Payments.listTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    const variables = { skip: (params.pi - 1) * params.ps, take: params.ps };
    return params.refund
      ? geex.payments.loadPaymentRefunds(variables)
      : geex.payments.loadPayments({ ...variables, reviewOnly: params.reviewOnly });
  }

  async onTabChange(index: number) {
    const params = this.params();
    const { refund, pi, ps, otherPi, otherPs } = params;
    if (refund === (index === 1)) return;
    await this.navigateWithParams({ ...params, refund: !refund, pi: otherPi, ps: otherPs, otherPi: pi, otherPs: ps });
  }

  readonly failedRequestNo = signal("");
  readonly requestNo = signal("");
  private noticeId?: string;

  private clearNotice(): void {
    if (this.noticeId) this.msgSrv.remove(this.noticeId);
    this.noticeId = undefined;
  }

  readonly recovering = signal<PaymentAttempt | null>(null);
  readonly pending = signal<PaymentAttempt[]>([]);
  private attempts?: PaymentAttempts;
  private independentOf: string[] = [];
  private updateDialog?: (label: string) => void;
  private readonly lifetime = inject(DestroyRef);

  private scope(): string | undefined {
    const user = geex.authentication.user()?.id;
    const tenant = geex.multiTenant?.selection?.();
    if (!user || tenant && tenant.status !== "active" && tenant.status !== "host") return;
    return JSON.stringify([tenant?.code ?? "", user]);
  }

  openCreatePayment(): void {
    if (this.can(this.AppPermission.Payments_admin_processPayments)) this.openAttempt("payment");
  }

  openCreateRefund(): void {
    if (this.can(this.AppPermission.Payments_admin_processRefunds)) this.openAttempt("refund");
  }

  private nextNumber(kind: PaymentAttempt["kind"]): string {
    return kind === "payment" ? crypto.randomUUID()
      : Array.from(crypto.getRandomValues(new Uint8Array(10)), byte => byte.toString(16).padStart(2, "0")).join("");
  }

  selectAttempt(attempt?: PaymentAttempt): void {
    const store = this.attempts;
    if (!store || store.scope !== this.scope() || attempt && attempt.kind !== store.kind) return;
    this.failedRequestNo.set("");
    this.requestNo.set(attempt?.requestNo ?? this.nextNumber(store.kind));
    this.recovering.set(attempt ?? null);
    if (store.kind === "refund") {
      this.clearBalance();
      this.createRefundForm.reset({ clientSn: attempt?.kind === "refund" ? attempt.clientSn : "", amount: attempt?.amount ?? 0 });
    } else {
      const charge = attempt?.kind === "payment" ? attempt : null;
      this.createPaymentForm.reset({ amount: charge?.amount ?? 0, subject: charge?.subject ?? "", businessOrderId: charge?.businessOrderId ?? "" });
    }
    this.updateDialog?.(this.submitText(store.kind));
  }

  startIndependent(): void {
    if (!this.recovering() || this.mutation.pending()) return;
    this.independentOf = this.pending().map(attempt => attempt.requestNo);
    this.selectAttempt();
  }

  private submitText(kind: PaymentAttempt["kind"]) {
    const labels = this.I18N.Payments;
    return this.recovering() ? labels.verifyAttempt : kind === "payment" ? labels.createPayment : labels.createRefund;
  }

  private openAttempt(kind: PaymentAttempt["kind"]): void {
    const scope = this.scope();
    if (!scope) return this.storageError();
    const store = new PaymentAttempts(scope, kind);
    try {
      this.pending.set(store.pending());
    } catch {
      return this.storageError();
    }
    this.clearNotice();
    this.closeCheckout();
    this.attempts = store;
    this.independentOf = [];
    this.selectAttempt(this.pending()[0]);
    const refund = kind === "refund";
    const permission = refund ? this.AppPermission.Payments_admin_processRefunds : this.AppPermission.Payments_admin_processPayments;
    const form = refund ? this.createRefundForm : this.createPaymentForm;
    const labels = this.I18N.Payments;
    const current = () => this.attempts === store && !this.lifetime.destroyed && store.scope === this.scope() && this.can(permission);
    let accepted = false;
    const dialog = this.mutation.openForm({
      nzTitle: refund ? labels.createRefundModalTitle : this.paymentTitleTpl(),
      nzContent: refund ? this.createRefundTpl() : this.createPaymentTpl(),
      nzOkText: this.submitText(kind),
      form,
      watch: refund ? this.balanceWatch : this.checkoutWatch,
      submit: async (): Promise<boolean> => {
        if (!current()) return false;
        if (this.checkout()) return this.syncCheckout();
        const attempt = await this.prepareAttempt(store, current);
        if (!attempt || !current()) return false;
        const result = await this.send(attempt);
        if (!current()) return false;
        if (!result && this.mutation.unregisteredRequestNo === attempt.requestNo) {
          this.completeAttempt(store, attempt.requestNo);
          this.requestNo.set(this.nextNumber(kind));
          this.updateDialog?.(this.submitText(kind));
          if (refund) {
            this.staleBalance = this.mutation.conflicted;
            if (this.staleBalance || !this.reviewedPayment()) await this.reviewBalance();
          }
          return false;
        }
        const outcome = result ? this.reportStatus(result.status, refund, "create") : "unconfirmed";
        if (outcome === "unconfirmed") {
          this.selectAttempt(attempt);
          return false;
        }
        this.completeAttempt(store, attempt.requestNo);
        if (outcome === "failed") {
          this.failedRequestNo.set(attempt.requestNo);
          if (refund) this.reviewedPayment.set(null);
          this.updateDialog?.(labels.newAttempt);
          return false;
        }
        accepted = true;
        if (result?.payment && this.canShowCode(result.payment) && result.payment.codeUrl) {
          form.markAsPristine();
          this.showCheckout(result.payment, store.scope);
          dialog.updateConfig({ nzOkText: labels.sync, nzCancelText: labels.closeCheckout });
          return false;
        }
        return true;
      },
    });
    this.updateDialog = nzOkText => dialog.updateConfig({ nzOkText });
    dialog.afterClose.subscribe(() => {
      if (this.attempts !== store) return;
      this.attempts = undefined;
      this.updateDialog = undefined;
      this.closeCheckout();
      // 预下单已登记, 收银员关闭收款码和同步成功关闭走同一次列表更新.
      if (accepted) void this.refreshTransactions(scope, refund);
    });
  }

  private async prepareAttempt(store: PaymentAttempts, current: () => boolean): Promise<PaymentAttempt | undefined> {
    const original = this.recovering();
    if (original) return original;
    if (this.failedRequestNo()) {
      this.requestNo.set(this.nextNumber(store.kind));
      this.failedRequestNo.set("");
      this.updateDialog?.(this.submitText(store.kind));
    }
    const draft = await this.draft(store.kind);
    if (!draft || !current()) return;
    try {
      const previous = await store.register(draft, this.independentOf);
      if (!current()) return;
      this.pending.set(store.pending());
      if (!previous) return draft;
      this.selectAttempt(previous);
    } catch {
      this.storageError();
    }
    return;
  }

  private completeAttempt(store: PaymentAttempts, requestNo: string): void {
    this.recovering.set(null);
    this.pending.update(rows => rows.filter(item => item.requestNo !== requestNo));
    try {
      store.complete(requestNo);
    } catch {
      this.storageError();
    }
  }

  private async refreshTransactions(scope: string, refund: boolean): Promise<void> {
    if (this.lifetime.destroyed || this.scope() !== scope) return;
    try {
      if (this.params().refund !== refund) await this.onTabChange(refund ? 1 : 0);
      else await this.refresh();
    } catch {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
    }
  }

  private storageError(): void {
    this.msgSrv.error(this.I18N.Payments.recoveryUnavailable);
  }

  private async draft(kind: PaymentAttempt["kind"]): Promise<PaymentAttempt | undefined> {
    const requestNo = this.requestNo();
    if (kind === "payment") {
      const { amount, subject, businessOrderId } = this.createPaymentForm.getRawValue();
      return { kind, requestNo, amount, subject: subject.trim(), businessOrderId: businessOrderId.trim() || undefined };
    }
    if (this.checkingBalance()) return;
    const { clientSn, amount } = this.createRefundForm.getRawValue();
    const reviewed = this.reviewedPayment();
    if (this.staleBalance || !reviewed || reviewed.clientSn !== clientSn.trim()) {
      await this.reviewBalance();
      return;
    }
    if (reviewed.remainingRefundableAmount === 0) return;
    if (amount > reviewed.remainingRefundableAmount) {
      this.msgSrv.error(this.I18N.Payments.refundExceedsBalance);
      return;
    }
    return { kind, requestNo, clientSn: reviewed.clientSn, revision: reviewed.revision, amount };
  }

  private async send(attempt: PaymentAttempt): Promise<{ status: string; payment?: PaymentItem } | undefined> {
    const { requestNo, amount } = attempt;
    if (attempt.kind === "refund") {
      const { clientSn, revision } = attempt;
      return this.mutation.run(
        () => geex.payments.createPaymentRefund({ refundRequestNo: requestNo, clientSn, revision, amount }),
        row => !!row.id && row.refundRequestNo === requestNo && row.clientSn === clientSn && row.amount === amount && !!row.status,
      );
    }
    const { subject, businessOrderId } = attempt;
    const result = await this.mutation.run(
      () => geex.payments.createPayment({ requestNo, amount, subject, businessOrderId }),
      ({ payment, prepay }) => !!payment.id && !!payment.clientSn && payment.requestNo === requestNo && payment.amount === amount &&
        !!payment.status && (!prepay?.outTradeNo || prepay.outTradeNo === payment.clientSn),
    );
    if (!result) return;
    return { status: result.payment.status, payment: { ...result.payment, codeUrl: result.prepay?.codeUrl ?? result.payment.codeUrl } };
  }

  readonly reviewedPayment = signal<PaymentItem | null>(null);

  readonly checkingBalance = signal(false);
  private staleBalance = false;

  clearBalance(): void {
    this.reviewedPayment.set(null);
    this.staleBalance = false;
    this.createRefundForm.controls.amount.reset(0);
  }

  private readonly balanceWatch = {
    types: ["Payment"],
    check: async (current: () => boolean) => {
      const reviewed = this.reviewedPayment();
      if (!reviewed || this.staleBalance || this.recovering() || this.checkingBalance() ||
          this.attempts?.scope !== this.scope() || !this.can(this.AppPermission.Payments_admin_processRefunds)) return;
      const latest = await geex.payments.loadPayment(reviewed.clientSn);
      if (!current() || this.reviewedPayment() !== reviewed || this.recovering() || this.checkingBalance() ||
          this.attempts?.scope !== this.scope() || this.mutation.pending()) return;
      if (latest?.id === reviewed.id && latest.clientSn === reviewed.clientSn && latest.revision === reviewed.revision &&
          latest.remainingRefundableAmount === reviewed.remainingRefundableAmount && !latest.managedByOrder) return;
      this.staleBalance = true;
      await this.reviewBalance();
    },
  };

  async reviewBalance(): Promise<void> {
    const { clientSn } = this.createRefundForm.getRawValue();
    if (this.recovering() || this.attempts?.scope !== this.scope() || !clientSn.trim() || this.checkingBalance() || !this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    const requestNo = this.requestNo();
    this.checkingBalance.set(true);
    try {
      if ((this.staleBalance || this.reviewedPayment()) && !await this.mutation.confirmRefresh()) return;
      const payment = await geex.payments.loadPayment(clientSn.trim());
      if (this.attempts?.scope !== this.scope() || this.requestNo() !== requestNo || clientSn !== this.createRefundForm.controls.clientSn.value) return;
      const previous = this.reviewedPayment();
      if (!payment?.id || (previous && previous.id !== payment.id) || payment.clientSn !== clientSn.trim() ||
          typeof payment.revision !== "string" || payment.managedByOrder !== false ||
          !Number.isFinite(payment.remainingRefundableAmount) || payment.remainingRefundableAmount < 0) {
        this.msgSrv.error(this.I18N.Payments.refundUnavailable);
        return;
      }
      if (this.staleBalance || this.reviewedPayment()) this.createRefundForm.controls.amount.reset(0);
      this.reviewedPayment.set(payment);
      this.staleBalance = false;
      if (payment.remainingRefundableAmount === 0) this.msgSrv.error(this.I18N.Payments.refundUnavailable);
    } catch {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
    } finally {
      this.checkingBalance.set(false);
    }
  }

  readonly checkout = signal<PaymentItem | null>(null);
  private readonly checkoutTpl = viewChild.required<TemplateRef<unknown>>("checkoutTpl");
  private checkoutTimer?: ReturnType<typeof setTimeout>;
  private checkoutScope?: string;
  private codeSession?: { scope: string; row: PaymentItem };

  constructor() {
    super();
    this.lifetime.onDestroy(() => this.closeCheckout());
  }

  private canShowCode(row: PaymentItem): boolean {
    return row.managedByOrder === false && row.channel === "Precreate" && (row.status === "Pending" || row.status === "Paying") &&
      !!row.expireAt && Date.parse(row.expireAt) > Date.now();
  }

  private samePayment(row: PaymentItem, expected: PaymentItem): boolean {
    return !!row.id && !!row.clientSn && !!row.requestNo && row.id === expected.id && row.clientSn === expected.clientSn &&
      row.requestNo === expected.requestNo && row.amount === expected.amount && row.managedByOrder === false;
  }

  private async openCode(row: PaymentItem): Promise<void> {
    const scope = this.scope();
    if (!scope || !this.can(this.AppPermission.Payments_admin_processPayments) || !this.canShowCode(row) || this.attempts || this.checkout()) return;
    if (this.codeSession?.scope === scope && this.samePayment(this.codeSession.row, row)) return;
    const session = { scope, row };
    this.codeSession = session;
    const active = () => session === this.codeSession && scope === this.scope() && !this.lifetime.destroyed &&
      this.can(this.AppPermission.Payments_admin_processPayments);
    try {
      const payment = await geex.payments.loadPayment(row.clientSn);
      if (!active()) return;
      if (!payment?.codeUrl || !this.samePayment(payment, row) || !this.canShowCode(payment)) {
        this.msgSrv.warning(this.I18N.Payments.codeUnavailable);
        await this.refresh();
        return;
      }
      this.showCheckout(payment, scope);
      const dialog = this.mutation.openForm({
        nzTitle: this.I18N.Payments.showCode, nzContent: this.checkoutTpl(),
        nzOkText: this.I18N.Payments.sync, nzCancelText: this.I18N.Payments.closeCheckout,
        watch: this.checkoutWatch,
        submit: () => this.syncCheckout(),
      });
      dialog.afterClose.subscribe(() => {
        if (session !== this.codeSession) return;
        this.closeCheckout();
        void this.refreshTransactions(scope, false);
      });
    } catch {
      if (active()) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
    } finally {
      if (this.codeSession === session && !this.checkout()) this.codeSession = undefined;
    }
  }

  private readonly checkoutWatch = {
    types: ["Payment"],
    check: async (current: () => boolean) => {
      const displayed = this.checkout();
      if (!displayed || !this.checkoutScope) return;
      let payment: PaymentItem | null = null;
      try {
        payment = await geex.payments.loadPayment(displayed.clientSn);
      } finally {
        if (current() && this.checkout() === displayed) {
          this.showCheckout(payment && this.samePayment(payment, displayed) ? payment : { ...displayed, codeUrl: null }, this.checkoutScope);
        }
      }
    },
  };

  private showCheckout(payment: PaymentItem, scope: string): void {
    this.checkoutScope = scope;
    this.checkout.set(payment);
    this.recheckCheckout();
  }

  recheckCheckout(): void {
    clearTimeout(this.checkoutTimer);
    const payment = this.checkout();
    if (!payment?.codeUrl) return;
    if (!this.canShowCode(payment) || this.checkoutScope !== this.scope() || !this.can(this.AppPermission.Payments_admin_processPayments)) {
      this.checkout.set({ ...payment, codeUrl: null });
      return;
    }
    const remaining = Date.parse(payment.expireAt!) - Date.now();
    this.checkoutTimer = setTimeout(() => this.recheckCheckout(), Math.min(remaining, 2_147_483_647));
  }

  checkLink(event: Event, payment: PaymentItem): void {
    this.recheckCheckout();
    if (!payment.codeUrl || payment !== this.checkout()) event.preventDefault();
  }

  private closeCheckout(): void {
    this.codeSession = undefined;
    clearTimeout(this.checkoutTimer);
    this.checkout.set(null);
    this.checkoutScope = undefined;
  }

  private async syncCheckout(): Promise<boolean> {
    const displayed = this.checkout();
    const scope = this.checkoutScope;
    if (!displayed || !scope || scope !== this.scope() || !this.can(this.AppPermission.Payments_admin_processPayments)) return false;
    const payment = await this.mutation.run(() => geex.payments.syncPayment(displayed.clientSn), row => this.samePayment(row, displayed));
    if (!payment || this.lifetime.destroyed || this.checkout() !== displayed || this.scope() !== scope) return false;
    this.showCheckout(payment, scope);
    this.clearNotice();
    this.reportStatus(payment.status, false, "sync");
    return payment.status !== "Pending" && payment.status !== "Paying";
  }

  private reportStatus(status: string, refund: boolean, source: "create" | "sync") {
    const labels = this.I18N.Payments;
    switch (status) {
      case "Failed": case "Closed": case "Revoked":
        if (source === "sync") this.noticeId = this.msgSrv.error(refund ? labels.refundFailed : labels.paymentFailed).messageId;
        return "failed";
      case "Succeeded":
        this.noticeId = this.msgSrv.success(refund ? labels.refundSucceeded : labels.paymentSucceeded).messageId;
        break;
      case "ReviewRequired":
        this.noticeId = this.msgSrv.info(labels.reviewRequired).messageId;
        break;
      case "Pending": case "Paying": case "Processing":
        this.noticeId = this.msgSrv.info(refund ? labels.refundPending : labels.paymentPending).messageId;
        break;
      default:
        this.noticeId = this.msgSrv.error(this.I18N.Geex.mutation.unconfirmed).messageId;
        return "unconfirmed";
    }
    return "accepted";
  }

  private canCancel(item: PaymentItem): boolean {
    return item.managedByOrder === false && (item.status === "Pending" || item.status === "Paying") && typeof item.revision === "string";
  }

  private canReview(item: PaymentItem): boolean {
    return item.status === "ReviewRequired" && typeof item.revision === "string";
  }

  private async confirmPaymentAction(action: "closePayment" | "revokePayment" | "confirmPaymentReview", item: PaymentItem): Promise<void> {
    const scope = this.scope();
    const { id, clientSn, revision } = item;
    const review = action === "confirmPaymentReview";
    const permission = review ? this.AppPermission.Payments_mutation_confirmPaymentReview : this.AppPermission.Payments_admin_processPayments;
    const active = () => !this.lifetime.destroyed && this.scope() === scope && this.can(permission);
    if (!scope || !active() || !clientSn || this.checkout() || this.attempts) return;
    if (!(review ? this.canReview(item) : this.canCancel(item))) return;
    if (!this.data().some(row => row.id === id && row.clientSn === clientSn && row.revision === revision)) return;
    this.codeSession = undefined;
    const labels = this.I18N.Payments;
    const title = { closePayment: labels.confirmClose, revokePayment: labels.confirmRevoke, confirmPaymentReview: labels.confirmReview }[action];
    await this.reviewedOperation([item], async ([target]) => {
      if (!active()) return false;
      this.clearNotice();
      const payment = await this.mutation.run(() => geex.payments[action](clientSn, target.revision),
        row => row.id === target.id && row.clientSn === clientSn);
      return !!payment && active();
    }, { title, success: labels.actionSuccess });
  }

  async syncPayment(item: PaymentItem): Promise<void> {
    const { id, clientSn } = item;
    if (!this.can(this.AppPermission.Payments_admin_processPayments)) return;
    if (!id || !clientSn) return;
    this.clearNotice();
    const payment = await this.mutation.run(() => geex.payments.syncPayment(clientSn), row => row.id === id && row.clientSn === clientSn);
    if (!payment) return;
    this.reportStatus(payment.status, false, "sync");
    await this.refresh();
  }

  async runRefundSync(item: PaymentRefundItem): Promise<void> {
    if (!this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    const { id, clientSn, refundRequestNo } = item;
    if (!id || !clientSn || !refundRequestNo) return;
    this.clearNotice();
    const refund = await this.mutation.run(
      () => geex.payments.syncPaymentRefund(refundRequestNo, id),
      row => row.id === id && row.clientSn === clientSn && row.refundRequestNo === refundRequestNo,
    );
    if (!refund) return;
    this.reportStatus(refund.status, true, "sync");
    await this.refresh();
  }
}
