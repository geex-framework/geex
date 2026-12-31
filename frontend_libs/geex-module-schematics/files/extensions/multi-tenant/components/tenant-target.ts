import { signal } from "@angular/core";
import type { Apollo } from "apollo-angular";
import type { NzModalRef } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";
import { tenants } from "@geexcode/geex-extensions-multi-tenant";

export class TenantTargetCheck {
  private readonly state = signal<"ready" | "checking" | "unverified" | "removed">("ready");

  get blocked(): boolean { return this.state() !== "ready"; }
  get checking(): boolean { return this.state() === "checking"; }
  get retry(): boolean { return this.state() === "unverified"; }

  async verify(apollo: Apollo, tenant: { id: string; code: string }, modal: NzModalRef): Promise<void> {
    if (this.blocked && !this.retry) return;
    this.state.set("checking");
    try {
      // Tenant codes locate the row, but a new tenant can reuse the original code.
      const result = await firstValueFrom(apollo.query({
        query: tenants, variables: { filter: { code: { eq: tenant.code } }, take: 1 },
        fetchPolicy: "no-cache", errorPolicy: "none",
      }));
      const page = result.data?.tenants;
      if (result.error || !page || !Array.isArray(page.items) || !tenant.id) return;
      const current = page.items[0];
      if (page.totalCount === 1 && page.items.length === 1 && current?.id && current.code === tenant.code) {
        if (current.id === tenant.id) {
          this.state.set("ready");
          return;
        }
      } else if (page.totalCount !== 0 || page.items.length !== 0) return;

      this.state.set("removed");
      modal.close("removed");
    } catch {
      // A failed read cannot confirm removal.
    } finally {
      if (this.checking) this.state.set("unverified");
    }
  }
}
