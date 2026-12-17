import { GeexMutation, changedFields } from "@geexcode/geex-angular";
import { Component, OnInit, Input, inject } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzNotificationService } from "ng-zorro-antd/notification";
import { GEEX_I18N } from "@geexcode/geex-angular";

import type { CreateOrgRequest, UpdateOrgRequest } from "@/gql";
import { createOrg as CreateOrgGql, updateOrg as UpdateOrgGql, orgs as OrgsGql, OrgBrief as OrgBriefFragment } from "@/modules/identity/graphql/org.operations.gql";
import { orgsCache as OrgsCacheGql } from "@/shared/graphql/queries.gql";

import { ModalComponentBase } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-edit",
  standalone: true,
  imports: [SharedModule],
  template: `
    <form nz-form (ngSubmit)="submit()">
      <nz-form-item>
        <nz-form-label [nzSpan]="5" nzRequired nzFor="code">{{ I18N.Identity.org.codeLabel }}</nz-form-label>
        <nz-form-control [nzSpan]="19">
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
  @Input() org: Partial<CreateOrgRequest & { id?: string; parentCode?: string }>;

  readonly I18N = inject(GEEX_I18N);

  get isEditMode(): boolean {
    return !!this.org?.id;
  }

  private apollo = inject(Apollo);
  private notify = inject(NzNotificationService);

  private originalName?: string;
  private originalCode?: string;

  get valid(): boolean {
    return !!this.org.code?.trim() && !!this.org.name?.trim();
  }

  get dirty(): boolean {
    return this.org.name !== this.originalName || this.org.code !== this.originalCode;
  }

  ngOnInit(): void {
    this.org = { ...this.org };
    this.originalName = this.org.name;
    this.originalCode = this.org.code;
    this.configureForm({
      title: this.isEditMode ? this.I18N.Identity.org.editTitle : this.I18N.Identity.org.createTitle,
      dirty: () => this.dirty,
      saving: this.mutation.pending,
      disabled: () => !this.valid,
      save: () => this.submit(),
    });
  }
  async submit() {
    if (!this.valid || this.mutation.pending()) return;
    try {
      if (this.isEditMode) {
        if (!(await this.mutation.run(
          UpdateOrgGql,
          { request: { id: this.org.id!, ...changedFields({ name: this.originalName }, { name: this.org.name }) } },
          data => data.updateOrg?.id === this.org.id,
        ))) return;
        await this.apollo.client.refetchQueries({ include: [OrgsGql, OrgsCacheGql] });
      } else {
        if (!(await this.mutation.run(
          CreateOrgGql,
          {
            request: {
              name: this.org.name,
              code: this.org.code,
              parentCode: this.org.parentCode,
            } as CreateOrgRequest,
          },
          data => !!data.createOrg?.id,
        ))) return;
        await this.apollo.client.refetchQueries({ include: [OrgsGql, OrgsCacheGql] });
      }

      this.success(true);
      this.notify.success(this.isEditMode ? this.I18N.Identity.org.editSuccess : this.I18N.Identity.org.createSuccess, "");
    } catch (error) {
      console.error(error);
      this.notify.error(
        this.isEditMode ? this.I18N.Identity.org.editFailed : this.I18N.Identity.org.createFailed,
        this.I18N.Identity.org.operationFailedHint,
      );
    }
  }
}
