import { computed, Component, signal, TemplateRef, viewChild } from "@angular/core";
import { Validators } from "@angular/forms";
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
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent],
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
      width: 280,
      buttons: [
        {
          text: this.I18N.Payments.sync,
          acl: this.AppPermission.Payments_admin_processPayments,
          click: item => this.runPaymentAction("syncPayment", item),
        },
        {
          text: this.I18N.Payments.verify,
          acl: this.AppPermission.Payments_mutation_confirmPaymentReview,
          iif: item => item.status === "ReviewRequired",
          pop: { title: this.I18N.Payments.confirmReview },
          click: item => this.runPaymentAction("confirmPaymentReview", item),
        },
        {
          text: this.I18N.Payments.close,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => !item.managedByOrder && (item.status === "Pending" || item.status === "Paying"),
          pop: { title: this.I18N.Payments.confirmClose },
          click: item => this.runPaymentAction("closePayment", item),
        },
        {
          text: this.I18N.Payments.revoke,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => !item.managedByOrder && (item.status === "Pending" || item.status === "Paying"),
          pop: { title: this.I18N.Payments.confirmRevoke },
          click: item => this.runPaymentAction("revokePayment", item),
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
      width: 144,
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

  openCreatePayment(): void {
    if (!this.can(this.AppPermission.Payments_admin_processPayments)) return;
    this.createPaymentForm.reset({ amount: 0, subject: "", businessOrderId: "" });
    this.openAttempt("payment", async requestNo => {
      const { amount, subject, businessOrderId } = this.createPaymentForm.getRawValue();
      const created = await this.mutation.run(
        () => geex.payments.createPayment({
          requestNo, amount, subject: subject.trim(), businessOrderId: businessOrderId.trim() || undefined,
        }),
        result => !!result.payment.id && result.payment.requestNo === requestNo && !!result.payment.status,
      );
      return created?.payment.status;
    });
  }

  readonly reviewedPayment = signal<PaymentItem | null>(null);

  readonly checkingBalance = signal(false);
  private staleBalance = false;

  clearBalance(): void {
    this.reviewedPayment.set(null);
    this.staleBalance = false;
    this.createRefundForm.controls.amount.reset(0);
  }

  async reviewBalance(): Promise<void> {
    const { clientSn } = this.createRefundForm.getRawValue();
    if (!clientSn.trim() || this.checkingBalance() || !this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    const requestNo = this.requestNo();
    this.checkingBalance.set(true);
    try {
      if ((this.staleBalance || this.reviewedPayment()) && !await this.mutation.confirmRefresh()) return;
      const payment = await geex.payments.loadPayment(clientSn.trim());
      if (this.requestNo() !== requestNo || clientSn !== this.createRefundForm.controls.clientSn.value) return;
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

  openCreateRefund(): void {
    if (!this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    this.createRefundForm.reset({ clientSn: "", amount: 0 });
    this.clearBalance();
    this.openAttempt("refund", async refundRequestNo => {
      if (this.checkingBalance()) return;
      const { clientSn, amount } = this.createRefundForm.getRawValue();
      const reviewed = this.reviewedPayment();
      if (this.staleBalance || !reviewed || reviewed.clientSn !== clientSn.trim()) {
        await this.reviewBalance();
        return;
      }
      if (reviewed.remainingRefundableAmount === 0) return;
      const created = await this.mutation.run(
        () => geex.payments.createPaymentRefund({ refundRequestNo, clientSn: reviewed.clientSn, revision: reviewed.revision, amount }),
        refund => !!refund.id && refund.refundRequestNo === refundRequestNo && !!refund.status,
      );
      if (this.mutation.conflicted) {
        this.staleBalance = true;
        await this.reviewBalance();
        return;
      }
      if (created?.status === "Failed") this.reviewedPayment.set(null);
      return created?.status;
    });
  }

  private openAttempt(kind: "payment" | "refund", send: (no: string) => Promise<string | undefined>) {
    const refund = kind === "refund";
    const permission = refund ? this.AppPermission.Payments_admin_processRefunds : this.AppPermission.Payments_admin_processPayments;
    const nextNumber = () => refund
      ? Array.from(crypto.getRandomValues(new Uint8Array(10)), byte => byte.toString(16).padStart(2, "0")).join("")
      : crypto.randomUUID();
    const submitText = () => refund ? this.I18N.Payments.createRefund : this.I18N.Payments.createPayment;
    this.clearNotice();
    this.requestNo.set(nextNumber());
    this.failedRequestNo.set("");
    const dialog = this.mutation.openForm({
      nzTitle: refund ? this.I18N.Payments.createRefundModalTitle : this.I18N.Payments.createPaymentModalTitle,
      nzContent: refund ? this.createRefundTpl() : this.createPaymentTpl(),
      nzOkText: submitText(),
      form: refund ? this.createRefundForm : this.createPaymentForm,
      submit: async (): Promise<boolean> => {
        if (!this.can(permission)) return false;
        if (this.failedRequestNo()) {
          this.requestNo.set(nextNumber());
          this.failedRequestNo.set("");
          dialog.updateConfig({ nzOkText: submitText() });
        }
        const status = await send(this.requestNo());
        if (!status) return false;
        const outcome = this.reportStatus(status, refund, "create");
        if (outcome === "failed") {
          this.failedRequestNo.set(this.requestNo());
          dialog.updateConfig({ nzOkText: this.I18N.Payments.newAttempt });
        }
        return outcome === "accepted";
      },
      afterSuccess: async () => {
        if (this.params().refund !== refund) await this.onTabChange(refund ? 1 : 0);
        else await this.refresh();
      },
    });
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

  async runPaymentAction(action: "closePayment" | "revokePayment" | "syncPayment" | "confirmPaymentReview", item: PaymentItem): Promise<void> {
    if (item.managedByOrder && (action === "closePayment" || action === "revokePayment")) return;
    const { id, clientSn } = item;
    const permission = action === "confirmPaymentReview"
      ? this.AppPermission.Payments_mutation_confirmPaymentReview
      : this.AppPermission.Payments_admin_processPayments;
    if (!this.can(permission)) return;
    if (!id || !clientSn) return;
    this.clearNotice();
    const payment = await this.mutation.run(() => geex.payments[action](clientSn), row => row.id === id && row.clientSn === clientSn);
    if (!payment) return;
    if (action === "syncPayment") this.reportStatus(payment.status, false, "sync");
    else this.noticeId = this.msgSrv.success(this.I18N.Payments.actionSuccess).messageId;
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
