import { GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { Component, OnInit, inject, signal } from "@angular/core";
import { CommonModule } from "@angular/common";
import { ActivatedRoute } from "@angular/router";
import { Apollo } from "apollo-angular";
import { mockWechatAuthorizeProfiles, type mockWechatAuthorizeProfilesResult } from "../graphql/operations.gql";
import { firstValueFrom } from "rxjs";
import { CONFIRM_MOCK_WECHAT_AUTHORIZATION, GET_MOCK_WECHAT_AUTHORIZATION_STATUS } from "@geexcode/geex-extensions-mocking";

type AuthorizeProfile = mockWechatAuthorizeProfilesResult["mockWechatAuthorizeProfiles"][number];

@Component({
  standalone: true,
  imports: [CommonModule],
  template: `
    <div style="padding:16px;font-family:sans-serif;max-width:480px;margin:0 auto">
      <h2>{{ I18N.Mocking.authorize.title }}</h2>
      @if (loading()) {
        <p>{{ I18N.Mocking.authorize.loading }}</p>
      }
      @if (error()) {
        <p style="color:red">{{ error() }}</p>
      }
      @if (done()) {
        <p style="color:green">{{ I18N.Mocking.authorize.confirmed }}</p>
      }
      @if (!done() && !loading()) {
        @for (p of profiles(); track p.id) {
          <button
            type="button"
            style="display:block;width:100%;margin:8px 0;padding:12px"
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
  private readonly apollo = inject(Apollo);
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

      await firstValueFrom(
        this.apollo.query({
          query: GET_MOCK_WECHAT_AUTHORIZATION_STATUS,
          variables: { token: this.token },
          fetchPolicy: "network-only",
        }),
      );

      const result = await firstValueFrom(
        this.apollo.query({
          query: mockWechatAuthorizeProfiles,
          variables: { token: this.token },
          fetchPolicy: "network-only",
        }),
      );

      const list = result.data?.mockWechatAuthorizeProfiles ?? [];
      this.profiles.set(list);
      if (!list.length) {
        this.error.set(this.I18N.Mocking.authorize.noProfiles);
      }
    } catch (err: any) {
      this.error.set(err?.message ?? this.I18N.Mocking.authorize.loadFailed);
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
