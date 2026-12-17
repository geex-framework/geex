import { Component, inject, Input, OnInit, signal } from "@angular/core";
import { GEEX_I18N, GeexMutation, ModalComponentBase } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";

import { SharedModule } from "@/shared/shared.module";
import { orgs, type OrgBrief } from "../../graphql/org.operations.gql";
import {
  previewOrganizationMemberTransfer, transferOrganizationMembers,
  type previewOrganizationMemberTransferResult, type UserList,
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
            [nzDisabled]="busy()" style="min-width: 10rem">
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
            [nzDisabled]="busy()" style="min-width: 10rem">
            @for (org of orgs; track org.code) {
              <nz-option [nzDisabled]="org.code === source" [nzValue]="org.code" [nzLabel]="org.name + ' (' + org.code + ')'" />
            }
          </nz-select>
        </nz-form-control>
      </nz-form-item>
      <button nz-button type="submit" [nzLoading]="checking()" [disabled]="!source || !target || busy()">
        {{ labels.previewTransfer }}
      </button>
    </form>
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
  readonly orgs: OrgBrief[] = [];
  readonly rows = signal<previewOrganizationMemberTransferResult["previewOrganizationMemberTransfer"]>([]);
  readonly checking = signal(false);
  readonly busy = () => this.checking() || this.mutation.pending();
  sources: OrgBrief[] = [];
  source?: string;
  target?: string;

  async ngOnInit() {
    this.configureForm({
      title: this.labels.transfer, saveText: this.labels.confirmTransfer, saving: this.busy,
      dirty: () => false, disabled: () => !this.rows().length, save: () => this.submit(),
    });
    this.checking.set(true);
    try {
      const tenantCode = this.members[0].tenantCode ?? "";
      let skip = 0;
      while (true) {
        const { data } = await this.apollo.query({
          query: orgs, variables: { skip }, fetchPolicy: "no-cache",
        }).firstValuePromise();
        const items = (data.orgs?.items ?? []).filter(item => item != null);
        this.orgs.push(...items.filter(org => (org.tenantCode ?? "") === tenantCode));
        skip += items.length;
        if (!items.length || skip >= data.orgs.totalCount) break;
      }
      this.sources = this.orgs.filter(org => this.members.every(member => member.orgCodes.includes(org.code)));
      if (this.sources.length === 1) this.source = this.sources[0].code;
    } catch {
      this.close();
    } finally {
      this.checking.set(false);
    }
  }

  describe(codes: string[]) {
    return codes.map(code => {
      const org = this.orgs.find(org => org.code === code);
      return org ? org.name + " (" + code + ")" : code;
    }).join(", ");
  }

  reset() {
    this.rows.set([]);
    if (this.source === this.target) this.target = undefined;
  }

  private get request() {
    return { userIds: this.members.map(member => member.id), sourceOrgCode: this.source, targetOrgCode: this.target };
  }

  async preview() {
    if (!this.source || !this.target || this.busy()) return;
    this.rows.set([]);
    this.checking.set(true);
    try {
      const { data } = await this.apollo.query({
        query: previewOrganizationMemberTransfer, variables: { request: this.request }, fetchPolicy: "no-cache",
      }).firstValuePromise();
      this.rows.set(data.previewOrganizationMemberTransfer);
    } catch {
      // The Apollo error link reports inaccessible or stale selections.
    } finally {
      this.checking.set(false);
    }
  }

  private async submit() {
    if (!this.rows().length || this.busy()) return;
    const saved = await this.mutation.run(transferOrganizationMembers, { request: this.request },
      data => data.transferOrganizationMembers === true);
    if (saved) this.success();
    else this.rows.set([]);
  }
}
