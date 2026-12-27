import { Component, computed, inject, TemplateRef, viewChild } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { FavoriteButtonComponent } from "@geexcode/geex-extensions-favorites";

import { approvalListFilter } from "../list-filter";
import { flowHeaderStatus } from "./header-status";
import { StartApprovalFlowService } from "../../components/start-flow/start-flow.component";
import { approvalFlowTags, approvalFlows, type ApprovalFlowBrief } from "../../graphql/operations.gql";

import { ApprovalFlowStatus, SortEnumType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

type Params = {
  pi: number;
  ps: number;
  filterText: string;
  tag: string | null;
  filterOrgCodes: string[];
  filterStatus: ApprovalFlowStatus | null;
  filterArchived: boolean | null;
  activeAuditUserId: string | null;
  stakeholderUserId: string | null;
};

@Component({
  selector: "app-approval-flow-inbox-list",
  standalone: true,
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent, FavoriteButtonComponent],
  templateUrl: "./list.page.html",
  styles: [`
    .flow-name { display: flex; gap: 6px; align-items: center; }
    .flow-text { display: block; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  `],
})
export class InboxListPage extends RoutedListComponent<Params, ApprovalFlowBrief> {
  protected override readonly changeTypes = ["ApprovalFlow"];
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filterText: { position: "queryParams", default: "" },
    tag: { position: "queryParams", default: null, type: "string" },
    filterOrgCodes: { position: "queryParams", default: [] },
    filterStatus: { position: "queryParams", default: null },
    filterArchived: { position: "queryParams", default: null },
    activeAuditUserId: { position: "queryParams", default: null, type: "string" },
    stakeholderUserId: { position: "queryParams", default: null, type: "string" },
  };
  private readonly startFlow = inject(StartApprovalFlowService);
  private readonly progressTpl = viewChild<TemplateRef<{ $implicit: ApprovalFlowBrief; index: number }>>("progressTpl");
  private readonly nameTpl = viewChild<TemplateRef<{ $implicit: ApprovalFlowBrief; index: number }>>("nameTpl");
  private readonly descriptionTpl = viewChild<TemplateRef<{ $implicit: ApprovalFlowBrief; index: number }>>("descriptionTpl");
  readonly columns = computed<STColumn<ApprovalFlowBrief>[]>(() => {
    const name = this.nameTpl();
    const progress = this.progressTpl();
    const description = this.descriptionTpl();
    if (!name || !progress || !description) return [];
    return [
      { title: "", type: "checkbox", width: 32, index: "checked", fixed: "left" },
      { title: this.I18N.ApprovalFlows.name, index: "name", width: 232, fixed: "left", render: name },
      { title: this.I18N.ApprovalFlows.description, index: "description", width: 240, render: description },
      { title: this.I18N.ApprovalFlows.tags.label, width: 144, format: item => item.tags.join(" / ") },
      { title: this.I18N.ApprovalFlows.orgCode, index: "orgCode", width: 148 },
      {
        title: this.I18N.ApprovalFlows.inboxStatus,
        index: "status", width: 104,
        className: "text-center",
        format: item => this.statusLabel(item.status),
      },
      {
        title: this.I18N.ApprovalFlows.progress,
        render: progress,
        className: "text-center",
        exportValue: item => this.progressPercent(item) + "%",
        width: 132,
      },
      {
        title: this.I18N.ApprovalFlows.archiveStatus, width: 104, className: "text-center",
        format: item => item.archivedAt ? this.I18N.ApprovalFlows.archived : this.I18N.ApprovalFlows.notArchived,
      },
      { title: this.I18N.ApprovalFlows.createdOn, index: "createdOn", type: "date" },
      {
        title: this.I18N.ApprovalFlows.actions,
        fixed: "right",
        buttons: [
          {
            text: this.I18N.Common.action.edit,
            iif: item => !!item.canEdit,
            click: item => this.tabs.open(["/approval-flows/inbox", item.id, "edit"]),
          },
        ],
      },
    ];
  });
  tags: string[] = [];
  readonly statusOptions = [ApprovalFlowStatus.Processing, ApprovalFlowStatus.Finished, ApprovalFlowStatus.Closed];
  readonly filterSummary = computed(() => {
    const { filterOrgCodes, filterArchived, activeAuditUserId, stakeholderUserId } = this.params();
    const labels = this.I18N.ApprovalFlows;
    const summary: string[] = [];
    if (filterOrgCodes?.length) summary.push(labels.orgCode + " " + filterOrgCodes.join(", "));
    if (filterArchived != null) summary.push(labels.archiveStatus + " " + (filterArchived ? labels.archived : labels.notArchived));
    if (activeAuditUserId) summary.push(labels.activeAuditor);
    if (stakeholderUserId) summary.push(labels.stakeholder);
    return summary;
  });

  override async ngOnInit(): Promise<void> {
    await super.ngOnInit();
    void this.apollo
      .query({ query: approvalFlowTags, fetchPolicy: "no-cache" })
      .firstValuePromise()
      .then(result => {
        this.tags = result.data.approvalFlowTags;
        this.cdr.markForCheck();
      });
  }

  progressPercent(item: ApprovalFlowBrief): number {
    if (item.status === ApprovalFlowStatus.Finished) {
      return 100;
    }
    const nodes = (item.nodes ?? []).filter((node): node is NonNullable<typeof node> => !!node?.isEffective);
    if (!nodes.length) {
      return 0;
    }
    const approved = nodes.filter(node => !!node.nodeStatus?.isApproved).length;
    return Math.round((approved / nodes.length) * 100);
  }

  progressStatus(item: ApprovalFlowBrief): "success" | "exception" | "active" | "normal" {
    if (item.status === ApprovalFlowStatus.Closed) {
      return "exception";
    }
    if (item.status === ApprovalFlowStatus.Finished) {
      return "success";
    }
    return "active";
  }

  progressTooltip(item: ApprovalFlowBrief): string {
    const statusLabel = this.statusLabel(item.status);
    return this.I18N.ApprovalFlows.progressTooltip
      .replace("{status}", () => statusLabel)
      .replace("{percent}", String(this.progressPercent(item)));
  }

  statusLabel(status: ApprovalFlowStatus | string): string {
    return flowHeaderStatus(status, this.I18N.ApprovalFlows).label;
  }

  override async onRouted(params: Params) {
    this.title.set(this.I18N.ApprovalFlows.inboxTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    const result = await this.apollo
      .query({
        query: approvalFlows,
        errorPolicy: "none",
        variables: {
          filter: approvalListFilter(params),
          request: {
            status: params.filterStatus, archived: params.filterArchived, tag: params.tag,
            activeAuditUserId: params.activeAuditUserId, stakeholderUserId: params.stakeholderUserId,
          },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          sort: this.pageSort([{ createdOn: SortEnumType.descend }]),
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return result.data.approvalFlow;
  }

  openDetail(item: ApprovalFlowBrief) {
    return this.tabs.open(["/approval-flows/inbox", item.id]);
  }

  start(): void {
    let created = false;
    const dialog = this.startFlow.open({ onCreated: () => { created = true; } });
    dialog.afterClose.subscribe(() => {
      if (created) void this.refresh();
    });
  }
}
