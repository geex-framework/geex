import { Component, computed, inject, Input, OnInit, signal } from "@angular/core";
import { STChange, STColumn } from "@delon/abc/st";
import { ACLService } from "@delon/acl";
import { GEEX_I18N, GeexMutation, ModalComponentBase, requireListPage } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";

import { AppPermission, type OrganizationReferenceInput } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { changeOrganizationMembers, userLists, type UserList } from "@/modules/identity/graphql/user.operations.gql";

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <nz-alert class="mb-md" nzType="info" [nzMessage]="message" nzShowIcon>
      <ng-template #message>
        <span>{{ I18N.Geex.selection.replace('{count}', '' + selectedData.length) }}</span>
        <a (click)="st.clearStatus(); selectedData = []"> {{ I18N.Common.list.clearSelection }}</a>
      </ng-template>
    </nz-alert>
    <st #st [responsive]="false" [widthMode]="{ type: 'strict' }" [scroll]="{ x: '587px' }"
        [loading]="checking()" [data]="users()" [columns]="columns()" [page]="{ total: I18N.Geex.pagination }" (change)="change($event)"></st>
  `,
})
export class AddUserModalComponent extends ModalComponentBase implements OnInit {
  @Input({ required: true }) organization!: OrganizationReferenceInput;
  private readonly apollo = inject(Apollo);
  private readonly acl = inject(ACLService);
  private readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  readonly checking = signal(false);
  readonly users = signal<UserList[]>([]);
  selectedData: UserList[] = [];
  readonly columns = computed<STColumn<UserList>[]>(() => [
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

  async ngOnInit() {
    this.configureForm({
      title: this.I18N.Identity.modal.selectUser,
      saveText: this.I18N.Common.action.confirm,
      saving: this.mutation.pending,
      dirty: () => !!this.selectedData.length,
      disabled: () => !this.selectedData.length || !this.acl.can(AppPermission.identity_mutation_assignOrgs),
      save: () => this.save(),
    });
    this.checking.set(true);
    try {
      const { data } = await this.apollo.query({
        query: userLists, variables: {}, fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise();
      const page = requireListPage(data.users);
      this.users.set(page.items.filter((user): user is UserList => !!user && !user.orgCodes.includes(this.organization.code)));
    } catch {
      this.users.set([]);
    } finally {
      this.checking.set(false);
    }
  }

  change(event: STChange): void {
    if (event.type === "checkbox") this.selectedData = event.checkbox ?? [];
  }

  async save(): Promise<void> {
    if (!this.selectedData.length || !this.acl.can(AppPermission.identity_mutation_assignOrgs)) return;
    const userIds = this.selectedData.map(user => user.id);
    const { id, code } = this.organization;
    const request = { organization: { id, code }, userIds, add: true };
    if (!await this.mutation.run(changeOrganizationMembers, { request }, data => data.changeOrganizationMembers === true)) return;
    this.success(userIds);
  }
}
