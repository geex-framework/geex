import { Component, inject, OnInit, signal } from "@angular/core";
import { escape } from "lodash-es";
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
  private stale = false;
  tenant!: { code: string; name: string };
  isEnabled!: boolean;

  private get action(): string {
    return this.isEnabled ? this.I18N.Common.action.enable : this.I18N.Common.action.disable;
  }

  ngOnInit(): void {
    this.configureForm({
      title: this.action,
      saveText: this.action,
      dirty: () => false,
      disabled: () => !this.impact() || this.fetching() || this.impact()?.isEnabled === this.isEnabled,
      saving: () => this.mutation.pending(),
      save: () => this.submit(),
    });
    this.watchChanges(["Tenant", "User", "Org", "Role"], () => this.fetching() || this.mutation.pending(),
      async current => { if (!this.stale) await this.loadImpact(current); });
    void this.loadImpact();
  }

  async loadImpact(current?: () => boolean): Promise<void> {
    if (this.fetching()) return;
    this.fetching.set(true);
    try {
      const result = await firstValueFrom(this.apollo.query({
        query: tenantImpact, variables: { code: this.tenant.code }, fetchPolicy: "no-cache", errorPolicy: "none",
      }));
      const next = result.data?.tenantImpact;
      if (result.error || !next?.version || next.code !== this.tenant.code || (current && !current())) return;
      const previous = this.impact();
      if (previous && (this.stale || previous.version !== next.version)) {
        this.stale = true;
        if (!await this.mutation.confirmRefresh() || (current && !current())) return;
      }
      const title = this.action + " " + next.name;
      if (title !== this.title) {
        this.title = title;
        this.nzModalRef.updateConfig({ nzTitle: escape(title) });
      }
      this.impact.set(next);
      this.stale = false;
    } catch {
      if (this.impact()) this.stale = true;
    } finally {
      this.fetching.set(false);
    }
  }

  private async submit(): Promise<void> {
    const impact = this.impact();
    if (!impact || this.mutation.pending() || this.fetching() || impact.isEnabled === this.isEnabled) return;
    if (this.stale) return this.loadImpact();
    const result = await this.mutation.run(
      setTenantAvailability,
      { code: impact.code, isEnabled: this.isEnabled, version: impact.version },
      data => data.setTenantAvailability === this.isEnabled,
    );
    if (result) this.success();
    else if (this.mutation.conflicted) {
      this.stale = true;
      await this.loadImpact();
    }
  }
}
