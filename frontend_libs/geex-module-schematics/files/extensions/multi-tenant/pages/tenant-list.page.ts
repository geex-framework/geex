import { firstValueFrom } from "rxjs";
import { Component, computed, inject } from "@angular/core";
import { MenuService } from "@delon/theme";

import { type tenantsResult, tenants } from "../graphql/operations.gql";
import { TenantAvailabilityComponent } from "../components/tenant-availability/tenant-availability.component";
import { TenantEditComponent } from "../components/tenant-edit/tenant-edit.component";
import { geex, GeexFilterBarComponent, RoutedListComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { STColumn } from "@delon/abc/st";

type TenantRow = NonNullable<NonNullable<tenantsResult["tenants"]>["items"]>[number];

type TenantListParams = {
  pi: number;
  ps: number;
  filter: string;
};

@Component({
  templateUrl: "./tenant-list.page.html",
  styles: [],
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule],
})
export class TenantListComponent extends RoutedListComponent<TenantListParams, TenantRow> {
  protected override readonly changeTypes = ["Tenant"];
  private readonly menus = inject(MenuService);
  override columns = computed<STColumn<TenantRow>[]>(() => [
    { title: this.I18N.MultiTenant.list.columnCode, index: "code", fixed: "left", safeType: "text" },
    { title: this.I18N.MultiTenant.list.columnName, index: "name", safeType: "text" },
    {
      title: this.I18N.MultiTenant.list.status,
      index: "isEnabled",
      className: ["text-center"],
      format: item => item.isEnabled ? this.I18N.MultiTenant.list.enabled : this.I18N.MultiTenant.list.disabled,
    },
    {
      title: this.I18N.Common.list.actions,
      className: ["text-center"],
      buttons: [
        { text: this.I18N.Common.action.edit, acl: this.AppPermission.multiTenant_mutation_editTenant, click: item => this.edit(item) },
        {
          text: this.I18N.MultiTenant.list.manageSettings,
          acl: this.AppPermission.settings_mutation_editSetting,
          iif: item => !!item.code && geex.multiTenant.selection().status === "host" &&
            this.menus.getPathByUrl("/settings", false).some(menu => menu.link === "/settings"),
          click: item => this.tabs.open(["/settings/tenant", item.code]),
        },
        {
          text: this.I18N.Common.action.disable,
          acl: this.AppPermission.multiTenant_mutation_editTenant,
          iif: item => !!item.isEnabled,
          click: item => this.setAvailability(item, false),
        },
        {
          text: this.I18N.Common.action.enable,
          acl: this.AppPermission.multiTenant_mutation_editTenant,
          iif: item => !item.isEnabled,
          click: item => this.setAvailability(item, true),
        },
      ],
    },
  ]);

  routeParamsMappings: RouteParamsMappings<TenantListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filter: { position: "queryParams", default: "" },
  };

  protected override async loadPage(params: TenantListParams) {
    let res = await this.apollo
      .query({
        query: tenants,
        errorPolicy: "none",
        variables: {
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          filter: {
            or: [{ code: { contains: params.filter } }, { name: { contains: params.filter } }],
          },
        },
      })
      .firstValuePromise();
    return res.data.tenants;
  }

  async add() {
    const changed = await firstValueFrom(this.modal.create(TenantEditComponent, {}, TenantEditComponent.formOptions), { defaultValue: false });
    if (changed) {
      await this.refresh();
    }
  }

  async setAvailability(tenant: TenantRow, isEnabled: boolean) {
    const changed = await firstValueFrom(
      this.modal.create(TenantAvailabilityComponent, { tenant, isEnabled }, TenantAvailabilityComponent.formOptions),
      { defaultValue: false },
    );
    if (!changed) return;
    if (changed === "removed") this.msgSrv.warning(this.I18N.MultiTenant.targetRemoved);
    else this.msgSrv.success(this.I18N.Common.message.operationSuccess);
    await this.refresh();
  }

  async edit(tenant: TenantRow) {
    const changed = await firstValueFrom(this.modal.create(TenantEditComponent, { tenant }, TenantEditComponent.formOptions), { defaultValue: false });
    if (!changed) return;
    if (changed === "removed") this.msgSrv.warning(this.I18N.MultiTenant.targetRemoved);
    await this.refresh();
  }
}
