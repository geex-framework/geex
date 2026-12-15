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
}

@Component({
  selector: "app-setting-list",
  templateUrl: "./setting-list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
})
export class SettingListComponent extends RoutedListComponent<SettingListParams, SettingBrief> {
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
      width: "10%",
      index: "name",
      format: item => {
        return this.I18N.Settings.settingDefinition.get(item.name);
      },
    },
    {
      title: this.I18N.Settings.columnValue,
      index: "value",
      exportValue: item => JSON.stringify(item.value, null, 2) ?? "",
      format(item, col, index) {
        const itemValueJsonString = JSON.stringify(item.value, null, 2) ?? "";
        if (itemValueJsonString.length <= 100) {
          return itemValueJsonString;
        }
        return itemValueJsonString.substring(0, 100) + "...";
      },
    },
    {
      title: this.I18N.Settings.columnActions,
      width: 200,
      buttons: [
        {
          icon: "edit",
          acl: AppPermission.settings_mutation_editSetting,
          text: this.I18N.Common.action.edit,
          click: (item: SettingBrief) => this.tabs.open(["edit", item.name], { relativeTo: this.route }),
        },
      ],
    },
  ]);
  override routeParamsMappings: RouteParamsMappings<SettingListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    name: { position: "queryParams", default: "" },
  };
  override async onRouted(params: SettingListParams) {
    this.title.set(this.I18N.Settings.listTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: SettingListParams) {
    let res = await this.apollo
      .query({
        query: settings,
        variables: {
          request: { filterByName: params.name },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          includeDetail: false,
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return res.data["settings"];
  }

  selectChange(data: SettingBrief[]): void {
    //console.log(data);
  }

}
