import { EditPageLayoutComponent } from "@geexcode/geex-angular";
import { GEEX_I18N, GeexEditDraft, GeexMutation } from "@geexcode/geex-angular";
import { ChangeDetectorRef, Component, inject, OnInit } from "@angular/core";
import { ACLService } from "@delon/acl";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";

import { approvalFlowTags, saveApprovalFlowTags } from "../../graphql/operations.gql";

import { AppPermission } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "approval-tags",
  standalone: true,
  imports: [EditPageLayoutComponent, SharedModule],
  template: `
    <edit-page-layout [title]="I18N.ApprovalFlows.tags.title" [showBack]="false" [fixedActions]="false" [loading]="loading"
      [showSave]="acl.can(permission)" [disabled]="!loaded" [saving]="draft.pending()" (save)="save()">
      <form nz-form nzLayout="vertical">
        <nz-form-item>
          <nz-form-label>{{ I18N.ApprovalFlows.tags.label }}</nz-form-label>
          <nz-form-control [nzExtra]="I18N.ApprovalFlows.tags.help">
            <nz-select
              name="tags"
              nzMode="tags"
              [(ngModel)]="tags"
              [nzDisabled]="!loaded || !acl.can(permission) || draft.pending()"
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
      </form>
    </edit-page-layout>
  `,
})
export class ApprovalTagsPage implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly acl = inject(ACLService);
  readonly draft = new GeexEditDraft<string[]>();
  readonly mutation = new GeexMutation();
  private readonly apollo = inject(Apollo);
  private readonly message = inject(NzMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly permission = AppPermission.settings_mutation_editSetting;
  loading = false;
  loaded = false;
  tags: string[] = [];

  async ngOnInit(): Promise<void> {
    this.loading = true;
    try {
      const result = await this.apollo.query({ query: approvalFlowTags, fetchPolicy: "no-cache" }).firstValuePromise();
      this.tags = [...result.data.approvalFlowTags];
      this.draft.bind(() => this.tags);
      this.loaded = true;
    } finally {
      this.loading = false;
      this.cdr.markForCheck();
    }
  }

  async save(): Promise<void> {
    await this.draft.save(async submitted => {
      const tags = submitted.map(tag => tag.trim());
      if (tags.some(tag => !tag) || new Set(tags).size !== tags.length) {
        this.message.warning(this.I18N.ApprovalFlows.tags.invalid);
        return false;
      }
      const result = await this.mutation.run(saveApprovalFlowTags, { tags }, data =>
        data.saveApprovalFlowTags?.length === tags.length && tags.every((tag, index) => data.saveApprovalFlowTags[index] === tag),
      );
      if (!result) return false;
      this.message.success(this.I18N.ApprovalFlows.tags.saved);
      return true;
    }, "/approval-flows");
  }
}
