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

  get remember(): boolean {
    return !this.tab.getItem(tabOnly);
  }

  set remember(value: boolean) {
    if (value) this.tab.removeItem(tabOnly);
    else this.tab.setItem(tabOnly, "1");
  }

  private get active(): OAuthStorage {
    return this.remember ? this.persistent : this.tab;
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
