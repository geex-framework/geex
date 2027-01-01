import { Component, inject, signal } from "@angular/core";
import type { ModalHelper } from "@delon/theme";
import type { TenantIssue } from "@geexcode/geex-extensions-multi-tenant";
import { Geex, GEEX_I18N, GeexStartupService, ModalComponentBase } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-tenant-switcher",
  templateUrl: "./tenant-switcher.component.html",
  standalone: true,
  imports: [SharedModule],
})
export class TenantSwitcherComponent extends ModalComponentBase {
  readonly I18N = inject(GEEX_I18N);
  private readonly geex = inject(Geex);
  private readonly startup = inject(GeexStartupService, { optional: true });
  readonly checking = signal(false);
  readonly issue = signal<TenantIssue | undefined>(undefined);
  tenantCode = this.geex.multiTenant.selection().code;

  static open(dialogs: ModalHelper): void {
    dialogs.create(TenantSwitcherComponent, {}, TenantSwitcherComponent.formOptions).subscribe();
  }

  constructor() {
    super();
    this.configureForm({
      title: this.I18N.MultiTenant.switcher.title,
      saveText: this.I18N.Common.action.confirm,
      dirty: () => false,
      saving: this.checking,
      disabled: () => false,
      save: async () => {
        if (this.checking()) return;
        this.checking.set(true);
        this.issue.set(undefined);
        try {
          const result = await this.geex.multiTenant.switchTenant(this.tenantCode.trim());
          if (result === "applied") {
            this.startup?.tenantRecovery?.finish();
            location.reload();
          } else if (result !== "superseded") this.issue.set(result);
        } catch {
          this.issue.set("unavailable");
        } finally {
          this.checking.set(false);
        }
      },
    });
  }
}
