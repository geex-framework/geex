import { computed, Component } from "@angular/core";
import { STColumn } from "@delon/abc/st";
import { geex, GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { AuditLogItem } from "@geexcode/geex-extensions-audit-logs";

export interface AuditLogsListParams {
  pi: number;
  ps: number;
  traceId: string;
}

@Component({
  selector: "app-audit-logs-list",
  standalone: true,
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent],
  templateUrl: "./audit-logs-list.page.html",
})
export class AuditLogsListPage extends RoutedListComponent<AuditLogsListParams, AuditLogItem> {
  override readonly columns = computed<STColumn<AuditLogItem>[]>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    { title: this.I18N.AuditLogs.columnOperation, index: "operationName", width: 244, fixed: "left" },
    { title: this.I18N.AuditLogs.columnType, index: "operationType", width: 128, className: "text-center" },
    { title: this.I18N.AuditLogs.columnSuccess, index: "isSuccess", type: "yn" },
    { title: this.I18N.AuditLogs.columnOperator, index: "operatorId", width: 224 },
    { title: this.I18N.AuditLogs.traceId, index: "traceId", width: 276 },
    { title: this.I18N.AuditLogs.columnClientIp, index: "clientIp", width: 156 },
    { title: this.I18N.AuditLogs.columnCreatedOn, index: "createdOn", type: "date" },
  ]);

  override routeParamsMappings: RouteParamsMappings<AuditLogsListParams> = {
    traceId: { position: "queryParams", default: "" },
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
  };

  override async onRouted(params: AuditLogsListParams) {
    this.title.set(this.I18N.AuditLogs.listTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: AuditLogsListParams) {
    const result = await geex.auditLogs.loadAuditLogs({
      skip: (params.pi - 1) * params.ps,
      take: params.ps,
      traceId: params.traceId,
    });
    return result;
  }

  batchDelete() {
    return this.batchOperation(
      "delete",
      geex.auditLogs.documents.deleteAuditLogs,
      (data, count) => Number(data.deleteAuditLogs) === count,
      { title: this.I18N.AuditLogs.confirmDelete },
    );
  }
}
