import { inject, Injectable } from "@angular/core";
import { OAuthService } from "angular-oauth2-oidc";
import { GeexOAuthStorage } from "./oauth-storage";

@Injectable({ providedIn: "root" })
export class GeexAuthLogin {
  private readonly oauth = inject(OAuthService);
  private readonly storage = inject(GeexOAuthStorage, { optional: true });

  /** Choose the storage scope before the OAuth client creates its nonce and PKCE verifier. */
  start(returnUrl: string, { token, remember }: { token?: string; remember?: boolean } = {}): void {
    // An automatic challenge can return to a still-valid private session when the issuer has no SSO cookie.
    if (remember === undefined) {
      remember = !token && this.storage && this.oauth.hasValidAccessToken() ? this.storage.remember : true;
    }
    const params: Record<string, string> = {};
    if (token) params["access_token"] = token;
    if (!remember) {
      if (!this.storage) throw new Error("Tab-only login requires provideGeexAuthentication().");
      params["geex_tab_only"] = "1";
    }
    if (this.storage) this.storage.remember = remember;
    this.oauth.initCodeFlow(returnUrl, params);
  }
}
