import { computed, Component, inject, Injector } from "@angular/core";
import { STChange, STColumn } from "@delon/abc/st";
import { _HttpClient } from "@delon/theme";
import { NzModalRef } from "ng-zorro-antd/modal";
import { NzTreeNode } from "ng-zorro-antd/tree";

import type {
  UserBrief as UserBriefFragment,
  UserList as UserListFragment,
} from "@/modules/identity/graphql/user.operations.gql";
import { userLists as UserListsGql, assignOrgs as AssignOrgsGql } from "@/modules/identity/graphql/user.operations.gql";
import { BusinessComponentBase } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <div class="modal-header">
      <div class="modal-title">{{ I18N.Identity.modal.selectUser }}</div>
    </div>
    <nz-alert style="margin: 10px 0;" nzType="info" [nzMessage]="message" nzShowIcon>
      <ng-template #message>
        <span>{{ I18N.Geex.selection.replace('{count}', '' + selectedData.length) }}</span>
        <a (click)="st.clearStatus(); st.reset($event)"> {{ I18N.Common.list.clearSelection }}</a>
      </ng-template>
    </nz-alert>
    <st #st [responsive]="false" [widthMode]="{ type: 'strict' }" [scroll]="{ x: '587px' }"
        [data]="users" [columns]="columns()" [page]="{ total: I18N.Geex.pagination }" (change)="change($event)"></st>
    <div class="modal-footer">
      <button nz-button [nzType]="'default'" (click)="close()"> {{ I18N.Common.action.cancel }} </button>
      <button nz-button [nzType]="'primary'" [acl]="AppPermission.identity_mutation_assignOrgs" (click)="save()"> {{ I18N.Common.action.confirm }} </button>
    </div>
  `,
})
export class AddUserModalComponent extends BusinessComponentBase {
  pageNo = 0;
  pageSize = 10;
  activatedNode?: NzTreeNode;
  nodes: NzTreeNode[];
  readonly columns = computed<STColumn<UserBriefFragment>[]>(() => [
    {
      width: 35, fixed: "left",
      type: "checkbox",
      index: "checked",
      className: "text-center",
    },
    {
      title: this.I18N.Identity.user.columnUsername,
      index: "username", width: 160, fixed: "left", safeType: "text",
    },
    {
      title: this.I18N.Identity.user.columnEmail,
      index: "email", width: 224, safeType: "text",
    },
    {
      title: this.I18N.Identity.user.columnCreatedOn,
      index: "createdOn", width: 168,
      type: "date",
      className: "text-center",
    },
  ]);
  orgCode: string;
  users: UserListFragment[];
  total = 0;
  selectedData: UserBriefFragment[] = [];
  private nzModalRef = inject(NzModalRef);
  constructor() {
    super();
    this.prepare();
  }

  async prepare() {
    let res = await this.apollo
      .query({
        query: UserListsGql,
        variables: {},
      })
      .firstValuePromise();
    const notInOrg = res.data.users.items.where(x => ![...x.orgCodes].contains(this.orgCode));
    this.selectedData = [];
    this.users = notInOrg;
    this.total = res.data.users.totalCount;
  }
  selectDropdown(): void {
  }
  change(args: STChange): void {
    if (args.type === "pi" || args.type === "ps") {
      this.pageSize = args.pi;
      this.pageNo = args.ps;
    }
    if (args.type == "checkbox") {
      this.selectedData = args.checkbox;
    }
  }
  success(result: any = true): void {
    if (result) {
      this.nzModalRef.close(result);
    } else {
      this.close();
    }
  }

  close($event?: MouseEvent): void {
    this.nzModalRef.close();
  }
  async save() {
    if (!this.can(this.AppPermission.identity_mutation_assignOrgs)) return;
    if (!this.selectedData.any()) {
      this.msgSrv.warning(this.I18N.Identity.modal.selectAtLeastOne);
      return;
    }
    let maps = this.selectedData.map((x: UserListFragment) => {
      const userId = x.id;
      const orgs = x.orgCodes;
      const newOrgs = [...orgs, this.orgCode];
      return { userId, orgCodes: newOrgs };
    });
    if (!(await this.mutation.run(AssignOrgsGql, { request: { userOrgsMap: maps } }, data => data.assignOrgs === true))) return;
    this.success(this.selectedData.map(x => x.id));
  }
}
