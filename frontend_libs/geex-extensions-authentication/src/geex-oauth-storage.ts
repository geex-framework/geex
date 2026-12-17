import type { OAuthStorage } from "angular-oauth2-oidc";

const tabOnly = "geex.authentication.tabOnly";

/** Keep the PKCE verifier, callback state and tokens in the same storage across full-page redirects. */
export class GeexOAuthStorage implements OAuthStorage {
  private readonly persistent: OAuthStorage;
  private readonly tab: OAuthStorage;

  constructor(persistent: OAuthStorage, tab: OAuthStorage) {
    this.persistent = persistent;
    this.tab = tab;
  }

  loginParameters(remember: boolean, accessToken?: string): Record<string, string> {
    const params: Record<string, string> = {};
    if (accessToken) params["access_token"] = accessToken;
    if (remember) {
      this.tab.removeItem(tabOnly);
    } else {
      this.tab.setItem(tabOnly, "1");
      params["geex_tab_only"] = "1";
    }
    return params;
  }

  private get active(): OAuthStorage {
    return this.tab.getItem(tabOnly) ? this.tab : this.persistent;
  }

  getItem(key: string): string | null {
    return this.active.getItem(key);
  }

  setItem(key: string, value: string): void {
    this.active.setItem(key, value);
  }

  removeItem(key: string): void {
    this.active.removeItem(key);
  }
}
