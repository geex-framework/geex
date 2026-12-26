import { Component, inject, Input, OnInit, signal } from "@angular/core";
import { GEEX_I18N, GeexEditConflict, GeexMutation, isGeexConflict, ModalComponentBase } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";

import { SharedModule } from "@/shared/shared.module";
import { orgsCache, type OrgCacheItem } from "@/shared/graphql/queries.gql";
import {
  previewOrganizationMemberTransfer, transferOrganizationMembers, userLists,
  type transferOrganizationMembersVariables, type previewOrganizationMemberTransferResult, type UserList,
} from "../../graphql/user.operations.gql";

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <nz-alert nzType="info" nzShowIcon [nzMessage]="labels.transferHelp.replace('{count}', '' + members.length)" />
    <form nz-form nzLayout="inline" class="my-md" (ngSubmit)="preview()">
      <nz-form-item>
        <nz-form-label nzFor="sourceOrg">{{ labels.sourceOrg }}</nz-form-label>
        <nz-form-control>
          <nz-select nzId="sourceOrg" nzShowSearch name="source" [(ngModel)]="source" (ngModelChange)="reset()"
            [nzDisabled]="busy() || stale()" style="min-width: 10rem">
            @for (org of sources; track org.code) {
              <nz-option [nzValue]="org.code" [nzLabel]="org.name + ' (' + org.code + ')'" />
            }
          </nz-select>
        </nz-form-control>
      </nz-form-item>
      <nz-form-item>
        <nz-form-label nzFor="targetOrg">{{ labels.targetOrg }}</nz-form-label>
        <nz-form-control>
          <nz-select nzId="targetOrg" nzShowSearch name="target" [(ngModel)]="target" (ngModelChange)="reset()"
            [nzDisabled]="busy() || stale()" style="min-width: 10rem">
            @for (org of orgs; track org.code) {
              <nz-option [nzDisabled]="org.code === source" [nzValue]="org.code" [nzLabel]="org.name + ' (' + org.code + ')'" />
            }
          </nz-select>
        </nz-form-control>
      </nz-form-item>
      <button nz-button type="submit" [nzLoading]="checking()" [disabled]="!source || !target || busy() || stale()">
        {{ labels.previewTransfer }}
      </button>
    </form>
    @if (stale()) {
      <nz-alert nzType="warning" nzShowIcon [nzMessage]="common.mutation.selectionChanged" />
      <button nz-button type="button" [disabled]="busy()" (click)="recovery.retry(members)">{{ common.mutation.refreshData }}</button>
    }
    @if (!checking() && !sources.length) {
      <nz-alert nzType="warning" nzShowIcon [nzMessage]="labels.noSource" />
    }
    @if (rows().length) {
      <nz-table nzTableLayout="fixed" [nzScroll]="{ x: '636px' }" #table nzSize="small" [nzData]="rows()" [nzPageSize]="8" [nzHideOnSinglePage]="true">
        <thead><tr>
          <th nzAlign="center" nzWidth="164px" nzLeft>{{ labels.columnUsername }}</th>
          <th nzAlign="center" nzWidth="236px">{{ labels.before }}</th>
          <th nzAlign="center" nzWidth="236px">{{ labels.after }}</th>
        </tr></thead>
        <tbody>
          @for (row of table.data; track row.userId) {
            @let before = describe(row.before);
            @let after = describe(row.after);
            <tr>
              <td nzLeft nzAlign="left" [title]="row.username"><span class="d-block text-truncate">{{ row.username }}</span></td>
              <td nzEllipsis nz-tooltip [nzTooltipTitle]="before">{{ before }}</td>
              <td nzEllipsis nz-tooltip [nzTooltipTitle]="after">{{ after }}</td>
            </tr>
          }
        </tbody>
      </nz-table>
    }
  `,
})
export class MemberTransferModalComponent extends ModalComponentBase implements OnInit {
  @Input() members!: UserList[];
  private readonly apollo = inject(Apollo);
  private readonly mutation = new GeexMutation();
  readonly labels = inject(GEEX_I18N).Identity.user;
  readonly common = inject(GEEX_I18N).Geex;
  readonly recovery = new GeexEditConflict();
  readonly stale = () => this.recovery.has(this.members);
  readonly orgs: OrgCacheItem[] = [];
  readonly rows = signal<previewOrganizationMemberTransferResult["previewOrganizationMemberTransfer"]>([]);
  readonly checking = signal(false);
  readonly busy = () => this.checking() || this.mutation.pending() || this.recovery.refreshing();
  sources: OrgCacheItem[] = [];
  source?: string;
  target?: string;
  private previewRequest?: transferOrganizationMembersVariables["request"];

  async ngOnInit() {
    this.watchChanges(["Org", "User"], this.busy, async current => {
      const members = this.members;
      if (this.stale() || !members.length) return;
      const ids = members.map(member => member.id);
      const result = await this.apollo.query({
        query: userLists, variables: { take: ids.length, filter: { id: { in: ids } } },
        fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise();
      const organizations = await this.readOrganizations();
      if (!current() || this.busy() || this.members !== members || this.stale()) return;
      const changed = members.some(member => !result.data?.users?.items?.some(item =>
        item.id === member.id && item.revision === member.revision));
      const selected = this.orgs.filter(org => org.code === this.source || org.code === this.target);
      if (changed || selected.some(org => !organizations.some(item => item.id === org.id && item.code === org.code)))
        await this.refreshChoices();
    });
    this.configureForm({
      title: this.labels.transfer, saveText: this.labels.confirmTransfer, saving: this.busy,
      dirty: () => false, disabled: () => this.stale() || !this.rows().length, save: () => this.submit(),
    });
    this.checking.set(true);
    try {
      this.applyChoices(this.members, await this.readOrganizations());
    } catch {
      this.close();
    } finally {
      this.checking.set(false);
    }
  }

  private async readOrganizations() {
    const result = await this.apollo.query({ query: orgsCache, fetchPolicy: "no-cache", errorPolicy: "none" }).firstValuePromise();
    if (result.error || !Array.isArray(result.data?.orgsCache)) throw result.error ?? new Error("Missing organizations");
    return result.data.orgsCache;
  }

  private applyChoices(members: UserList[], organizations: OrgCacheItem[]) {
    const tenantCode = members[0].tenantCode ?? "";
    this.members = members;
    this.orgs.splice(0, this.orgs.length, ...organizations.filter(org => (org.tenantCode ?? "") === tenantCode));
    this.sources = this.orgs.filter(org => members.every(member => member.orgCodes.includes(org.code)));
    this.source = this.sources.length === 1 ? this.sources[0].code : undefined;
    this.target = undefined;
    this.reset();
  }

  private async refreshChoices() {
    const members = this.members;
    const tenant = members[0].tenantCode ?? "";
    const ids = members.map(member => member.id);
    await this.recovery.reject(members, {
      current: () => this.members === members,
      confirm: () => this.mutation.confirmRefresh(this.common.mutation.selectionChanged),
      read: async () => {
        const result = await this.apollo.query({
          query: userLists, variables: { take: ids.length, filter: { id: { in: ids } } },
          fetchPolicy: "no-cache", errorPolicy: "none",
        }).firstValuePromise();
        const users = result.data?.users;
        const items = users?.items;
        if (result.error || !Array.isArray(items) || users?.totalCount !== ids.length || items.length !== ids.length ||
            !ids.every(id => items.some(user => user.id === id && (user.tenantCode ?? "") === tenant))) return;
        return { members: items, organizations: await this.readOrganizations() };
      },
      apply: fresh => this.applyChoices(fresh.members, fresh.organizations),
    });
  }

  describe(codes: string[]) {
    return codes.map(code => {
      const org = this.orgs.find(org => org.code === code);
      return org ? org.name + " (" + code + ")" : code;
    }).join(", ");
  }

  reset() {
    this.previewRequest = undefined;
    this.rows.set([]);
    if (this.source === this.target) this.target = undefined;
  }

  async preview() {
    if (this.busy() || this.stale()) return;
    this.reset();
    const source = this.sources.find(org => org.code === this.source);
    const target = this.orgs.find(org => org.code === this.target);
    if (!source || !target) return;
    const request = {
      userIds: this.members.map(member => member.id),
      sourceOrgCode: source.code, sourceOrgId: source.id,
      targetOrgCode: target.code, targetOrgId: target.id,
    };
    this.checking.set(true);
    try {
      const { data, error } = await this.apollo.query({
        query: previewOrganizationMemberTransfer, variables: { request }, fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise();
      const rows = data?.previewOrganizationMemberTransfer;
      if (error) throw error;
      if (!Array.isArray(rows) || rows.length !== request.userIds.length ||
          !request.userIds.every(id => rows.some(row => row?.userId === id && typeof row.revision === "string"))) return;
      const { userIds, ...organizations } = request;
      this.previewRequest = { ...organizations, members: rows.map(({ userId, revision }) => ({ id: userId, revision })) };
      this.rows.set(rows);
    } catch (error) {
      if (isGeexConflict(error)) await this.refreshChoices();
    } finally {
      this.checking.set(false);
    }
  }

  private async submit() {
    const request = this.previewRequest;
    if (!request || !this.rows().length || this.busy() || this.stale()) return;
    const saved = await this.mutation.run(transferOrganizationMembers, { request },
      data => data.transferOrganizationMembers === true);
    if (saved) this.success();
    else if (this.mutation.conflicted) await this.refreshChoices();
    else this.reset();
  }
}
