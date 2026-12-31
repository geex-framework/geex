import { Component, inject } from "@angular/core";
import { ModalHelper } from "@delon/theme";
import { NzButtonModule } from "ng-zorro-antd/button";
import { GEEX_I18N, Geex, GeexExceptionPageComponent, GeexStartupService } from "@geexcode/geex-angular";
import { TenantSwitcherComponent } from "@/modules/multi-tenant/components/tenant-switcher/tenant-switcher.component";

@Component({
  standalone: true,
  imports: [GeexExceptionPageComponent, NzButtonModule],
  template: `
    @if (tenants && !tenants.enabled()) {
      @let labels = I18N.Geex.exception;
      <geex-exception-page illustration="404" [heading]="labels.notFound" [description]="labels.notFoundHint">
        <a nz-button nzType="primary" href="/">{{ labels.home }}</a>
        <button type="button" nz-button (click)="recovery?.retry()">{{ labels.retry }}</button>
      </geex-exception-page>
    } @else if (recovery; as failed) {
      @let labels = I18N.Authentication.tenant.recovery;
      @let reason = labels[failed.issue];
      @let current = tenants?.selection();
      @let retryFirst = failed.issue === "unavailable" || !current;
      <geex-exception-page [illustration]="illustrations[failed.issue]" [heading]="reason.title" [description]="reason.hint">
        <div context class="tenants">
          <span>{{ labels.target }} <bdi>{{ failed.code || I18N.MultiTenant.switcher.host }}</bdi></span>
          @if (current) {
            <span>{{ labels.saved }} <bdi>{{ current.code || I18N.MultiTenant.switcher.host }}</bdi></span>
          }
        </div>
        @if (current) {
          <button type="button" nz-button [nzType]="retryFirst ? 'default' : 'primary'" (click)="change()">
            {{ labels.switch }}
          </button>
        }
        <button type="button" nz-button [nzType]="retryFirst ? 'primary' : 'default'" (click)="failed.retry()">
          {{ I18N.Geex.exception.retry }}
        </button>
      </geex-exception-page>
    }
  `,
  styles: `
    .tenants { display: flex; justify-content: center; flex-wrap: wrap; gap: 4px 24px; margin-top: 12px; }
    bdi { font-weight: 600; }
  `,
})
export class TenantRecoveryPage {
  readonly I18N = inject(GEEX_I18N);
  readonly recovery = inject(GeexStartupService).tenantRecovery;
  readonly tenants = inject(Geex).multiTenant;
  readonly illustrations = { invalid: "404", disabled: "403", unavailable: "500" } as const;
  private readonly dialogs = inject(ModalHelper);

  change(): void {
    TenantSwitcherComponent.open(this.dialogs);
  }
}
