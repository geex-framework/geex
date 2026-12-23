import { Component, computed, Injector, ViewChild } from "@angular/core";
import { STChange, STColumn, STComponent } from "@delon/abc/st";
import { _HttpClient } from "@delon/theme";
import { escape } from "lodash-es";

import { AppPermission } from "@/gql";
import type { IRoleFilterInput } from "@/gql";
import { roleLists, setRoleDefault, updateRole, deleteRole } from "../../graphql/role.operations.gql";
import type { RoleBrief } from "../../graphql/role.operations.gql";

import { RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { ListPageLayoutComponent } from "@geexcode/geex-angular";
import { GeexFilterBarComponent, RoutedListComponent } from "@geexcode/geex-angular";

type RoleRow = RoleBrief & { defaultRoleRevision: string };

export type RoleParams = {
  pi: number;
  ps: number;
  name: string;
};

@Component({
  selector: "app-role-list",
  templateUrl: "./list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
})
export class RoleListComponent extends RoutedListComponent<RoleParams, RoleRow> {
  protected override readonly changeTypes = ["Role"];
  override columns? = computed<Array<STColumn<RoleRow>>>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    {
      title: this.I18N.Common.list.name,
      index: "name", width: 240, fixed: "left",
    },
    {
      title: this.I18N.Identity.role.codeLabel,
      index: "code", width: 180,
    },
    {
      title: this.I18N.Identity.role.status,
      index: "isEnabled", width: 120,
      format: item => item.isEnabled ? this.I18N.Identity.role.active : this.I18N.Identity.role.inactive,
      className: "text-center",
    },
    {
      title: this.I18N.Identity.role.columnIsDefault,
      index: "isDefault", width: 124,
      type: "yn",
      className: "text-center",
    },
    {
      title: this.I18N.Identity.user.columnCreatedOn,
      type: "date",
      index: "createdOn",
      className: "text-center",
    },
    {
      title: this.I18N.Common.list.actions,
      fixed: "right", width: 432,
      buttons: [
        {
          icon: "edit",
          text: this.I18N.Identity.role.setDefault,
          iif(item, btn, column) {
            return !item.isDefault;
          },
          iifBehavior: "disabled",
          click: item => this.setRoleDefault(item),
          acl: AppPermission.identity_mutation_setRoleDefault,
        },
        {
          icon: "edit",
          text: this.I18N.Common.action.edit,
          iif: item => this.can(AppPermission.authorization_mutation_authorize) ||
            (!item.isStatic && this.can(AppPermission.identity_mutation_editRole)),
          click: item => this.tabs.open(["edit", item.id], { relativeTo: this.route }),
        },
        {
          text: this.I18N.Common.action.enable,
          iif: item => !item.isStatic && !item.isEnabled,
          click: item => this.setAvailability(item, true),
          acl: AppPermission.identity_mutation_editRole,
        },
        {
          text: this.I18N.Common.action.disable,
          iif: item => !item.isStatic && item.isEnabled,
          click: item => this.setAvailability(item, false),
          acl: AppPermission.identity_mutation_editRole,
        },
        {
          icon: "delete",
          text: this.I18N.Common.action.delete,
          iif: item => !item.isStatic,
          click: item => this.batchDelete(item),
          acl: AppPermission.identity_mutation_deleteRole,
        },
      ],
      className: "text-center",
    },
  ]);

  protected override async loadPage(params: RoleParams) {
    let filter = undefined as IRoleFilterInput;
    if (params.name) {
      filter = {
        ...filter,
        name: {
          contains: params.name,
        },
      };
    }
    let res = await this.apollo
      .query({
        query: roleLists,
        errorPolicy: "none",
        variables: {
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          filter,
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    const { roles, defaultRoleRevision } = res.data;
    if (res.error || typeof defaultRoleRevision !== "string") throw res.error ?? new Error("Missing default role revision");
    return { ...roles, items: roles.items?.map(role => ({ ...role, defaultRoleRevision })) };
  }
  override routeParamsMappings: RouteParamsMappings<RoleParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    name: { position: "queryParams", default: "" },
  };

  selectChange(data: RoleRow[]): void {
    //console.log(data);
  }

  batchApprove(approvePassOrCancel: boolean) {}

  add(): void {
    this.tabs.open(["edit"], { relativeTo: this.route });
  }
  private setAvailability(role: RoleBrief, isEnabled: boolean): void {
    if (role.isStatic || role.isEnabled === isEnabled || this.mutation.pending() || !this.can(AppPermission.identity_mutation_editRole)) return;
    const rows = this.data();
    if (this.pageConflict.has(rows)) {
      void this.pageConflict.retry(rows);
      return;
    }
    const labels = this.I18N.Identity.role;
    this.nzModalSrv.confirm({
      nzTitle: (isEnabled ? labels.confirmEnable : labels.confirmDisable).replace("{name}", () => escape(role.name)),
      nzContent: isEnabled ? labels.enableHint : labels.disableHint,
      nzOkText: isEnabled ? this.I18N.Common.action.enable : this.I18N.Common.action.disable,
      nzCancelText: this.I18N.Geex.cancel,
      nzOnCancel: () => !this.mutation.pending(),
      nzOnOk: async () => {
        if (!this.can(AppPermission.identity_mutation_editRole)) return false;
        if (this.data() !== rows) return true;
        if (this.pageConflict.has(rows)) return this.pageConflict.retry(rows);
        const result = await this.mutation.run(updateRole, { request: { id: role.id, revision: role.revision, isEnabled } },
          data => data.updateRole?.id === role.id && data.updateRole.isEnabled === isEnabled);
        if (!result) {
          if (!this.mutation.conflicted) return false;
          await this.rejectPage(rows);
          return true;
        }
        this.msgSrv.success(this.I18N.Common.message.operationSuccess);
        await this.refresh();
        return true;
      },
    });
  }

  async setRoleDefault({ id, revision, defaultRoleRevision }: RoleRow): Promise<void> {
    if (this.mutation.pending() || this.pageConflict.refreshing()) return;
    const rows = this.data();
    if (this.pageConflict.has(rows)) {
      await this.pageConflict.retry(rows);
      return;
    }
    if (!rows.some(row => row.id === id && row.revision === revision && row.defaultRoleRevision === defaultRoleRevision)) return;
    const saved = await this.mutation.run(setRoleDefault, { roleId: id, revision, defaultRoleRevision }, data => data.setRoleDefault === true);
    if (saved) await this.refresh();
    else if (this.mutation.conflicted) await this.rejectPage(rows);
  }
  async sync() {
    this.msgSrv.warning(this.I18N.Identity.role.syncNotAvailable);
    return;
  }

  batchDelete(item?: RoleRow) {
    if (item ? item.isStatic : this.selectedData().some(role => role.isStatic)) {
      this.msgSrv.warning(this.I18N.Identity.role.staticDelete);
      return Promise.resolve(false);
    }
    return this.reviewedOperation(item ? [item] : this.selectedData(), async targets =>
      !!await this.mutation.run(deleteRole, { targets }, data => data.deleteRole === true), {
      title: item ? this.I18N.Identity.role.confirmDelete.replace("{name}", () => item.name) : this.I18N.Identity.role.confirmBatchDelete,
    });
  }
}
