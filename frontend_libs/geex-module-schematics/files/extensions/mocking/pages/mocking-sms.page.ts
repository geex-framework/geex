import type { STColumn } from "@delon/abc/st";
import { GeexFilterBarComponent, GeexListSelection, ListPageLayoutComponent } from "@geexcode/geex-angular";
import { Component, computed, OnInit, inject, signal } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { Apollo } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { DELETE_MOCK_SMS_MESSAGES, MOCK_SMS_MESSAGES, type MockSmsMessage } from "@geexcode/geex-extensions-mocking";
import { GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

@Component({
  standalone: true,
  imports: [GeexFilterBarComponent, ListPageLayoutComponent, SharedModule, FormsModule],
  template: `
    <list-page-layout [title]="I18N.Mocking.sms.title" [loading]="loading()" (refresh)="reload()"
      [selection]="selection" [data]="messages()" [total]="messages().length" [columns]="columns()"
      [pi]="pi" [ps]="ps" (tableChange)="pi = $event.pi; ps = $event.ps"
      [page]="{ front: true, show: true, total: I18N.Geex.pagination }">
      <form filters nz-form nzLayout="inline" (ngSubmit)="search(phoneNumber)">
        <geex-filter-bar (resetFilters)="search('')">
          <nz-form-item>
            <nz-form-label>{{ I18N.Mocking.sms.phone }}</nz-form-label>
            <nz-form-control>
              <input nz-input [(ngModel)]="phoneNumber" name="phoneNumber" [placeholder]="I18N.Mocking.sms.phoneFilter" />
            </nz-form-control>
          </nz-form-item>
        </geex-filter-bar>
      </form>
      <button selectedActions nz-button nzType="link" nzSize="small" nzDanger type="button"
        [disabled]="!selection.rows().length" [nzLoading]="mutation.pending()" (click)="batchDelete()">
        <i nz-icon nzType="delete"></i>{{ I18N.Common.action.delete }}
      </button>
      <ng-container listNotice>
        @if (error()) { <nz-alert nzType="error" [nzMessage]="error()" class="mb-sm" /> }
      </ng-container>
    </list-page-layout>
  `,
})
export class MockingSmsPage implements OnInit {
  I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  readonly mutation = new GeexMutation();

  messages = signal<MockSmsMessage[]>([]);
  loading = signal(false);
  error = signal("");
  phoneNumber = "";
  private appliedPhone = "";
  private request = 0;
  pi = 1;
  ps = 10;
  readonly selection = new GeexListSelection<MockSmsMessage>();
  readonly columns = computed<STColumn<MockSmsMessage>[]>(() => [
    { title: this.I18N.Mocking.sms.phone, index: "phoneNumber", width: 136, fixed: "left", className: "text-center" },
    { title: this.I18N.Mocking.sms.params, width: 300, format: row => JSON.stringify(row.templateParams ?? null) },
    { title: this.I18N.Mocking.sms.captcha, index: "captchaCandidate", width: 104, className: "text-center" },
    { title: this.I18N.Mocking.sms.success, index: "success", type: "yn" },
    { title: this.I18N.Mocking.sms.sentAt, index: "sentAt", type: "date" },
    { title: this.I18N.Common.list.actions, buttons: [
      { text: this.I18N.Common.action.copy, click: row => this.copy(row.captchaCandidate) },
    ] },
  ]);

  search(phone: string): void {
    this.appliedPhone = this.phoneNumber = phone.trim();
    this.pi = 1;
    void this.reload();
  }

  ngOnInit(): void {
    void this.reload();
  }

  async reload(): Promise<void> {
    const request = ++this.request;
    this.selection.clear();
    this.loading.set(true);
    this.error.set("");
    try {
      const result = await firstValueFrom(
        this.apollo.query({
          query: MOCK_SMS_MESSAGES,
          variables: { phoneNumber: this.appliedPhone || null },
          fetchPolicy: "network-only",
        }),
      );
      if (request !== this.request) return;
      this.messages.set(result.data?.mockSmsMessages ?? []);
    } catch (err: any) {
      if (request !== this.request) return;
      this.error.set(err?.message ?? this.I18N.Mocking.sms.loadFailed);
      this.messages.set([]);
    } finally {
      if (request === this.request) this.loading.set(false);
    }
  }

  async batchDelete(): Promise<void> {
    const labels = this.I18N.Geex;
    const rows = this.selection.rows();
    const title = this.I18N.Mocking.sms.confirmDelete + " (" + this.selection.summary(labels) + ")";
    if (await this.mutation.confirmBatch("delete", rows, DELETE_MOCK_SMS_MESSAGES, data => data.deleteMockSmsMessages === true, title)) {
      this.pi = 1;
      await this.reload();
    }
  }

  copy(value?: string | null): void {
    if (!value) return;
    void navigator.clipboard.writeText(value);
  }
}
