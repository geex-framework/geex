import { EditLoadErrorComponent, EditPageLayoutComponent, RoutedEditComponent } from "@geexcode/geex-angular";
import { Component, signal } from "@angular/core";
import { FormControl, FormGroup } from "@angular/forms";

import { approvalTagSettings, saveApprovalFlowTags } from "../../graphql/operations.gql";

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
      [showSave]="can(permission) && !refreshRequired" [disabled]="!loaded" [busy]="refreshing" [form]="form" [saveAction]="save" (saved)="onSaved()">
      @if (refreshRequired) {
        <nz-alert nzType="warning" nzShowIcon [nzMessage]="I18N.Geex.mutation.draftChanged" [nzAction]="refresh" />
        <ng-template #refresh>
          <button nz-button nzType="link" type="button" [nzLoading]="refreshing()" (click)="refreshConflict()">{{ I18N.Geex.refresh }}</button>
        </ng-template>
      }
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
  protected override readonly changeTypes = ["Setting"];
  override routeParamsMappings = {};
  readonly permission = AppPermission.settings_mutation_editSetting;
  readonly form = new FormGroup({ tags: new FormControl<string[]>([], { nonNullable: true }) });
  loaded = false;
  refreshRequired = false;
  readonly refreshing = signal(false);
  private revision = "";

  override async onRouted(): Promise<void> {
    this.loaded = false;
    this.title.set(this.I18N.ApprovalFlows.tags.title);
    this.form.disable();
    await this.readSettings();
  }

  private original: string[] = [];

  protected override changeBusy(): boolean {
    return super.changeBusy() || this.refreshing();
  }

  protected override async checkDataChange(current: () => boolean): Promise<void> {
    if (!this.loaded || this.refreshRequired) return;
    const original = this.original;
    const { revision, tags } = await this.fetchTags();
    if (!current() || !this.loaded || this.original !== original || this.refreshRequired || this.changeBusy()) return;
    if (revision === this.revision && (this.form.dirty ||
        (tags.length === original.length && tags.every((tag, index) => tag === original[index])))) return;
    if (!this.form.dirty) return this.applyTags(revision, tags);
    this.refreshRequired = true;
    await this.refreshConflict();
  }

  private async fetchTags() {
    const result = await this.apollo.query({
      query: approvalTagSettings, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    if (result.error) throw result.error;
    const record = result.data?.settings?.items?.[0];
    const tags: unknown = record?.value;
    if (!record?.writeTarget || !Array.isArray(tags) || tags.some(tag => typeof tag !== "string")) {
      throw new Error("Missing approval tag settings");
    }
    return { revision: record.writeTarget.revision, tags: tags as string[] };
  }

  private async readSettings(): Promise<void> {
    const { revision, tags } = await this.fetchTags();
    this.applyTags(revision, tags);
  }

  private applyTags(revision: string, tags: string[]): void {
    this.original = [...tags];
    this.revision = revision;
    this.form.reset({ tags: [...tags] });
    if (this.can(this.permission)) this.form.enable();
    this.refreshRequired = false;
    this.loaded = true;
  }

  async refreshConflict(): Promise<void> {
    if (!this.refreshRequired || this.refreshing()) return;
    this.refreshing.set(true);
    try {
      if (await this.mutation.confirmRefresh()) await this.readSettings();
    } catch {
      this.msgSrv.warning(this.I18N.ApprovalFlows.tags.readbackFailed);
    } finally {
      this.refreshing.set(false);
    }
  }

  readonly save = async (): Promise<boolean> => {
    if (!this.loaded || this.refreshRequired || this.refreshing() || !this.can(this.permission)) return false;
    const tags = this.form.controls.tags.value.map(tag => tag.trim());
    if (tags.some(tag => !tag) || new Set(tags).size !== tags.length) {
      this.msgSrv.warning(this.I18N.ApprovalFlows.tags.invalid);
      return false;
    }
    const result = await this.mutation.run(saveApprovalFlowTags, { tags, revision: this.revision }, data =>
      data.saveApprovalFlowTags?.length === tags.length && tags.every((tag, index) => data.saveApprovalFlowTags[index] === tag),
    );
    if (!result) {
      if (this.mutation.conflicted) {
        this.refreshRequired = true;
        await this.refreshConflict();
      }
      return false;
    }
    this.form.controls.tags.setValue(tags);
    this.msgSrv.success(this.I18N.ApprovalFlows.tags.saved);
    return true;
  };
}
