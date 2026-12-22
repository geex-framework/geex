import { Component, inject } from "@angular/core";
import { ModalHelper } from "@delon/theme";
import { geex, GEEX_I18N } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { TenantSwitcherComponent } from "@/modules/multi-tenant/components/tenant-switcher/tenant-switcher.component";

@Component({
  selector: "app-tenant-selection",
  standalone: true,
  imports: [SharedModule],
  template: `
    @if (module?.selection(); as state) {
      <div class="tenant-info">
        <div class="tenant-display">
          <span class="tenant-label">{{ I18N.Authentication.tenant.label }}</span>
          <span class="tenant-code">{{ state.code || labels.host }}</span>
        </div>
        <button nz-button type="button" nzType="text" (click)="change()" class="tenant-switch">
          <i nz-icon nzType="swap" nzTheme="outline"></i>{{ I18N.Authentication.tenant.switch }}
        </button>
      </div>
      @if (state.status !== "active" && state.status !== "host" && state.status !== "checking") {
        <div role="alert">
          {{ labels[state.status] }}
          <button type="button" nz-button nzType="link" (click)="module.init(true)">{{ I18N.Geex.refresh }}</button>
        </div>
      }
    }
  `,
})
export class TenantSelectionComponent {
  readonly module = geex?.multiTenant;
  readonly I18N = inject(GEEX_I18N);
  get labels() { return this.I18N.MultiTenant.switcher; }
  private readonly dialogs = inject(ModalHelper);

  change(): void {
    this.dialogs.create(TenantSwitcherComponent, {}, TenantSwitcherComponent.formOptions).subscribe();
  }
}
