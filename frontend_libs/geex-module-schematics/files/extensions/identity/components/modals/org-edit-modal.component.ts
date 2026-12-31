import { GEEX_I18N, GeexEditConflict, GeexMutation, ModalComponentBase, changedFields } from "@geexcode/geex-angular";
import { Component, OnInit, Input, inject } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzNotificationService } from "ng-zorro-antd/notification";

import type { CreateOrgRequest } from "@/gql";
import { type OrgBrief, orgs, createOrg as CreateOrgGql, updateOrg as UpdateOrgGql } from "@/modules/identity/graphql/org.operations.gql";

import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-edit",
  standalone: true,
  imports: [SharedModule],
  template: `
    <form nz-form (ngSubmit)="nzModalRef.triggerOk()">
      <nz-form-item>
        <nz-form-label [nzSpan]="5" nzRequired nzFor="code">{{ I18N.Identity.org.codeLabel }}</nz-form-label>
        <nz-form-control [nzSpan]="19" [nzExtra]="isEditMode ? null : I18N.Identity.org.codeHint">
          <input id="code" name="code" required [(ngModel)]="org.code" nz-input [readOnly]="isEditMode || mutation.pending()" />
        </nz-form-control>
      </nz-form-item>
      <nz-form-item>
        <nz-form-label [nzSpan]="5" nzFor="name" nzRequired>{{ I18N.Common.list.name }}</nz-form-label>
        <nz-form-control [nzSpan]="19">
          <input id="name" name="name" required nz-input [(ngModel)]="org.name" [readOnly]="mutation.pending()" />
        </nz-form-control>
      </nz-form-item>
      <button type="submit" hidden></button>
    </form>
  `,
  styles: [],
})
export class OrgEditModalComponent extends ModalComponentBase implements OnInit {
  readonly mutation = new GeexMutation();
  private readonly apollo = inject(Apollo);
  private readonly recovery = new GeexEditConflict();
  @Input() org!: Pick<CreateOrgRequest, "code" | "name"> & { id?: string; revision?: string };

  readonly I18N = inject(GEEX_I18N);

  get isEditMode(): boolean {
    return !!this.org?.id;
  }

  private readonly msgSrv = inject(NzMessageService);
  private notify = inject(NzNotificationService);

  private originalName?: string;
  private originalCode?: string;

  get valid(): boolean {
    return !!this.org.name?.trim() && (this.isEditMode || !!this.org.code?.split(".").every(part => part.trim()));
  }

  get dirty(): boolean {
    return this.org.name !== this.originalName || this.org.code !== this.originalCode;
  }

  ngOnInit(): void {
    this.bind(this.org);
    if (this.org.id) this.watchChanges(["Org"], () => this.mutation.pending() || this.recovery.refreshing(), async current => {
      const draft = this.org;
      if (!draft.id || this.recovery.has(draft)) return;
      const item = await this.readOrg(draft.id);
      if (!current() || this.org !== draft || this.mutation.pending() || item?.revision === draft.revision) return;
      if (item && !this.dirty) this.bind(item);
      else await this.refreshConflict(draft.id, item);
    });
    this.configureForm({
      title: this.isEditMode ? this.I18N.Identity.org.editTitle : this.I18N.Identity.org.createTitle,
      dirty: () => this.dirty,
      saving: () => this.mutation.pending() || this.recovery.refreshing(),
      disabled: () => !this.recovery.has(this.org) && !this.valid,
      save: () => this.submit(),
    });
  }
  private bind(org: typeof this.org) {
    this.org = { ...org };
    this.originalName = org.name;
    this.originalCode = org.code;
  }

  private async readOrg(id: string) {
    const result = await this.apollo.query({
      query: orgs, variables: { filter: { id: { eq: id } }, take: 1 },
      fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    const page = result.data?.orgs;
    const item = page?.items?.[0];
    if (result.error || page?.totalCount !== 1 || page.items?.length !== 1 || item?.id !== id ||
        typeof item.revision !== "string" || !item.code || !item.name) {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      return;
    }
    return item;
  }

  private async refreshConflict(id: string, initial?: OrgBrief) {
    const draft = this.org;
    await this.recovery.reject(draft, {
      current: () => this.org === draft,
      confirm: () => this.mutation.confirmRefresh(),
      read: async () => {
        const latest = initial ?? await this.readOrg(id);
        initial = undefined;
        return latest;
      },
      review: fresh => this.mutation.reviewChanges([
        { label: this.I18N.Common.list.name, baseline: this.originalName, latest: fresh.name,
          draft: draft.name, changed: draft.name !== this.originalName },
        { label: this.I18N.Identity.org.codeLabel, baseline: this.originalCode, latest: fresh.code,
          draft: draft.code, changed: false },
      ], fresh.code === this.originalCode && draft.name !== this.originalName),
      apply: (fresh, overwrite) => {
        this.bind(fresh);
        if (overwrite) this.org.name = draft.name;
      },
    });
  }

  async submit() {
    if (this.mutation.pending() || this.recovery.refreshing()) return;
    if (this.recovery.has(this.org)) {
      await this.recovery.retry(this.org);
      return;
    }
    if (!this.valid) return;
    let saved: OrgBrief | undefined;
    try {
      if (this.org.id) {
        if (this.org.revision === undefined) return;
        const changes = changedFields({ name: this.originalName }, { name: this.org.name });
        if (!Object.keys(changes).length) {
          this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
          return;
        }
        saved = (await this.mutation.run(
          UpdateOrgGql,
          { request: { id: this.org.id, revision: this.org.revision, ...changes } },
          data => data.updateOrg?.id === this.org.id,
        ))?.updateOrg;
        if (!saved && (this.mutation.conflicted || this.mutation.notFound)) await this.refreshConflict(this.org.id);
      } else {
        saved = (await this.mutation.run(
          CreateOrgGql,
          { request: { name: this.org.name, code: this.org.code } },
          data => !!data.createOrg?.id,
        ))?.createOrg;
      }
    } catch (error) {
      console.error(error);
      this.notify.error(
        this.isEditMode ? this.I18N.Identity.org.editFailed : this.I18N.Identity.org.createFailed,
        this.I18N.Identity.org.operationFailedHint,
      );
      return;
    }
    if (!saved) return;
    this.success(saved);
    this.notify.success(this.isEditMode ? this.I18N.Identity.org.editSuccess : this.I18N.Identity.org.createSuccess, "");
  }
}
