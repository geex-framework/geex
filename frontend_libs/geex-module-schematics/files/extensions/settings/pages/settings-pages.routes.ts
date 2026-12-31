import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { inject } from "@angular/core";
import { Routes } from "@angular/router";
import { multiTenantEnabledCanMatch } from "@geexcode/geex-extensions-multi-tenant";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";
import { WidgetRegistry } from "@delon/form";

import { SFCodeEditorWidget } from "@/shared/ui/widgets/code-editor.widget";
import { SettingEditComponent } from "./setting-edit.page";
import { SettingListComponent } from "./setting-list.page";

const initSfCodeEditorWidget = {
  init: () => {
    inject(WidgetRegistry).register(SFCodeEditorWidget.KEY, SFCodeEditorWidget);
  },
};

const editSettingRoute = {
  component: SettingEditComponent,
  canActivate: [aclCanActivate],
  data: { pageIcon: "edit", tab: { reuse: "path" }, guard: AppPermission.settings_mutation_editSetting, guard_url: "/exception/403" },
  canDeactivate: [canLeaveGeexEdit],
  resolve: initSfCodeEditorWidget,
};

export const settingsPagesRoutes: Routes = [
  {
    path: "",
    component: SettingListComponent,
  },
  { path: "edit", redirectTo: "", pathMatch: "full" },
  { path: "edit/:name", ...editSettingRoute },
  {
    path: "tenant/:tenantCode",
    canMatch: [multiTenantEnabledCanMatch],
    component: SettingListComponent,
    canActivate: [aclCanActivate],
    data: { tab: { reuse: "path" }, guard: AppPermission.settings_mutation_editSetting, guard_url: "/exception/403" },
  },
  { path: "tenant/:tenantCode/edit/:name", canMatch: [multiTenantEnabledCanMatch], ...editSettingRoute },
];
