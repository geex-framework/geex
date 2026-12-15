import { GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { ChangeDetectorRef, Component, inject, OnInit } from "@angular/core";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";

import { approvalFlowTags, saveApprovalFlowTags } from "../../graphql/operations.gql";

import { AppPermission } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "approval-tags",
  standalone: true,
  imports: [SharedModule],
  template: `
    <page-header [title]="I18N.ApprovalFlows.tags.title" />
    <nz-card [nzLoading]="loading">
      <form nz-form nzLayout="vertical">
        <nz-form-item>
          <nz-form-label>{{ I18N.ApprovalFlows.tags.label }}</nz-form-label>
          <nz-form-control [nzExtra]="I18N.ApprovalFlows.tags.help">
            <nz-select
              name="tags"
              nzMode="tags"
              [(ngModel)]="tags"
              [nzDisabled]="saving"
              [nzPlaceHolder]="I18N.ApprovalFlows.tags.placeholder"
              style="width:100%"
            >
              @for (tag of tags; track tag) {
                <nz-option [nzValue]="tag" [nzLabel]="tag" [nzHide]="true" />
              }
            </nz-select>
          </nz-form-control>
        </nz-form-item>
        <p>{{ I18N.ApprovalFlows.tags.usage }}</p>
        <button nz-button nzType="primary" type="button" [acl]="permission" [nzLoading]="saving" (click)="save()">{{ I18N.Common.action.save }}</button>
      </form>
    </nz-card>
  `,
})
export class ApprovalTagsPage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  private readonly apollo = inject(Apollo);
  private readonly message = inject(NzMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly permission = AppPermission.settings_mutation_editSetting;
  loading = false;
  saving = false;
  tags: string[] = [];
  async ngOnInit(): Promise<void> {
    this.loading = true;
    try {
      const result = await this.apollo.query({ query: approvalFlowTags, fetchPolicy: "no-cache" }).firstValuePromise();
      this.tags = result.data.approvalFlowTags;
    } finally {
      this.loading = false;
      this.cdr.markForCheck();
    }
  }
  async save(): Promise<void> {
    if (this.saving) return;
    const tags = this.tags.map(x => x.trim()).filter(Boolean);
    if (new Set(tags).size !== tags.length) {
      this.message.warning(this.I18N.ApprovalFlows.tags.duplicate);
      return;
    }
    this.saving = true;
    try {
      if (!(await this.mutation.run(saveApprovalFlowTags, { tags }, data => data.saveApprovalFlowTags != null))) return;
      this.tags = tags;
      this.message.success(this.I18N.ApprovalFlows.tags.saved);
    } finally {
      this.saving = false;
      this.cdr.markForCheck();
    }
  }
}
