import { firstValueFrom } from "rxjs";
import { escape } from "lodash-es";
import { Component, signal, computed } from "@angular/core";
import { STColumn } from "@delon/abc/st";
import { SharedModule } from "@/shared/shared.module";
import { GeexFilterBarComponent, RoutedListComponent, geex, isGeexConflict, type RouteParamsMappings } from "@geexcode/geex-angular";
import type { IOrgFilterInput } from "@/gql";
import { orgs, deleteOrg, orgDeletionScope } from "../../graphql/org.operations.gql";
import type { OrgBrief } from "../../graphql/org.operations.gql";
import { AppPermission } from "@/gql";
import { OrgEditModalComponent } from "@/modules/identity/components/modals/org-edit-modal.component";

export type OrgListParams = {
  pi: number;
  ps: number;
  name: string;
};

@Component({
  selector: "app-org-list",
  templateUrl: "./list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule],
})
export class OrgListComponent extends RoutedListComponent<OrgListParams, OrgBrief> {
  protected override readonly changeTypes = ["Org"];
  readonly cacheFailed = signal(false);
  readonly confirmingDeletion = signal(false);
  readonly refreshingCache = signal(false);
  private cacheRevision = 0;

  override columns = computed<STColumn<OrgBrief>[]>(() => [
    { title: "", width: 30, type: "checkbox", index: "checked", fixed: "left", className: ["text-center"] },
    { title: this.I18N.Identity.org.columnCode, index: "code", width: 176, fixed: "left" },
    { title: this.I18N.Common.list.name, index: "name", width: 232 },
    { title: this.I18N.Identity.org.columnParentOrg, index: "parentOrgCode", width: 176 },
    {
      title: this.I18N.Common.list.actions,
      buttons: [
        {
          icon: "edit",
          text: this.I18N.Common.action.edit,
          click: item => this.edit(item),
          acl: AppPermission.identity_mutation_editOrg,
        },
        {
          text: this.I18N.Identity.user.members,
          acl: AppPermission.identity_query_users,
          click: item => this.tabs.open(["/identity/user"], {
            queryParams: { org: [item.code], orgTenant: item.tenantCode ?? "" },
          }),
        },
        {
          icon: "delete",
          text: this.I18N.Common.action.delete,
          click: item => this.batchDelete(item),
          acl: AppPermission.identity_mutation_deleteOrg,
        },
      ],
      className: "text-center",
    },
  ]);

  override routeParamsMappings: RouteParamsMappings<OrgListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    name: { position: "queryParams", default: "" },
  };

  protected override async loadPage(params: OrgListParams) {
    let filter: IOrgFilterInput = undefined;
    if (params.name) {
      filter = { name: { contains: params.name } } as IOrgFilterInput;
    }
    const res = await this.apollo
      .query({
        query: orgs,
        errorPolicy: "none",
        variables: { filter, skip: (params.pi - 1) * params.ps, take: params.ps },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return res.data.orgs;
  }

  add() {
    return this.edit();
  }

  private async edit(org: OrgBrief | Pick<OrgBrief, "code" | "name"> = { name: "", code: "" }) {
    const saved: OrgBrief | false = await firstValueFrom(this.modal.createStatic(OrgEditModalComponent, { org }, OrgEditModalComponent.formOptions), { defaultValue: false });
    if (!saved) return;
    if ("id" in org) this.selection.clear();
    await Promise.all([this.refresh(), this.refreshCache(saved)]);
  }

  async refreshCache(saved?: OrgBrief) {
    const revision = ++this.cacheRevision;
    this.refreshingCache.set(true);
    try {
      if (saved) await geex.identity.refreshAfterOrgSave(saved);
      else await geex.identity.init(true);
      if (revision === this.cacheRevision) this.cacheFailed.set(false);
    } catch {
      if (revision === this.cacheRevision) this.cacheFailed.set(true);
    } finally {
      if (revision === this.cacheRevision) this.refreshingCache.set(false);
    }
  }

  async batchDelete(item?: OrgBrief) {
    if (this.confirmingDeletion() || this.selection.busy() || this.mutation.pending()) return false;
    const rows = item ? [item] : this.selectedData();
    const labels = this.I18N.Geex.mutation;
    if (!rows.length || rows.some(row => !row.id?.trim() || typeof row.revision !== "string")) {
      this.msgSrv.warning(rows.length ? labels.unconfirmed : labels.selectOne);
      return false;
    }
    const page = this.data();
    if (this.pageConflict.has(page)) {
      await this.pageConflict.retry(page);
      if (page !== this.data()) await this.refreshCache();
      return false;
    }
    const targets = rows.map(({ id, revision }) => ({ id, revision }));
    if (this.selection.isRejected(targets)) return this.rejectPage(page);
    const ids = [...new Set(targets.map(row => row.id))];
    const params = this.params();
    const url = this.router.url;
    const current = () => page === this.data() && this.params() === params && this.router.url === url && (!!item || rows === this.selectedData());
    const refreshScope = async () => {
      if (!current()) return;
      this.selection.reject(targets);
      await this.rejectPage(page);
      if (page !== this.data()) await this.refreshCache();
    };
    this.confirmingDeletion.set(true);
    try {
      const result = await this.apollo.query({
        query: orgDeletionScope, variables: { ids }, fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise().catch(async error => {
        if (isGeexConflict(error)) await refreshScope();
        return undefined;
      });
      if (!result || !current()) return false;
      if (result.error) {
        if (isGeexConflict(result.error)) await refreshScope();
        return false;
      }
      const expectedIds = result.data?.orgDeletionScope;
      const scope = new Set(expectedIds);
      if (!expectedIds?.length || scope.size !== expectedIds.length || expectedIds.some(id => !id?.trim()) ||
          ids.some(id => !scope.has(id))) {
        this.msgSrv.error(labels.unconfirmed);
        return false;
      }
      const org = this.I18N.Identity.org;
      const title = item
        ? org.confirmDelete.replace("{count}", String(scope.size)).replace("{name}", () => item.name)
        : org.confirmBatchDelete.replace("{count}", String(scope.size)).replace("{selection}", this.selection.summary(this.I18N.Geex));
      let deleted = false;
      let conflict = false;
      const dialog = this.nzModalSrv.confirm({
        nzTitle: escape(title),
        nzOkDanger: true,
        nzOkText: this.I18N.Common.action.delete,
        nzCancelText: this.I18N.Geex.cancel,
        nzOnCancel: () => !this.mutation.pending(),
        nzOnOk: async () => {
          if (!current()) return;
          deleted = !!await this.mutation.run(deleteOrg, { targets, expectedIds }, data => data.deleteOrg === true);
          conflict = this.mutation.conflicted;
        },
      });
      await firstValueFrom(dialog.afterClose, { defaultValue: undefined });
      if (!deleted) {
        if (conflict) await refreshScope();
        return false;
      }
      this.selection.clear();
      this.msgSrv.success(labels.success);
      await Promise.all([this.refresh(), this.refreshCache()]);
      return true;
    } finally {
      this.confirmingDeletion.set(false);
    }
  }
}
