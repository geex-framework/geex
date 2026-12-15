import { Component, inject } from "@angular/core";
import { Geex, GEEX_I18N, ModalComponentBase } from "@geexcode/geex-angular";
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
  tenantCode = "";

  constructor() {
    super();
    this.configureForm({
      title: this.I18N.MultiTenant.switcher.title,
      saveText: this.I18N.Common.action.confirm,
      dirty: () => false,
      saving: () => false,
      disabled: () => false,
      save: async () => {
        this.geex.multiTenant.switchTenant(this.tenantCode);
        location.reload();
      },
    });
  }
}
