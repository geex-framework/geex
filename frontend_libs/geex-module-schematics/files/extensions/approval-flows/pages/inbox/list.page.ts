import { Component, computed, inject, TemplateRef, viewChild } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { FavoriteButtonComponent } from "@geexcode/geex-extensions-favorites";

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
};

@Component({
  selector: "app-approval-flow-inbox-list",
  standalone: true,
  imports: [SharedModule, ListPageLayoutComponent, FavoriteButtonComponent],
  templateUrl: "./list.page.html",
})
export class InboxListPage extends RoutedListComponent<Params, ApprovalFlowBrief> {
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filterText: { position: "queryParams", default: "" },
    tag: { position: "queryParams", default: null },
    filterOrgCodes: { position: "queryParams", default: [] },
    filterStatus: { position: "queryParams", default: null },
    filterArchived: { position: "queryParams", default: null },
  };
  private readonly startFlow = inject(StartApprovalFlowService);
  private readonly progressTpl = viewChild<TemplateRef<{ $implicit: ApprovalFlowBrief; index: number }>>("progressTpl");
  private readonly nameTpl = viewChild<TemplateRef<{ $implicit: ApprovalFlowBrief; index: number }>>("nameTpl");
  readonly columns = computed<STColumn<ApprovalFlowBrief>[]>(() => {
    const name = this.nameTpl();
    const progress = this.progressTpl();
    if (!name || !progress) return [];
    return [
      { title: this.I18N.ApprovalFlows.name, index: "name", render: name },
      { title: this.I18N.ApprovalFlows.description, index: "description" },
      { title: this.I18N.ApprovalFlows.tags.label, format: item => item.tags.join(" / ") },
      { title: this.I18N.ApprovalFlows.orgCode, index: "orgCode" },
      {
        title: this.I18N.ApprovalFlows.inboxStatus,
        index: "status",
        format: item => this.statusLabel(item.status),
      },
      {
        title: this.I18N.ApprovalFlows.progress,
        render: progress,
        width: 180,
      },
      {
        title: this.I18N.ApprovalFlows.archiveStatus,
        format: item => item.archivedAt ? this.I18N.ApprovalFlows.archived : this.I18N.ApprovalFlows.notArchived,
      },
      { title: this.I18N.ApprovalFlows.createdOn, index: "createdOn", type: "date" },
      {
        title: this.I18N.ApprovalFlows.actions,
        buttons: [
          {
            text: this.I18N.ApprovalFlows.inboxDetail,
            click: item => this.tabs.open(["/approval-flows/inbox", item.id]),
          },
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
  readonly statusOptions = [
    { label: ApprovalFlowStatus.Processing, value: ApprovalFlowStatus.Processing },
    { label: ApprovalFlowStatus.Finished, value: ApprovalFlowStatus.Finished },
    { label: ApprovalFlowStatus.Closed, value: ApprovalFlowStatus.Closed },
  ];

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
    const nodes = (item.nodes ?? []).filter((node): node is NonNullable<typeof node> => node != null);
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
    switch (status) {
      case ApprovalFlowStatus.Finished:
        return this.I18N.ApprovalFlows.statusFinished;
      case ApprovalFlowStatus.Closed:
        return this.I18N.ApprovalFlows.statusClosed;
      case ApprovalFlowStatus.Processing:
        return this.I18N.ApprovalFlows.statusProcessing;
      default:
        return String(status);
    }
  }

  override async onRouted(params: Params) {
    this.title.set(this.I18N.ApprovalFlows.inboxTitle);
    const orgCode = params.filterOrgCodes?.[0];
    const filter: Record<string, unknown> = {};
    if (params.filterText) {
      filter["name"] = { contains: params.filterText };
    }
    if (orgCode) {
      filter["orgCode"] = { eq: orgCode };
    }
    const result = await this.apollo
      .query({
        query: approvalFlows,
        variables: {
          filter: Object.keys(filter).length ? filter : undefined,
          request: { status: params.filterStatus, archived: params.filterArchived, tag: params.tag },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          sort: [{ createdOn: SortEnumType.descend }],
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    this.setPage(params, result.data.approvalFlow);
  }

  start(): void {
    this.startFlow.open({ onCreated: () => void this.refresh() });
  }
}
