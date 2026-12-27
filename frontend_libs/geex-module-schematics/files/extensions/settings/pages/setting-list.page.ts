import { computed, Component } from "@angular/core";
import { STColumn } from "@delon/abc/st";

import { GeexFilterBarComponent, RoutedListComponent } from "@geexcode/geex-angular";
import { RouteParamsMappings } from "@geexcode/geex-angular";
import { AppPermission } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { ListPageLayoutComponent } from "@geexcode/geex-angular";
import { settings } from "../graphql/operations.gql";
import type { SettingBrief } from "../graphql/operations.gql";

export interface SettingListParams {
  pi: number;
  ps: number;
  name?: string;
  tenantCode?: string;
}

@Component({
  selector: "app-setting-list",
  templateUrl: "./setting-list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
})
export class SettingListComponent extends RoutedListComponent<SettingListParams, SettingBrief> {
  protected override readonly changeTypes = ["Setting"];
  override readonly columns = computed<STColumn<SettingBrief>[]>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    {
      title: this.I18N.Settings.columnName,
      width: 264,
      fixed: "left",
      index: "name",
      format: item => {
        return this.I18N.Settings.settingDefinition.get(item.name) || item.name;
      },
    },
    {
      title: this.I18N.Settings.columnValue,
      index: "value",
      width: 424,
      exportValue: item => item.isSet ? JSON.stringify(item.value, null, 2) ?? "" : this.I18N.Settings.unset,
      format: item => item.isSet ? JSON.stringify(item.value) ?? "" : this.I18N.Settings.unset,
    },
    {
      title: this.I18N.Settings.columnActions,
      buttons: [
        {
          icon: "edit",
          acl: AppPermission.settings_mutation_editSetting,
          text: this.I18N.Common.action.edit,
          iif: item => !!item.writeTarget,
          iifBehavior: "disabled",
          click: (item: SettingBrief) => this.tabs.open(["edit", item.name], { relativeTo: this.route }),
        },
      ],
    },
  ]);
  override routeParamsMappings: RouteParamsMappings<SettingListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    name: { position: "queryParams", default: "" },
    tenantCode: { position: "pathParams", default: undefined },
  };
  override async onRouted(params: SettingListParams) {
    const label = this.I18N.Settings.listTitle;
    this.title.set(params.tenantCode ? `${label} (${params.tenantCode})` : label);
    await super.onRouted(params);
  }

  protected override async loadPage(params: SettingListParams) {
    const res = await this.apollo
      .query({
        query: settings,
        errorPolicy: "none",
        variables: {
          request: { filterByName: params.name, tenantCode: params.tenantCode },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          includeDetail: false,
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return res.data["settings"];
  }
}
