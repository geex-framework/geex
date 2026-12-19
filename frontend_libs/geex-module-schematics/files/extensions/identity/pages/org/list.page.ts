import { firstValueFrom } from "rxjs";
import { Component, signal, computed, inject } from "@angular/core";
import { STColumn } from "@delon/abc/st";
import { SharedModule } from "@/shared/shared.module";
import { GeexFilterBarComponent, RoutedListComponent, geex } from "@geexcode/geex-angular";
import { RouteParamsMappings } from "@geexcode/geex-angular";
import type { IOrgFilterInput } from "@/gql";
import { orgs, deleteOrg } from "../../graphql/org.operations.gql";
import type { OrgBrief } from "../../graphql/org.operations.gql";
import { ModalHelper, _HttpClient } from "@delon/theme";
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
  private modalSrv = inject(ModalHelper);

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

  async add() {
    const org = { name: "", code: "" };
    const res = await firstValueFrom(this.modalSrv.createStatic(OrgEditModalComponent, { org }, OrgEditModalComponent.formOptions), { defaultValue: false });
    if (res) { this.refresh(); }
  }

  private async edit(item: OrgBrief) {
    const res = await firstValueFrom(this.modalSrv.createStatic(OrgEditModalComponent, { org: item }, OrgEditModalComponent.formOptions), { defaultValue: false });
    if (res) { this.refresh(); }
  }

  async batchDelete(item?: OrgBrief) {
    const labels = this.I18N.Identity.org;
    const deleted = await this.batchOperation(deleteOrg, data => data.deleteOrg === true, {
      rows: item ? [item] : undefined,
      title: item ? labels.confirmDelete.replace("{name}", () => item.name) : labels.confirmBatchDelete,
    });
    if (deleted) await geex.identity.init(true);
    return deleted;
  }
}
