import { Component, inject, OnInit, signal, TemplateRef, ViewChild } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzDescriptionsModule } from "ng-zorro-antd/descriptions";
import { firstValueFrom } from "rxjs";
import { GEEX_I18N, GeexMutation, ModalComponentBase } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { TenantTargetCheck } from "../tenant-target";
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
  readonly target = new TenantTargetCheck();
  private readonly apollo = inject(Apollo);
  readonly impact = signal<tenantImpactResult["tenantImpact"] | undefined>(undefined);
  readonly fetching = signal(false);
  @ViewChild("impactTitle", { static: true }) private impactTitle!: TemplateRef<object>;
  private stale = false;
  tenant!: { id: string; code: string; name: string };
  isEnabled!: boolean;

  private get action(): string {
    return this.isEnabled ? this.I18N.Common.action.enable : this.I18N.Common.action.disable;
  }

  get previewTitle(): string {
    const impact = this.impact();
    if (!impact) return this.action;
    const labels = this.I18N.MultiTenant.impact;
    return (this.isEnabled ? labels.enableTitle : labels.disableTitle).replace("{name}", () => impact.name);
  }

  ngOnInit(): void {
    this.configureForm({
      title: this.action,
      titleTemplate: this.impactTitle,
      saveText: this.action,
      dirty: () => false,
      disabled: () => this.target.blocked || !this.impact() || this.fetching() || this.impact()?.isEnabled === this.isEnabled,
      saving: () => this.mutation.pending() || this.target.checking,
      save: () => this.submit(),
    });
    this.watchChanges(["Tenant", "User", "Org", "Role"], () => this.fetching() || this.mutation.pending(),
      async current => { if (!this.stale) await this.loadImpact(current); });
    void this.loadImpact();
  }

  async loadImpact(current?: () => boolean): Promise<void> {
    if (this.target.blocked || this.fetching()) return;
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
      this.impact.set(next);
      this.stale = false;
    } catch {
      if (this.impact()) this.stale = true;
    } finally {
      this.fetching.set(false);
    }
  }

  async submit(): Promise<void> {
    if (this.target.blocked) return this.target.verify(this.apollo, this.tenant, this.nzModalRef);
    const impact = this.impact();
    if (!impact || this.mutation.pending() || this.fetching() || impact.isEnabled === this.isEnabled) return;
    if (this.stale) return this.loadImpact();
    const result = await this.mutation.run(
      setTenantAvailability,
      { code: impact.code, isEnabled: this.isEnabled, version: impact.version },
      data => data.setTenantAvailability === this.isEnabled,
    );
    if (result) this.success();
    else if (this.mutation.notFound) await this.target.verify(this.apollo, this.tenant, this.nzModalRef);
    else if (this.mutation.conflicted) {
      this.stale = true;
      await this.loadImpact();
    }
  }
}
