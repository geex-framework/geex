import { DestroyRef, Injectable, Injector } from "@angular/core";
import { ACLService } from "@delon/acl";
import { geex } from "@geexcode/geex-angular";

@Injectable()
export class LocalStorageACLService extends ACLService {
  static new(injector: Injector) {
    return new LocalStorageACLService(injector);
  }

  private restored = false;

  constructor(private readonly injector: Injector) {
    super();
  }

  /** Module startup owns authentication. Delon can resolve ACL while the tenant is still unknown. */
  async restore(): Promise<void> {
    if (this.restored) return;
    const data = await geex.authorization.syncAclFromAuth();
    if (!data || this.restored) return;
    this.setRole(data.roles ?? []);
    if (data.abilities?.length) this.attachAbility(data.abilities);
    if (data.full) this.setFull(true);
    this.restored = true;
    const subscription = this.change.subscribe(() => geex.authorization.persistAcl(this.data));
    this.injector.get(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }
}
