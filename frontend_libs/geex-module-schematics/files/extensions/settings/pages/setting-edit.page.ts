import { Component, computed, signal, ViewChild } from "@angular/core";
import { FormControl } from "@angular/forms";
import { SFComponent, SFSchema, SFUISchema } from "@delon/form";
import { DetailPageLayoutComponent, EditLoadErrorComponent, EditPageLayoutComponent, geex, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { EditSettingRequest } from "@/gql";
import { SettingDefinition, SettingScopeEnumeration } from "@/gql";
import { settingWriteTarget } from "@geexcode/geex-extensions-settings";
import { settings, editSetting, restoreTenantSettingInheritance } from "../graphql/operations.gql";
import type { SettingBrief, SettingDetail } from "../graphql/operations.gql";
import { NzCodeEditorModule } from "ng-zorro-antd/code-editor";

type SettingEditFormSchema = Pick<EditSettingRequest, "value">;

@Component({
  selector: "app-settings-edit",
  templateUrl: "./setting-edit.page.html",
  standalone: true,
  styles: [
    `
      ::ng-deep .editor {
        height: 55vh;
      }
      ::ng-deep .monaco-editor .view-line > span {
        width: 0;
        display: block;
      }
    `,
  ],
  imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent, DetailPageLayoutComponent, NzCodeEditorModule],
})
export class SettingEditComponent extends RoutedEditComponent<
  { id?: string; name?: SettingDefinition },
  SettingBrief & SettingDetail,
  SettingEditFormSchema
> {
  override async onRouted(params: { name?: SettingDefinition }) {
    this.name = params.name;
    this.title.set(params.name ? this.I18N.Settings.settingDefinition.get(params.name) || params.name : this.I18N.Settings.editTitle);
    if (params.name) {
      const res = await this.apollo
        .query({
          query: settings,
          variables: {
            request: {},
            filter: {
              name: {
                eq: params.name,
              },
            },
            includeDetail: true,
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        })
        .firstValuePromise();
      if (params !== this.params()) return;
      if (res.error) throw res.error;
      const items = res.data?.settings?.items;
      if (!Array.isArray(items)) throw new Error("Missing settings.items");
      if (!items.length) return this.close();
      const setting = items[0];
      if (setting?.name !== params.name) throw new Error("Unexpected setting detail");
      this.schema = this.buildSchema(setting.value);
      const controls = {
        value: new FormControl(setting.value),
      };
      this.bindForm(this.fb.build(controls));
      this.target = settingWriteTarget(setting, SettingScopeEnumeration, geex.multiTenant.current()?.code, geex.authentication.user()?.id);
      // SF holds this formData reference for reset. Keep a writable copy outside the Apollo result.
      this.entity = { ...setting };
      this.refreshRequired.set(false);
      this.readbackFailed.set(false);
    }
  }
  routeParamsMappings: RouteParamsMappings<{ name?: SettingDefinition }> = {
    name: { position: "pathParams", default: undefined },
  };
  name: SettingDefinition;
  target?: ReturnType<typeof settingWriteTarget<SettingScopeEnumeration>>;
  readonly restoring = signal(false);
  readonly readbackFailed = signal(false);
  readonly refreshRequired = signal(false);
  private readonly refreshing = signal(false);
  readonly busy = computed(() => this.restoring() || this.refreshing());
  @ViewChild("sf")
  readonly sf!: SFComponent;
  schema!: SFSchema;
  ui: SFUISchema = {
    "*": {
      spanLabel: 3,
    },
  };

  private isJsonValue(value: unknown): boolean {
    return value != null && typeof value !== "string";
  }

  private buildSchema(value: unknown): SFSchema {
    return {
      properties: {
        name: {
          type: "string",
          title: this.I18N.Settings.columnName,
          readOnly: true,
        },
        value: {
          type: "string",
          title: this.I18N.Settings.columnValue,
          ui: {
            widget: "code-editor",
            language: this.isJsonValue(value) ? "json" : "plaintext",
            change: (text: string) => {
              const field = this.entityForm?.controls.value;
              if (!field || field.value === text) return;
              field.setValue(text);
              field.markAsDirty();
            },
          },
        },
      },
      required: ["name"],
    };
  }

  protected override get fallbackUrl(): string { return "/settings"; }

  resetValue(): void {
    this.sf.reset();
    this.entityForm?.reset({ value: this.entity?.value });
  }

  async refreshConflict(): Promise<void> {
    const params = this.params();
    if (!this.refreshRequired() || this.busy()) return;
    this.refreshing.set(true);
    try {
      if (await this.mutation.confirmRefresh() && params === this.params()) await this.readback(params);
    } finally {
      this.refreshing.set(false);
    }
  }

  readonly save = async (form: GeexTypedFormGroup<SettingEditFormSchema>): Promise<boolean> => {
    const target = this.target;
    if (this.busy() || form !== this.entityForm || !this.entity || !target || !this.sf?.validator()) return false;
    if (this.refreshRequired()) {
      await this.refreshConflict();
      return false;
    }
    const original = this.entity.value;
    let next = this.sf.value.value;
    if (original == null && next === "") next = null;
    if (this.isJsonValue(original) && typeof next === "string") {
      try {
        next = JSON.parse(next);
      } catch {
        this.msgSrv.error(this.I18N.Settings.invalidJson);
        return false;
      }
    }
    const entity = this.entity;
    const name = entity.name;
    const result = await this.mutation.run(
      editSetting,
      {
        request: { name, ...target, value: next },
      },
      data => data.editSetting?.name === name,
    );
    if (!result) {
      if (form === this.entityForm && this.mutation.conflicted) {
        this.refreshRequired.set(true);
        await this.refreshConflict();
      }
      return false;
    }
    entity.value = result.editSetting.value;
    form.controls.value.setValue(entity.value);
    if (target.scope === SettingScopeEnumeration.Tenant && entity.validScopes.includes(SettingScopeEnumeration.Global)) {
      entity.canRestoreTenantInheritance = true;
    }
    this.msgSrv.success(this.I18N.Settings.editSuccess);
    await geex.settings.init(true);
    return true;
  };

  async restoreInheritance(): Promise<void> {
    const tenantCode = geex.multiTenant.current()?.code;
    if (this.refreshRequired() || !tenantCode || !this.entity?.canRestoreTenantInheritance || this.dirty || this.saving || this.restoring()) return;
    const params = this.params();
    this.restoring.set(true);
    try {
      const result = await this.mutation.run(
        restoreTenantSettingInheritance,
        { name: this.name, tenantCode },
        data => data.restoreTenantSettingInheritance === true,
      );
      if (!result) return;
      if (this.params() === params) {
        // The tenant override no longer exists, even if the next read fails.
        this.entity = undefined;
        this.entityForm = undefined;
        this.target = undefined;
        this.invalidateOrigin();
      }
      this.msgSrv.success(this.I18N.Settings.editSuccess);
      await geex.settings.init(true);
      if (this.params() === params) await this.readback(params);
    } finally {
      this.restoring.set(false);
    }
  }

  async retryReadback(): Promise<void> {
    if (!this.readbackFailed() || this.restoring()) return;
    this.restoring.set(true);
    try {
      await this.readback(this.params());
    } finally {
      this.restoring.set(false);
    }
  }

  private async readback(params: { name?: SettingDefinition }): Promise<void> {
    try {
      await this.onRouted(params);
    } catch {
      if (this.params() === params) this.readbackFailed.set(true);
    }
  }
}
