import { Component, inject, OnInit, signal } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzDescriptionsModule } from "ng-zorro-antd/descriptions";
import { firstValueFrom } from "rxjs";
import { GEEX_I18N, GeexMutation, ModalComponentBase } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { setTenantAvailability, tenantImpact, type tenantImpactResult } from "../../graphql/operations.gql";

@Component({
  selector: "app-tenant-availability",
  standalone: true,
  imports: [SharedModule, NzDescriptionsModule],
  templateUrl: "./tenant-availability.component.html",
})
export class TenantAvailabilityComponent extends ModalComponentBase implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  private readonly apollo = inject(Apollo);
  readonly impact = signal<tenantImpactResult["tenantImpact"] | undefined>(undefined);
  readonly fetching = signal(false);
  tenant!: { code: string; name: string };
  isEnabled!: boolean;

  ngOnInit(): void {
    const action = this.isEnabled ? this.I18N.Common.action.enable : this.I18N.Common.action.disable;
    this.configureForm({
      title: action + " " + this.tenant.name,
      saveText: action,
      dirty: () => false,
      disabled: () => !this.impact(),
      saving: () => this.mutation.pending(),
      save: () => this.submit(),
    });
    void this.loadImpact();
  }

  async loadImpact(): Promise<void> {
    this.fetching.set(true);
    try {
      const { data } = await firstValueFrom(this.apollo.query({
        query: tenantImpact, variables: { code: this.tenant.code }, fetchPolicy: "no-cache",
      }));
      this.impact.set(data.tenantImpact);
    } catch {
      this.impact.set(undefined);
    } finally {
      this.fetching.set(false);
    }
  }

  private async submit(): Promise<void> {
    if (!this.impact() || this.mutation.pending()) return;
    const result = await this.mutation.run(
      setTenantAvailability,
      { code: this.tenant.code, isEnabled: this.isEnabled },
      data => data.setTenantAvailability === this.isEnabled,
    );
    if (result) this.success();
  }
}
