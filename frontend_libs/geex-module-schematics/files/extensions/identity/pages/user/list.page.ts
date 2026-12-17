import { Component, computed, inject, signal } from "@angular/core";
import { STColumn } from "@delon/abc/st";
import { ModalHelper, _HttpClient } from "@delon/theme";

import { GeexFilterBarComponent, RoutedListComponent } from "@geexcode/geex-angular";
import { RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { ListPageLayoutComponent } from "@geexcode/geex-angular";
import { AppPermission, SortEnumType } from "@/gql";
import type { IUserFilterInput } from "@/gql";
import { userLists, deleteUser } from "../../graphql/user.operations.gql";
import { UserList } from "../../graphql/user.operations.gql";
export type UserListParams = {
  pi: number;
  ps: number;
  username: string;
  sort: { [key in keyof UserList]?: SortEnumType };
  org: string[];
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
  override routeParamsMappings: RouteParamsMappings<UserListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    username: { position: "queryParams", default: "" },
    sort: { position: "queryParams", default: null },
    org: { position: "queryParams", default: [] },
    createDate: {
      position: "queryParams",
      default: [],
    },
  };
  protected override async loadPage(params: UserListParams) {
    let filter = undefined as IUserFilterInput;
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
      filter = {
        ...filter,
        orgCodes: {
          some: {
            in: selectedOrgs,
          },
        },
      };
    }
    const [start, end] = params.createDate;
    if (start) {
      filter = {
        ...filter,
        createdOn: {
          gte: start,
        },
      };
    }

    if (end) {
      filter = {
        ...filter,
        createdOn: {
          ...filter.createdOn,
          lte: end,
        },
      };
    }

    const res = await this.apollo
      .query({
        query: userLists,
        variables: {
          skip: Number(((params.pi ?? 1) - 1) * (params?.ps ?? 10)),
          take: Number(params.ps ?? params?.ps ?? 10),
          filter,
          sort: params.sort,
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
      index: "id",
      className: ["text-center"],
      sort: { key: "id", default: this.params().sort?.id },
    },
    {
      title: this.I18N.Identity.user.columnUsername,
      index: "username",
      className: ["text-center"],
    },
    {
      title: this.I18N.Identity.user.columnNickname,
      index: "nickname",
      className: ["text-center"],
    },
    {
      title: this.I18N.Identity.user.columnEmail,
      index: "email",
      className: ["text-center"],
    },
    {
      title: this.I18N.Identity.user.columnPhone,
      index: "phoneNumber",
      className: ["text-center"],
    },
    {
      title: this.I18N.Identity.user.columnRoles,
      index: "roleNames",
      className: ["text-center"],
    },
    {
      width: 60,
      title: this.I18N.Identity.user.columnIsEnable,
      index: "isEnable",
      type: "widget",
      widget: { type: "yn-export", params: ({ record }) => ({ value: record.isEnable }) },
      format: item => (item.isEnable ? this.I18N.Common.yesNo.yes : this.I18N.Common.yesNo.no),
      className: "text-center",
    },
    {
      title: this.I18N.Identity.user.columnCreatedOn,
      index: "createdOn",
      sort: { key: "createdOn", default: this.params().sort?.createdOn },
      type: "date",
    },
    {
      title: this.I18N.Common.list.actions,
      buttons: [
        {
          icon: "edit",
          text: this.I18N.Common.action.edit,
          click: item => this.tabs.open(["edit", item.id], { relativeTo: this.route }),
          acl: AppPermission.identity_mutation_editUser,
        },
        {
          icon: "delete",
          text: this.I18N.Common.action.delete,
          click: item => this.batchDelete(item),
          acl: AppPermission.identity_mutation_editUser,
        },
      ],
      className: ["text-center"],
    },
  ]);

  createUser() {
    this.tabs.open(["edit"], { relativeTo: this.route });
  }

  batchDelete(item?: UserList) {
    const labels = this.I18N.Identity.user;
    return this.batchOperation("delete", deleteUser, data => data.deleteUser === true, {
      rows: item ? [item] : undefined,
      title: item ? labels.confirmDelete.replace("{username}", () => item.username) : labels.confirmBatchDelete,
    });
  }
}
