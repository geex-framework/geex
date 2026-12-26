import type { STColumn } from "@delon/abc/st";
import { GeexListSelection, ListPageLayoutComponent } from "@geexcode/geex-angular";
import { Component, computed, OnInit, TemplateRef, inject, signal, viewChild } from "@angular/core";
import { FormBuilder, ReactiveFormsModule, Validators } from "@angular/forms";
import { Apollo } from "apollo-angular";
import { createMockWechatProfile } from "../graphql/operations.gql";
import { firstValueFrom } from "rxjs";
import { MOCK_WECHAT_PROFILES, type MockWechatProfile } from "@geexcode/geex-extensions-mocking";
import { GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

@Component({
  standalone: true,
  imports: [ListPageLayoutComponent, SharedModule, ReactiveFormsModule],
  template: `
    <list-page-layout [title]="I18N.Mocking.wechat.title" [loading]="loading()" (refresh)="reload()"
      [selection]="selection" [data]="profiles()" [total]="profiles().length" [columns]="columns()"
      [page]="{ front: true, show: true, total: I18N.Geex.pagination }">
      <ng-template #headerAction>
        <button nz-button nzType="primary" type="button" (click)="create()">
          <i nz-icon nzType="plus"></i>{{ I18N.Mocking.wechat.create }}
        </button>
      </ng-template>
      <ng-container listNotice>
        @if (error()) { <nz-alert nzType="error" [nzMessage]="error()" class="mb-sm" /> }
      </ng-container>
    </list-page-layout>
    <ng-template #newProfile>
      <form nz-form [formGroup]="profileForm">
        <nz-form-item>
          <nz-form-label nzRequired>{{ I18N.Mocking.wechat.openId }}</nz-form-label>
          <nz-form-control>
            <input nz-input formControlName="openId" [placeholder]="I18N.Mocking.wechat.openId" required />
          </nz-form-control>
        </nz-form-item>
        <nz-form-item>
          <nz-form-label nzRequired>{{ I18N.Mocking.wechat.nickname }}</nz-form-label>
          <nz-form-control>
            <input nz-input formControlName="nickname" [placeholder]="I18N.Mocking.wechat.nickname" required />
          </nz-form-control>
        </nz-form-item>
        <nz-form-item>
          <nz-form-label>{{ I18N.Mocking.wechat.unionId }}</nz-form-label>
          <nz-form-control>
            <input nz-input formControlName="unionId" [placeholder]="I18N.Mocking.wechat.unionId" />
          </nz-form-control>
        </nz-form-item>
      </form>
    </ng-template>
  `,
})
export class MockingWechatProfilesPage implements OnInit {
  I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  readonly mutation = new GeexMutation();

  readonly selection = new GeexListSelection<MockWechatProfile>();
  readonly columns = computed<STColumn<MockWechatProfile>[]>(() => [
    { title: this.I18N.Mocking.wechat.openId, index: "openId", width: 268, fixed: "left" },
    { title: this.I18N.Mocking.wechat.nickname, index: "nickname", width: 172 },
    { title: this.I18N.Mocking.wechat.unionId, index: "unionId", width: 268 },
    { title: this.I18N.Mocking.wechat.enabled, index: "enabled", type: "yn" },
  ]);
  profiles = signal<MockWechatProfile[]>([]);
  loading = signal(false);
  error = signal("");
  private readonly newProfile = viewChild.required<TemplateRef<void>>("newProfile");
  readonly profileForm = inject(FormBuilder).nonNullable.group({
    openId: ["", [Validators.required, Validators.pattern(/\S/)]],
    nickname: ["", [Validators.required, Validators.pattern(/\S/)]],
    unionId: [""],
  });

  ngOnInit(): void {
    void this.reload();
  }

  async reload(): Promise<void> {
    this.selection.clear();
    this.loading.set(true);
    this.error.set("");
    try {
      const result = await firstValueFrom(
        this.apollo.query({
          query: MOCK_WECHAT_PROFILES,
          fetchPolicy: "network-only",
        }),
      );
      this.profiles.set(result.data?.mockWechatProfiles ?? []);
    } catch (err: any) {
      this.error.set(err?.message ?? this.I18N.Mocking.wechat.loadFailed);
      this.profiles.set([]);
    } finally {
      this.loading.set(false);
    }
  }

  create(): void {
    this.profileForm.reset();
    this.mutation.openForm({
      nzTitle: this.I18N.Mocking.wechat.createTitle,
      nzOkText: this.I18N.Mocking.wechat.create,
      nzContent: this.newProfile(),
      form: this.profileForm,
      submit: async () => {
        const { openId, nickname, unionId } = this.profileForm.getRawValue();
        const result = await this.mutation.run(
          createMockWechatProfile,
          { request: { openId: openId.trim(), nickname: nickname.trim(), unionId: unionId.trim() || null, enabled: true } },
          data => !!data.createMockWechatProfile?.id,
        );
        if (!result) return false;
        await this.reload();
        return true;
      },
    });
  }
}
