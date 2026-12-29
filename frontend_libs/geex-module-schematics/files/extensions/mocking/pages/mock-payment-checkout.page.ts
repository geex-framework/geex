import { GEEX_I18N, GeexMutation, SilentApollo } from "@geexcode/geex-angular";
import { Component, OnInit, inject, signal } from "@angular/core";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzAlertModule } from "ng-zorro-antd/alert";
import { CommonModule } from "@angular/common";
import { ActivatedRoute } from "@angular/router";
import { firstValueFrom } from "rxjs";
import { CONFIRM_MOCK_PAYMENT_TRANSACTION, GET_MOCK_PAYMENT_TRANSACTION, type MockPaymentTransaction } from "@geexcode/geex-extensions-mocking";

@Component({
  standalone: true,
  imports: [CommonModule, NzAlertModule, NzButtonModule],
  template: `
    <div style="padding:16px;font-family:sans-serif;max-width:480px;margin:0 auto">
      <h2>{{ I18N.Mocking.checkout.title }}</h2>
      @if (loading()) {
        <p>{{ I18N.Mocking.checkout.loading }}</p>
      }
      @if (error()) {
        <nz-alert nzType="warning" nzShowIcon [nzMessage]="error()" />
      }
      @if (tx(); as payment) {
        <p>{{ I18N.Mocking.checkout.order.replace('{value}', payment.clientSn) }}</p>
        <p>{{ I18N.Mocking.checkout.subject.replace('{value}', payment.subject) }}</p>
        <p>{{ I18N.Mocking.checkout.amount.replace('{value}', '' + payment.amount).replace('{currency}', payment.currency) }}</p>
        <p>{{ I18N.Mocking.checkout.status.replace('{value}', I18N.Mocking.checkout.states.get(payment.status, payment.status)) }}</p>
        @if (payment.status === "Paying") {
          <div style="display:flex;flex-direction:column;gap:8px">
            <button nz-button type="button" [disabled]="loading() || mutation.pending()" nzType="primary" (click)="confirm('Succeeded')">{{ I18N.Mocking.checkout.confirm }}</button>
            <button nz-button type="button" [disabled]="loading() || mutation.pending()" (click)="confirm('Failed')">{{ I18N.Mocking.checkout.fail }}</button>
            <button nz-button type="button" [disabled]="loading() || mutation.pending()" (click)="confirm('Closed')">{{ I18N.Mocking.checkout.cancel }}</button>
          </div>
        }
      }
    </div>
  `,
})
export class MockPaymentCheckoutPage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  private readonly route = inject(ActivatedRoute);
  private readonly apollo = inject(SilentApollo);
  readonly mutation = new GeexMutation();

  token = "";
  tx = signal<MockPaymentTransaction | null>(null);
  error = signal("");
  loading = signal(true);

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get("token") ?? "";
    void this.reload();
  }

  async reload(): Promise<void> {
    this.loading.set(true);
    this.error.set("");
    try {
      const result = await firstValueFrom(
        this.apollo.query({
          query: GET_MOCK_PAYMENT_TRANSACTION,
          variables: { token: this.token },
          fetchPolicy: "network-only",
          errorPolicy: "none",
        }),
      );
      this.tx.set(result.data?.mockPaymentTransaction ?? null);
      if (!this.tx()) this.error.set(this.I18N.Mocking.checkout.invalidToken);
    } catch {
      this.error.set(this.I18N.Mocking.checkout.invalidToken);
      this.tx.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async confirm(status: string): Promise<void> {
    if (this.loading() || this.mutation.pending() || this.tx()?.status !== "Paying") return;
    this.error.set("");
    try {
      const result = await this.mutation.run(
        CONFIRM_MOCK_PAYMENT_TRANSACTION,
        { request: { token: this.token, status } },
        data => data.confirmMockPaymentTransaction?.token === this.token,
      );
      await this.reload();
      if (!result && this.tx()?.status === "Paying") this.error.set(this.I18N.Mocking.checkout.failed);
    } catch {
      this.error.set(this.I18N.Mocking.checkout.failed);
    }
  }
}
