import { GEEX_I18N, GeexMutation, SilentApollo } from "@geexcode/geex-angular";
import { Component, OnInit, inject, signal } from "@angular/core";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzAlertModule } from "ng-zorro-antd/alert";
import { CommonModule } from "@angular/common";
import { ActivatedRoute } from "@angular/router";
import { mockWechatAuthorizeProfiles, type mockWechatAuthorizeProfilesResult } from "../graphql/operations.gql";
import { firstValueFrom } from "rxjs";
import { CONFIRM_MOCK_WECHAT_AUTHORIZATION, GET_MOCK_WECHAT_AUTHORIZATION_STATUS } from "@geexcode/geex-extensions-mocking";

type AuthorizeProfile = mockWechatAuthorizeProfilesResult["mockWechatAuthorizeProfiles"][number];

@Component({
  standalone: true,
  imports: [CommonModule, NzAlertModule, NzButtonModule],
  template: `
    <div style="padding:16px;font-family:sans-serif;max-width:480px;margin:0 auto">
      <h2>{{ I18N.Mocking.authorize.title }}</h2>
      @if (loading()) {
        <p>{{ I18N.Mocking.authorize.loading }}</p>
      }
      @if (error()) {
        <nz-alert nzType="warning" nzShowIcon [nzMessage]="error()" />
      }
      @if (done()) {
        <nz-alert nzType="success" nzShowIcon [nzMessage]="I18N.Mocking.authorize.confirmed" />
      }
      @if (!done() && !loading()) {
        @for (p of profiles(); track p.id) {
          <button
            type="button"
            nz-button nzBlock class="mt-sm" [disabled]="mutation.pending()"
            (click)="confirm(p.id)"
          >
            {{ p.nickname }} ({{ p.openId }})
          </button>
        }
      }
    </div>
  `,
})
export class MockWechatAuthorizePage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  private readonly route = inject(ActivatedRoute);
  private readonly apollo = inject(SilentApollo);
  readonly mutation = new GeexMutation();

  token = "";
  profiles = signal<AuthorizeProfile[]>([]);
  error = signal("");
  done = signal(false);
  loading = signal(true);

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get("token") ?? "";
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set("");
    try {
      if (!this.token) {
        this.error.set(this.I18N.Mocking.authorize.noToken);
        return;
      }

      const session = await firstValueFrom(
        this.apollo.query({
          query: GET_MOCK_WECHAT_AUTHORIZATION_STATUS,
          variables: { token: this.token },
          fetchPolicy: "network-only",
          errorPolicy: "none",
        }),
      );

      if (!session.data?.mockWechatAuthorizationStatus) {
        this.error.set(this.I18N.Mocking.authorize.loadFailed);
        return;
      }
      const result = await firstValueFrom(
        this.apollo.query({
          query: mockWechatAuthorizeProfiles,
          variables: { token: this.token },
          fetchPolicy: "network-only",
          errorPolicy: "none",
        }),
      );

      const list = result.data?.mockWechatAuthorizeProfiles ?? [];
      this.profiles.set(list);
      if (!list.length) {
        this.error.set(this.I18N.Mocking.authorize.noProfiles);
      }
    } catch {
      this.error.set(this.I18N.Mocking.authorize.loadFailed);
      this.profiles.set([]);
    } finally {
      this.loading.set(false);
    }
  }

  async confirm(profileId: string): Promise<void> {
    this.error.set("");
    try {
      const result = await this.mutation.run(
        CONFIRM_MOCK_WECHAT_AUTHORIZATION,
        { request: { token: this.token, profileId } },
        data => data.confirmMockWechatAuthorization?.token === this.token,
      );
      if (!result) return;
      this.done.set(true);
    } catch (err: any) {
      this.error.set(err?.message ?? this.I18N.Mocking.authorize.failed);
    }
  }
}
