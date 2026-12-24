import { Component, computed } from "@angular/core";
import { STColumn } from "@delon/abc/st";
import { firstValueFrom } from "rxjs";

import { geex, GeexFilterBarComponent, type ListPageParams, RoutedListComponent } from "@geexcode/geex-angular";
import { RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { ResetUserPasswordModalComponent } from "../../components/modals/reset-user-password-modal.component";
import { ListPageLayoutComponent } from "@geexcode/geex-angular";
import { AppPermission } from "@/gql";
import type { IUserFilterInput } from "@/gql";
import { userLists, deleteUser, type UserList } from "../../graphql/user.operations.gql";
import { MemberTransferModalComponent } from "../../components/modals/member-transfer-modal.component";
import { UserImportModalComponent } from "../../components/modals/user-import-modal.component";
import { UserHistoryModalComponent } from "../../components/modals/user-history-modal.component";
import { UserPermissionsComponent } from "../../widgets/permissions/user-permissions.component";
export type UserListParams = ListPageParams<UserList> & {
  username: string;
  org: string[];
  orgTenant: string | null;
  createDate: Date[];
};
export interface orgInfo {
  code: string;
  name: string;
}

@Component({
  selector: "app-user-list",
  templateUrl: "./list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
  styles: [
    `
      .danger-text {
        color: red;
      }
    `,
  ],
})
export class UserListPage extends RoutedListComponent<UserListParams, UserList> {
  protected override readonly changeTypes = ["User"];
  override routeParamsMappings: RouteParamsMappings<UserListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    username: { position: "queryParams", default: "" },
    sort: { position: "queryParams", default: null },
    org: { position: "queryParams", default: [] },
    orgTenant: { position: "queryParams", default: null, type: "string" },
    createDate: {
      position: "queryParams",
      default: [],
    },
  };
  protected override loadSelectedPage(params: UserListParams, ids: string[]) {
    return this.loadPage(params, ids);
  }

  protected override async loadPage(params: UserListParams, ids?: string[]) {
    let filter: IUserFilterInput | undefined = ids ? { id: { in: ids } } : undefined;
    if (params.username) {
      filter = {
        ...filter,
        username: {
          contains: params.username,
        },
      };
    }
    const selectedOrgs = params.org;
    if (selectedOrgs && selectedOrgs.length > 0) {
      const tenant = params.orgTenant ?? geex.multiTenant?.current()?.code;
      filter = {
        ...filter,
        tenantCode: tenant ? { eq: tenant } : { in: [null, ""] },
        orgCodes: {
          some: {
            in: selectedOrgs,
          },
        },
      };
    }
    if (params.createDate?.length) {
      filter = { ...filter, createdOn: this.dateRangeFilter(params.createDate) };
    }

    const res = await this.apollo
      .query({
        query: userLists,
        errorPolicy: "none",
        variables: {
          skip: Number(((params.pi ?? 1) - 1) * (params?.ps ?? 10)),
          take: Number(params.ps ?? params?.ps ?? 10),
          filter,
          sort: this.pageSort(params.sort),
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return res.data.users;
  }
  override columns? = computed<STColumn<UserList>[]>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    {
      title: this.I18N.Identity.user.columnId,
      index: "id", fixed: "left",
      sort: { key: "id", default: this.sortDirection("id") },
    },
    {
      title: this.I18N.Identity.user.columnUsername,
      index: "username", width: 160,
    },
    {
      title: this.I18N.Identity.user.columnNickname,
      index: "nickname", width: 176,
    },
    {
      width: 88,
      title: this.I18N.Identity.user.columnIsEnable,
      index: "isEnable",
      type: "widget",
      widget: { type: "yn-export", params: ({ record }) => ({ value: record.isEnable }) },
      format: item => (item.isEnable ? this.I18N.Common.yesNo.yes : this.I18N.Common.yesNo.no),
      className: "text-center",
    },
    {
      width: 120,
      title: this.I18N.Identity.user.deactivationDate,
      index: "deactivationDate",
      className: "text-center",
      format: item => item.deactivationDate || "-",
    },
    {
      title: this.I18N.Identity.user.columnEmail,
      index: "email", width: 216,
    },
    {
      title: this.I18N.Identity.user.columnPhone,
      index: "phoneNumber", width: 128,
      className: "text-center",
    },
    {
      title: this.I18N.Identity.user.columnRoles,
      index: "roleNames", width: 176,
    },
    {
      title: this.I18N.Identity.user.columnCreatedOn,
      index: "createdOn",
      sort: { key: "createdOn", default: this.sortDirection("createdOn") },
      type: "date",
      className: "text-center",
    },
    {
      title: this.I18N.Common.list.actions,
      fixed: "right",
      width: 420,
      buttons: [
        {
          icon: "edit",
          text: this.I18N.Common.action.edit,
          click: item => this.tabs.open(["edit", item.id], { relativeTo: this.route }),
          acl: AppPermission.identity_mutation_editUser,
        },
        {
          text: this.I18N.Identity.user.resetPassword,
          acl: AppPermission.identity_mutation_resetUserPassword,
          click: item => ResetUserPasswordModalComponent.open(this.modal, item.id, item.username),
        },
        {
          text: this.I18N.Identity.user.history,
          acl: AppPermission.identity_query_users,
          click: item => {
            this.modal.create(UserHistoryModalComponent, { userId: item.id, username: item.username },
              { size: "lg", modalOptions: { nzTitle: this.I18N.Identity.user.history, nzFooter: null } }).subscribe();
          },
        },
        {
          text: this.I18N.Identity.permission.detail,
          acl: AppPermission.authorization_mutation_authorize,
          click: item => {
            this.modal.create(UserPermissionsComponent, { userId: item.id, username: item.username },
              { size: "lg", modalOptions: { nzTitle: this.I18N.Identity.permission.detail, nzFooter: null } }).subscribe();
          },
        },
        {
          icon: "delete",
          text: this.I18N.Common.action.delete,
          click: item => this.batchDelete(item),
          acl: AppPermission.identity_mutation_deleteUser,
        },
      ],
      className: ["text-center"],
    },
  ]);

  createUser() {
    this.tabs.open(["edit"], { relativeTo: this.route });
  }

  async importUsers() {
    const options = { ...UserImportModalComponent.formOptions, size: 860 };
    const created = await firstValueFrom(this.modal.createStatic(UserImportModalComponent, {}, options), { defaultValue: false });
    if (created) await this.refresh();
  }

  async transfer() {
    const members = this.selectedData();
    if (!members.length || members.length > 200) {
      this.msgSrv.warning(this.I18N.Identity.user.transferLimit);
      return;
    }
    const tenantCode = members[0].tenantCode ?? "";
    if (members.some(member => (member.tenantCode ?? "") !== tenantCode)) {
      this.msgSrv.warning(this.I18N.Identity.user.transferTenant);
      return;
    }
    const options = { ...MemberTransferModalComponent.formOptions, size: 860 };
    const saved = await firstValueFrom(this.modal.createStatic(MemberTransferModalComponent, { members }, options), { defaultValue: false });
    if (!saved) return;
    this.selection.clear();
    this.msgSrv.success(this.I18N.Identity.user.transferSuccess);
    await this.refresh();
  }

  batchDelete(item?: UserList) {
    const labels = this.I18N.Identity.user;
    return this.reviewedOperation(item ? [item] : this.selectedData(), async targets =>
      !!await this.mutation.run(deleteUser, { targets }, data => data.deleteUser === true), {
      title: item ? labels.confirmDelete.replace("{username}", () => item.username) : labels.confirmBatchDelete,
    });
  }
}
