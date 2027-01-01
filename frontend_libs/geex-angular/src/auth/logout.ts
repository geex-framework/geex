import { GEEX_I18N } from "../delon/tokens";
import { inject, Injectable } from "@angular/core";
import { Router } from "@angular/router";
import { OAuthService } from "angular-oauth2-oidc";
import { Apollo } from "apollo-angular";
import gql from "graphql-tag";
import type { DocumentNode } from "graphql";
import { firstValueFrom } from "rxjs";

import { ACLService } from "@delon/acl";
import { SettingsService } from "@delon/theme";

import { GEEX_AFTER_LOGIN_NAVIGATE, GEEX_LOGIN_PATH } from "../http/tokens";
import { GEEX_CANCEL_AUTHENTICATION_DOCUMENT } from "./tokens";

export const cancelAuthenticationMutation = gql`
  mutation cancelAuthenticate {
    cancelAuthentication
  }
` as DocumentNode;

@Injectable({ providedIn: "root" })
export class GeexAuthLogout {
  private readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly oauth = inject(OAuthService);
  private readonly settings = inject(SettingsService);
  private readonly acl = inject(ACLService);
  private readonly router = inject(Router);
  private readonly loginPath = inject(GEEX_LOGIN_PATH);
  private readonly afterLoginNavigate = inject(GEEX_AFTER_LOGIN_NAVIGATE);
  private readonly cancelDocument = inject(GEEX_CANCEL_AUTHENTICATION_DOCUMENT, { optional: true });

  async logout(): Promise<void> {
    const mutation = this.cancelDocument ?? cancelAuthenticationMutation;
    const result = await firstValueFrom(this.apollo.mutate<{ cancelAuthentication: boolean }>({ mutation, errorPolicy: "none" }));
    if (result.data?.cancelAuthentication !== true) throw new Error(this.I18N.Geex.session.logoutFailed);
    await this.finishLogout();
  }

  /** Complete local and OIDC sign-out after the server has already revoked this session. */
  async finishLogout(): Promise<void> {
    this.settings.setUser({});
    this.acl.set({});
    this.oauth.logOut({ client_id: this.oauth.clientId });
    // With an end-session endpoint, the issuer redirects to the registered login page.
    if (this.oauth.logoutUrl) return;
    await this.router.navigateByUrl(this.loginPath);
    this.afterLoginNavigate();
  }
}
