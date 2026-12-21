import { EditLoadErrorComponent, EditPageLayoutComponent, RoutedEditComponent } from "@geexcode/geex-angular";
import { Component } from "@angular/core";
import { FormControl, FormGroup } from "@angular/forms";

import { approvalFlowTags, saveApprovalFlowTags } from "../../graphql/operations.gql";

import { AppPermission } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "approval-tags",
  standalone: true,
  imports: [EditLoadErrorComponent, EditPageLayoutComponent, SharedModule],
  template: `
    @if (routeLoadFailed()) {
      <geex-edit-load-error [showBack]="false" (retry)="retryRouteLoad()" />
    }
    <edit-page-layout [title]="I18N.ApprovalFlows.tags.title" [showBack]="false" [fixedActions]="false" [loading]="loading()"
      [showSave]="can(permission)" [disabled]="!loaded" [form]="form" [saveAction]="save" (saved)="onSaved()">
      <form nz-form nzLayout="vertical" [formGroup]="form">
        <nz-form-item>
          <nz-form-label>{{ I18N.ApprovalFlows.tags.label }}</nz-form-label>
          <nz-form-control [nzExtra]="I18N.ApprovalFlows.tags.help">
            <nz-select
              formControlName="tags"
              nzMode="tags"
              [nzPlaceHolder]="I18N.ApprovalFlows.tags.placeholder"
              style="width:100%"
            >
              @for (tag of form.controls.tags.value; track tag) {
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
export class ApprovalTagsPage extends RoutedEditComponent {
  override routeParamsMappings = {};
  readonly permission = AppPermission.settings_mutation_editSetting;
  readonly form = new FormGroup({ tags: new FormControl<string[]>([], { nonNullable: true }) });
  loaded = false;

  override async onRouted(): Promise<void> {
    this.loaded = false;
    this.title.set(this.I18N.ApprovalFlows.tags.title);
    this.form.disable();
    const result = await this.apollo.query({ query: approvalFlowTags, fetchPolicy: "no-cache" }).firstValuePromise();
    this.form.reset({ tags: [...result.data.approvalFlowTags] });
    if (this.can(this.permission)) this.form.enable();
    this.loaded = true;
  }

  readonly save = async (): Promise<boolean> => {
    if (!this.loaded || !this.can(this.permission)) return false;
    const tags = this.form.controls.tags.value.map(tag => tag.trim());
    if (tags.some(tag => !tag) || new Set(tags).size !== tags.length) {
      this.msgSrv.warning(this.I18N.ApprovalFlows.tags.invalid);
      return false;
    }
    const result = await this.mutation.run(saveApprovalFlowTags, { tags }, data =>
      data.saveApprovalFlowTags?.length === tags.length && tags.every((tag, index) => data.saveApprovalFlowTags[index] === tag),
    );
    if (!result) return false;
    this.form.controls.tags.setValue(tags);
    this.msgSrv.success(this.I18N.ApprovalFlows.tags.saved);
    return true;
  };
}
