import { computed, Component, TemplateRef, viewChild } from "@angular/core";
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
          click: item => this.runPaymentAction("syncPayment", item.clientSn),
        },
        {
          text: this.I18N.Payments.verify,
          acl: this.AppPermission.Payments_mutation_confirmPaymentReview,
          iif: item => item.status === "ReviewRequired",
          pop: { title: this.I18N.Payments.confirmReview },
          click: item => this.runPaymentAction("confirmPaymentReview", item.clientSn),
        },
        {
          text: this.I18N.Payments.close,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => item.status === "Pending" || item.status === "Paying",
          pop: { title: this.I18N.Payments.confirmClose },
          click: item => this.runPaymentAction("closePayment", item.clientSn),
        },
        {
          text: this.I18N.Payments.revoke,
          acl: this.AppPermission.Payments_admin_processPayments,
          iif: item => item.status === "Pending" || item.status === "Paying",
          pop: { title: this.I18N.Payments.confirmRevoke },
          click: item => this.runPaymentAction("revokePayment", item.clientSn),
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
          click: item => this.runRefundSync(item.refundRequestNo),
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
    const page = params.refund
      ? await geex.payments.loadPaymentRefunds(variables)
      : await geex.payments.loadPayments({ ...variables, reviewOnly: params.reviewOnly });
    return page;
  }

  async onTabChange(index: number) {
    const { refund, pi, ps, otherPi, otherPs } = this.params();
    if (refund === (index === 1)) return;
    this.paramsForm.patchValue({ refund: !refund, pi: otherPi, ps: otherPs, otherPi: pi, otherPs: ps });
    await this.refresh();
  }

  openCreatePayment(): void {
    if (!this.can(this.AppPermission.Payments_admin_processPayments)) return;
    const requestNo = crypto.randomUUID();
    this.createPaymentForm.reset({ amount: 0, subject: "", businessOrderId: "" });
    this.mutation.openForm({
      nzTitle: this.I18N.Payments.createPaymentModalTitle,
      nzContent: this.createPaymentTpl(),
      form: this.createPaymentForm,
      submit: async () => {
        if (!this.can(this.AppPermission.Payments_admin_processPayments)) return false;
        const { amount, subject, businessOrderId } = this.createPaymentForm.getRawValue();
        if (!(await this.mutation.run(
          () => geex.payments.createPayment({
            requestNo,
            amount,
            subject: subject.trim(),
            businessOrderId: businessOrderId.trim() || undefined,
          }),
          created => !!created.payment.id,
        ))) return false;
        this.msgSrv.success(this.I18N.Payments.createPaymentSuccess);
        if (this.params().refund) await this.onTabChange(0);
        else await this.refresh();
        return true;
      },
    });
  }

  openCreateRefund(): void {
    if (!this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    const refundRequestNo = Array.from(crypto.getRandomValues(new Uint8Array(10)), byte => byte.toString(16).padStart(2, "0")).join("");
    this.createRefundForm.reset({ clientSn: "", amount: 0 });
    this.mutation.openForm({
      nzTitle: this.I18N.Payments.createRefundModalTitle,
      nzContent: this.createRefundTpl(),
      form: this.createRefundForm,
      submit: async () => {
        if (!this.can(this.AppPermission.Payments_admin_processRefunds)) return false;
        const { clientSn, amount } = this.createRefundForm.getRawValue();
        if (!(await this.mutation.run(
          () => geex.payments.createPaymentRefund({ refundRequestNo, clientSn: clientSn.trim(), amount }),
          refund => !!refund.id,
        ))) return false;
        this.msgSrv.success(this.I18N.Payments.createRefundSuccess);
        if (this.params().refund) await this.refresh();
        else await this.onTabChange(1);
        return true;
      },
    });
  }

  async runPaymentAction(action: "closePayment" | "revokePayment" | "syncPayment" | "confirmPaymentReview", clientSn: string): Promise<void> {
    const permission = action === "confirmPaymentReview"
      ? this.AppPermission.Payments_mutation_confirmPaymentReview
      : this.AppPermission.Payments_admin_processPayments;
    if (!this.can(permission)) return;
    if (!clientSn || !await this.mutation.run(() => geex.payments[action](clientSn), payment => !!payment.id)) return;
    this.msgSrv.success(this.I18N.Payments.actionSuccess);
    await this.refresh();
  }

  async runRefundSync(refundRequestNo: string): Promise<void> {
    if (!this.can(this.AppPermission.Payments_admin_processRefunds)) return;
    if (!refundRequestNo || !await this.mutation.run(
      () => geex.payments.syncPaymentRefund(refundRequestNo), refund => !!refund.id,
    )) return;
    this.msgSrv.success(this.I18N.Payments.actionSuccess);
    await this.refresh();
  }
}
