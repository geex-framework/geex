import { Component, inject } from "@angular/core";
import { RouterLink, type Routes } from "@angular/router";
import { OAuthService } from "angular-oauth2-oidc";
import { NzButtonModule } from "ng-zorro-antd/button";
import { Geex } from "../../geex";
import { GeexStartupService } from "../../startup/geex-startup.service";
import { GEEX_EXCEPTION_403_PROFILE_LABEL, GEEX_EXCEPTION_403_PROFILE_PATH } from "../../tokens/exception.tokens";
import { GeexExceptionPageComponent } from "../layout/exception-page.component";
import { GEEX_I18N } from "../tokens";

@Component({
  imports: [GeexExceptionPageComponent, NzButtonModule, RouterLink],
  template: `
    <geex-exception-page illustration="403" [heading]="labels.forbidden" [description]="labels.forbiddenHint">
      @if (signedIn) {
        <a nz-button nzType="primary" [routerLink]="profilePath">{{ profileLabel ?? labels.profile }}</a>
      }
      <button type="button" nz-button [nzType]="signedIn ? 'default' : 'primary'" (click)="oauth.logOut()">
        {{ labels.switchAccount }}
      </button>
    </geex-exception-page>
  `,
})
class ForbiddenPage {
  protected readonly oauth = inject(OAuthService);
  protected readonly signedIn = this.oauth.hasValidAccessToken() && inject(Geex).authentication?.user() != null;
  protected readonly profilePath = inject(GEEX_EXCEPTION_403_PROFILE_PATH);
  protected readonly profileLabel = inject(GEEX_EXCEPTION_403_PROFILE_LABEL, { optional: true });
  private readonly i18n = inject(GEEX_I18N);
  protected get labels() { return this.i18n.Geex.exception; }
}

@Component({
  imports: [GeexExceptionPageComponent, NzButtonModule, RouterLink],
  template: `
    <geex-exception-page illustration="404" [heading]="labels.notFound" [description]="labels.notFoundHint">
      <a nz-button nzType="primary" routerLink="/">{{ labels.home }}</a>
    </geex-exception-page>
  `,
})
class NotFoundPage {
  private readonly i18n = inject(GEEX_I18N);
  protected get labels() { return this.i18n.Geex.exception; }
}

@Component({
  imports: [GeexExceptionPageComponent, NzButtonModule],
  template: `
    <geex-exception-page illustration="500" [heading]="labels.serverError" [description]="labels.serverErrorHint">
      @if (retryUrl) {
        <button type="button" nz-button nzType="primary" (click)="retry(retryUrl)">{{ labels.retry }}</button>
      }
      <a nz-button [nzType]="retryUrl ? 'default' : 'primary'" href="/">{{ labels.home }}</a>
    </geex-exception-page>
  `,
})
class ServerErrorPage {
  private readonly i18n = inject(GEEX_I18N);
  protected get labels() { return this.i18n.Geex.exception; }
  protected readonly retryUrl = inject(GeexStartupService).startupRetryUrl;

  // The failure may precede session initialization. Both actions need a fresh bootstrap.
  protected retry(target: string): void {
    location.replace(target);
  }
}

export const geexExceptionRoutes: Routes = [
  { path: "403", component: ForbiddenPage },
  { path: "404", component: NotFoundPage },
  { path: "500", component: ServerErrorPage },
];
