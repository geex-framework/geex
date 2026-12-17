import { Component, ViewChild } from "@angular/core";
import { SFComponent, SFSchema, SFUISchema } from "@delon/form";

import { FormControl } from "@angular/forms";
import { EditPageLayoutComponent, geex, RoutedEditComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { EditSettingRequest } from "@/gql";
import { SettingDefinition } from "@/gql";
import { SettingScopeEnumeration } from "@/gql";
import { settings, editSetting, restoreTenantSettingInheritance } from "../graphql/operations.gql";
import type { SettingBrief, SettingDetail } from "../graphql/operations.gql";
import { NzCodeEditorModule } from "ng-zorro-antd/code-editor";
type SettingEditFormSchema = Pick<EditSettingRequest, "scope" | "scopedKey" | "value">;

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
        })
        .firstValuePromise();
      if (params !== this.params()) return;
      const setting = res.data.settings.items[0];
      if (!setting) return this.close();
      const controls = {
        scope: new FormControl(setting.scope),
        scopedKey: new FormControl(setting.scopedKey),
        value: new FormControl(setting.value),
      };
      this.bindForm(this.fb.build(controls));
      this.entity = setting;
    }
  }
  routeParamsMappings: RouteParamsMappings<{ name?: SettingDefinition }> = {
    name: { position: "pathParams", default: undefined },
  };
  name: SettingDefinition;
  @ViewChild("sf")
  readonly sf!: SFComponent;
  schema: SFSchema = this.buildSchema();
  ui: SFUISchema = {
    "*": {
      spanLabel: 3,
    },
  };

  private buildSchema(): SFSchema {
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
            language: "json",
            change: (text: string) => this.entityForm?.controls.value.setValue(text),
          },
        },
      } as { [key in keyof EditSettingRequest]: SFSchema },
      required: ["name" /*'settingType', 'fullname'*/],
    };
  }

  protected override get fallbackUrl(): string { return "/settings"; }

  resetValue(): void {
    this.sf.reset();
    this.entityForm?.reset(this.draft.original);
  }

  async submit(value: Partial<EditSettingRequest>): Promise<void> {
    if (!this.entity) return;
    const original = this.entity.value;
    let next = value.value;
    if (original == null && next === "") next = null;
    if (original != null && typeof original !== "string" && typeof next === "string") {
      try {
        next = JSON.parse(next);
      } catch {
        this.msgSrv.error(this.I18N.Settings.invalidJson);
        return;
      }
    }
    const tenantCode = geex.multiTenant.current()?.code;
    const tenantOverride = tenantCode && this.entity.validScopes.includes(SettingScopeEnumeration.Tenant);
    const entity = this.entity;
    const name = entity.name;
    await this.draft.save(async () => {
      const result = await this.mutation.run(
        editSetting,
        {
          request: {
            name: name,
            scope: tenantOverride ? SettingScopeEnumeration.Tenant : entity.scope,
            scopedKey: tenantOverride ? tenantCode : entity.scopedKey,
            value: next,
          },
        },
        data => data.editSetting?.name === name,
      );
      if (!result) return false;
      this.msgSrv.success(this.I18N.Settings.editSuccess);
      await geex.settings.init(true);
      return true;
    }, this.fallbackUrl);
  }

  async restoreInheritance(): Promise<void> {
    await this.draft.save(async () => {
      const result = await this.mutation.run(
        restoreTenantSettingInheritance,
        { name: this.name, tenantCode: geex.multiTenant.current()?.code },
        data => data.restoreTenantSettingInheritance === true,
      );
      if (!result) return false;
      this.msgSrv.success(this.I18N.Settings.editSuccess);
      await geex.settings.init(true);
      return true;
    }, this.fallbackUrl);
  }
}
