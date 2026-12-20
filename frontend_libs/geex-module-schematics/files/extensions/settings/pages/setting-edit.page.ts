import { Component, signal, ViewChild } from "@angular/core";
import { FormControl } from "@angular/forms";
import { SFComponent, SFSchema, SFUISchema } from "@delon/form";
import { EditPageLayoutComponent, geex, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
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
  imports: [SharedModule, EditPageLayoutComponent, NzCodeEditorModule],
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
    }
  }
  routeParamsMappings: RouteParamsMappings<{ name?: SettingDefinition }> = {
    name: { position: "pathParams", default: undefined },
  };
  name: SettingDefinition;
  target?: ReturnType<typeof settingWriteTarget<SettingScopeEnumeration>>;
  readonly restoring = signal(false);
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

  readonly save = async (form: GeexTypedFormGroup<SettingEditFormSchema>): Promise<boolean> => {
    const target = this.target;
    if (!this.entity || !target || !this.sf?.validator()) return false;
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
    if (!result) return false;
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
    if (!tenantCode || !this.entity?.canRestoreTenantInheritance || this.dirty || this.saving || this.restoring()) return;
    const params = this.params();
    this.restoring.set(true);
    try {
      const result = await this.mutation.run(
        restoreTenantSettingInheritance,
        { name: this.name, tenantCode },
        data => data.restoreTenantSettingInheritance === true,
      );
      if (!result) return;
      this.msgSrv.success(this.I18N.Settings.editSuccess);
      await geex.settings.init(true);
      if (this.params() === params) await this.onRouted(params);
    } finally {
      this.restoring.set(false);
    }
  }
}
