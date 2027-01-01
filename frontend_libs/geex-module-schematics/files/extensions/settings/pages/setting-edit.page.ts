import { Component, computed, signal, ViewChild } from "@angular/core";
import { isEqual } from "lodash-es";
import { FormControl } from "@angular/forms";
import { SFComponent, SFSchema, SFUISchema } from "@delon/form";
import { DetailPageLayoutComponent, EditLoadErrorComponent, EditPageLayoutComponent, GeexFieldTextDirective, type GeexFieldText, geex, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { EditSettingRequest } from "@/gql";
import { SettingDefinition } from "@/gql";
import { settings, editSetting, restoreTenantSettingInheritance } from "../graphql/operations.gql";
import type { SettingBrief, SettingDetail } from "../graphql/operations.gql";
import { NzCodeEditorModule } from "ng-zorro-antd/code-editor";

type SettingEditParams = { id?: string; name?: SettingDefinition; tenantCode?: string };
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
  imports: [SharedModule, GeexFieldTextDirective, EditLoadErrorComponent, EditPageLayoutComponent, DetailPageLayoutComponent, NzCodeEditorModule],
})
export class SettingEditComponent extends RoutedEditComponent<
  SettingEditParams,
  SettingBrief & SettingDetail,
  SettingEditFormSchema
