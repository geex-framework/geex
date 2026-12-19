import { computed, Component, inject } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";

import { approvalListFilter } from "../list-filter";
import { StartApprovalFlowService } from "../../components/start-flow/start-flow.component";
import {
  approvalFlowTags,
  approvalFlowTemplates,
  deleteApprovalFlowTemplate,
  type ApprovalFlowTemplateDetail,
} from "../../graphql/operations.gql";

import { SortEnumType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

interface TemplateListParams {
  pi: number;
  ps: number;
  filterText: string;
  tag: string | null;
  filterOrgCodes: string[];
}

@Component({
  selector: "app-approval-flow-template-list",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
  templateUrl: "./list.page.html",
})
export class ApprovalFlowTemplateListPage extends RoutedListComponent<TemplateListParams, ApprovalFlowTemplateDetail> {
  private readonly startFlow = inject(StartApprovalFlowService);
  tags: string[] = [];
  override routeParamsMappings: RouteParamsMappings<TemplateListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filterText: { position: "queryParams", default: "" },
    tag: { position: "queryParams", default: null, type: "string" },
    filterOrgCodes: { position: "queryParams", default: [] },
  };

  override readonly columns = computed<STColumn<ApprovalFlowTemplateDetail>[]>(() => [
    { title: this.I18N.ApprovalFlows.name, index: "name", width: 224, fixed: "left" },
    { title: this.I18N.ApprovalFlows.description, index: "description", width: 264 },
    { title: this.I18N.ApprovalFlows.tags.label, width: 156, format: item => item.tags.join(" / ") },
    { title: this.I18N.ApprovalFlows.orgCode, index: "orgCode", width: 152 },
    { title: this.I18N.ApprovalFlows.nodes, index: "nodes.length", width: 100, type: "number" },
    { title: this.I18N.ApprovalFlows.createdOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.ApprovalFlows.actions,
      fixed: "right",
      buttons: [
        { text: this.I18N.ApprovalFlows.start.open, click: item => this.startFlow.open({ templateId: item.id }) },
        { text: this.I18N.Common.action.edit, click: item => this.tabs.open(["/approval-flows/edit", item.id]) },
        { text: this.I18N.Common.action.delete, type: "del", click: item => this.delete(item.id) },
      ],
    },
  ]);

  override async ngOnInit(): Promise<void> {
    await super.ngOnInit();
    const result = await this.apollo.query({ query: approvalFlowTags, fetchPolicy: "no-cache" }).firstValuePromise();
    this.tags = result.data.approvalFlowTags;
    this.cdr.markForCheck();
  }

  override async onRouted(params: TemplateListParams) {
    this.title.set(this.I18N.ApprovalFlows.listTitle || this.I18N.ApprovalFlows.title);
    await super.onRouted(params);
  }

  protected override async loadPage(params: TemplateListParams) {
    const result = await this.apollo
      .query({
        query: approvalFlowTemplates,
        errorPolicy: "none",
        variables: {
          filter: approvalListFilter(params),
          request: { tag: params.tag },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          sort: [{ createdOn: SortEnumType.descend }],
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    return result.data.approvalFlowTemplate;
  }

  add(): void {
    void this.tabs.open(["/approval-flows/edit"]);
  }

  batchDelete() {
    return this.batchOperation(deleteApprovalFlowTemplate, data => data.deleteApprovalFlowTemplate === true, {
      title: this.I18N.ApprovalFlows.confirmBatchDelete,
    });
  }

  async delete(id: string): Promise<void> {
    if (!(await this.mutation.run(
      deleteApprovalFlowTemplate,
      { ids: [id] },
      data => data.deleteApprovalFlowTemplate === true,
    ))) return;
    this.msgSrv.success(this.I18N.ApprovalFlows.deleteSuccess);
    this.selection.clear();
    this.refresh();
  }
}