> {
  protected override readonly changeTypes = ["Setting"];
  readonly multiTenant = geex.multiTenant;

  settingLabel(name: SettingDefinition, tenantCode?: string): string {
    const label = this.I18N.Settings.settingDefinition.get(name) || name;
    return tenantCode ? `${label} (${tenantCode})` : label;
  }

  override async onRouted(params: SettingEditParams) {
    this.name = params.name;
    this.title.set(params.name ? this.settingLabel(params.name, params.tenantCode) : this.I18N.Settings.editTitle);
    if (params.name) {
      const setting = await this.readSetting(params.name, params.tenantCode);
      if (params !== this.params()) return;
      if (!setting) return this.close();
      this.applySetting(setting);
    }
  }

  protected override changeBusy(): boolean {
    return super.changeBusy() || this.busy();
  }

  protected override async checkDataChange(current: () => boolean): Promise<void> {
    const params = this.params(), previous = this.entity;
    if (!params.name || !previous || this.refreshRequired()) return;
    const setting = await this.readSetting(params.name, params.tenantCode);
    if (!current() || params !== this.params() || previous !== this.entity || this.changeBusy() || this.refreshRequired()) return;
    if (this.verifySavedLayer && this.acceptCommittedLayer(setting)) return;
    if (isEqual(previous, setting)) return;
    if (!this.dirty) {
      if (!setting) return this.close();
      this.applySetting(setting);
      return;
    }
    // Inherited values can change independently of the layer this draft will write.
    if (!this.verifySavedLayer && setting && isEqual(this.target, setting.writeTarget)) return;
    this.refreshRequired.set(true);
    await this.refreshConflict();
  }

  private async readSetting(name: SettingDefinition, tenantCode?: string) {
    const res = await this.apollo
      .query({
        query: settings,
        variables: {
          request: tenantCode == null ? {} : { tenantCode },
          filter: {
            name: {
              eq: name,
            },
          },
          includeDetail: true,
        },
        fetchPolicy: "no-cache",
        errorPolicy: "none",
      })
      .firstValuePromise();
    if (res.error) throw res.error;
    const items = res.data?.settings?.items;
    if (!Array.isArray(items)) throw new Error("Missing settings.items");
    if (!items.length) return;
    const setting = items[0];
    if (setting?.name !== name) throw new Error("Unexpected setting detail");
    if (tenantCode != null && (setting.writeTarget?.scope !== "Tenant" || setting.writeTarget.scopedKey !== tenantCode)) {
      throw new Error("Unexpected tenant setting target");
    }
    return setting;
  }

  editorData!: Pick<SettingBrief, "name" | "value">;

  private editorValue(setting: SettingBrief) {
    return setting.valueFormat === "Json" && typeof setting.value === "string"
      ? JSON.stringify(setting.value)
      : setting.value;
  }

  private applySetting(setting: SettingBrief & SettingDetail) {
    this.conversionPreview.set(null);
    this.schema = this.buildSchema(setting.valueFormat);
    // SF resets from its input object. Keep editor text separate from the typed value used for conflict checks.
    this.editorData = { name: setting.name, value: this.editorValue(setting) };
    const controls = {
      value: new FormControl(this.editorData.value),
    };
    this.bindForm(this.fb.build(controls));
    this.target = setting.writeTarget;
    this.verifySavedLayer = false;
    this.entity = { ...setting };
    this.refreshRequired.set(false);
    this.readbackFailed.set(false);
  }

  // editSetting returns the normalized value before commit. An inherited value may also change scope and ID.
  private verifySavedLayer = false;

  private acceptCommittedLayer(latest?: SettingBrief & SettingDetail): boolean {
    const saved = this.entity;
    const layer = latest?.writeTarget;
    if (!saved || !latest?.isSet || !layer?.revision || layer.scope !== this.target?.scope ||
        layer.scopedKey !== this.target.scopedKey || latest.scope !== layer.scope ||
        latest.valueFormat !== saved.valueFormat || !isEqual(latest.value, saved.value)) return false;
    this.target = layer;
    saved.id = latest.id;
    saved.scope = latest.scope;
    saved.writeTarget = layer;
    if (layer.scope === "Tenant") saved.restoreRevision = latest.restoreRevision;
    this.verifySavedLayer = false;
    return true;
  }

  private async verifyCommit(): Promise<boolean> {
    const params = this.params(), saved = this.entity;
    this.refreshing.set(true);
    let latest: (SettingBrief & SettingDetail) | undefined;
    try {
      latest = await this.readSetting(saved.name, params.tenantCode);
    } catch {
      if (params === this.params() && saved === this.entity) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      return false;
    } finally {
      this.refreshing.set(false);
    }
    if (params !== this.params() || saved !== this.entity) return false;
    if (this.acceptCommittedLayer(latest)) return true;
    this.refreshRequired.set(true);
    await this.refreshConflict();
    return false;
  }

  routeParamsMappings: RouteParamsMappings<SettingEditParams> = {
    tenantCode: { position: "pathParams", default: undefined },
    name: { position: "pathParams", default: undefined },
  };
  name: SettingDefinition;
  target?: SettingBrief["writeTarget"];
  readonly restoring = signal(false);
  readonly readbackFailed = signal(false);
  readonly refreshRequired = signal(false);
  private readonly refreshing = signal(false);
  readonly busy = computed(() => this.restoring() || this.refreshing());
  @ViewChild("sf")
  readonly sf!: SFComponent;
  readonly fieldText = computed(() => ({
    name: { title: this.I18N.Settings.columnName },
    value: { title: this.I18N.Settings.columnValue },
  } satisfies Record<"name" | "value", GeexFieldText>));
  schema!: SFSchema;
  ui: SFUISchema = {
    "*": {
      spanLabel: 3,
    },
  };

  readonly conversionPreview = signal<string | null>(null);

  get needsConversion(): boolean {
    return this.entity?.valueFormat === "JsonArray" && typeof this.entity.value === "string";
  }

  private buildSchema(format: SettingBrief["valueFormat"]): SFSchema {
    return {
      properties: {
        name: {
          type: "string",
          readOnly: true,
        },
        value: {
          type: "string",
          ui: {
            widget: "code-editor",
            language: format === "Text" ? "plaintext" : "json",
            change: (text: string) => {
              this.conversionPreview.set(null);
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

  protected override get fallbackUrl(): string {
    const code = this.params().tenantCode;
    return code ? "/settings/tenant/" + encodeURIComponent(code) : "/settings";
  }

  resetValue(): void {
    this.conversionPreview.set(null);
    this.sf.reset();
    this.entityForm?.reset({ value: this.editorData.value });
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
    if (this.busy() || form !== this.entityForm || !this.entity || !this.target || !this.sf?.validator()) return false;
    if (this.refreshRequired()) {
      await this.refreshConflict();
      return false;
    }
    const original = this.entity.value;
    let next = this.sf.value.value;
    if (original == null && next === "") next = null;
    if (this.entity.valueFormat !== "Text" && typeof next === "string") {
      try {
        next = JSON.parse(next);
      } catch {
        this.msgSrv.error(this.I18N.Settings.invalidJson);
        return false;
      }
    }
    if (this.entity.valueFormat === "JsonArray" && next !== null && !Array.isArray(next)) {
      this.msgSrv.error(this.I18N.Settings.invalidArray);
      return false;
    }
    if (this.needsConversion) {
      const preview = JSON.stringify(next, null, 2);
      if (this.conversionPreview() !== preview) {
        this.conversionPreview.set(preview);
        return false;
      }
    }
    if ((this.target.revision || this.verifySavedLayer) && isEqual(original, next)) {
      this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
      return false;
    }
    if (this.verifySavedLayer && !await this.verifyCommit()) return false;
    const target = this.target;
    const entity = this.entity;
    const name = entity.name;
    const result = await this.mutation.run(
      editSetting,
      {
        request: { name, scope: target.scope, scopedKey: target.scopedKey, revision: target.revision, value: next },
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
    if (form !== this.entityForm) return false;
    this.conversionPreview.set(null);
    entity.value = result.editSetting.value;
    this.editorData.value = this.editorValue(entity);
    form.controls.value.setValue(this.editorData.value);
    entity.isSet = true;
    this.verifySavedLayer = true;
    this.msgSrv.success(this.I18N.Settings.editSuccess);
    if (!this.params().tenantCode) await geex.settings.init(true);
    return true;
  };

  async restoreInheritance(): Promise<void> {
    if (!this.multiTenant.enabled()) return;
    const params = this.params();
    const tenantCode = params.tenantCode ?? geex.multiTenant.current()?.code;
    if (this.refreshRequired() || !tenantCode || !this.entity?.restoreRevision || this.dirty || this.saving || this.busy()) return;
    if (this.verifySavedLayer && !await this.verifyCommit()) return;
    const revision = this.entity?.restoreRevision;
    if (!revision || this.dirty || params !== this.params()) return;
    this.restoring.set(true);
    try {
      const result = await this.mutation.run(
        restoreTenantSettingInheritance,
        { name: this.name, tenantCode, revision },
        data => data.restoreTenantSettingInheritance === true,
      );
      if (!result) {
        if (this.mutation.conflicted && this.params() === params) {
          this.refreshRequired.set(true);
          if (await this.mutation.confirmRefresh() && this.params() === params) await this.readback(params);
        }
        return;
      }
      if (this.params() === params) {
        // The tenant override no longer exists, even if the next read fails.
        this.entity = undefined;
        this.entityForm = undefined;
        this.target = undefined;
        this.invalidateOrigin();
      }
      this.msgSrv.success(this.I18N.Settings.editSuccess);
      if (!params.tenantCode) await geex.settings.init(true);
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

  private async readback(params: SettingEditParams): Promise<void> {
    try {
      await this.onRouted(params);
    } catch {
      if (this.params() === params) this.readbackFailed.set(true);
    }
  }
}
