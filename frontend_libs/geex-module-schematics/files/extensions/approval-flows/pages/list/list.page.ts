import { computed, Component, inject } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";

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
  imports: [SharedModule, ListPageLayoutComponent],
  templateUrl: "./list.page.html",
})
export class ApprovalFlowTemplateListPage extends RoutedListComponent<TemplateListParams, ApprovalFlowTemplateDetail> {
  private readonly startFlow = inject(StartApprovalFlowService);
  tags: string[] = [];
  override routeParamsMappings: RouteParamsMappings<TemplateListParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filterText: { position: "queryParams", default: "" },
    tag: { position: "queryParams", default: null },
    filterOrgCodes: { position: "queryParams", default: [] },
  };

  override readonly columns = computed<STColumn<ApprovalFlowTemplateDetail>[]>(() => [
    { title: this.I18N.ApprovalFlows.name, index: "name" },
    { title: this.I18N.ApprovalFlows.description, index: "description" },
    { title: this.I18N.ApprovalFlows.tags.label, format: item => item.tags.join(" / ") },
    { title: this.I18N.ApprovalFlows.orgCode, index: "orgCode" },
    { title: this.I18N.ApprovalFlows.nodes, index: "nodes.length", type: "number" },
    { title: this.I18N.ApprovalFlows.createdOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.ApprovalFlows.actions,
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

  override async onRouted(params: TemplateListParams): Promise<void> {
    this.title.set(this.I18N.ApprovalFlows.listTitle || this.I18N.ApprovalFlows.title);
    const orgCode = params.filterOrgCodes?.[0];
    const result = await this.apollo
      .query({
        query: approvalFlowTemplates,
        variables: {
          filter: params.filterText || orgCode ? {
            name: params.filterText ? { contains: params.filterText } : undefined,
            orgCode: orgCode ? { eq: orgCode } : undefined,
          } : undefined,
          request: { orgCode, tag: params.tag },
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          sort: [{ createdOn: SortEnumType.descend }],
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    this.setPage(params, result.data.approvalFlowTemplate);
  }

  add(): void {
    void this.tabs.open(["/approval-flows/edit"]);
  }

  async delete(id: string): Promise<void> {
    if (!(await this.mutation.run(
      deleteApprovalFlowTemplate,
      { ids: [id] },
      data => data.deleteApprovalFlowTemplate === true,
    ))) return;
    this.msgSrv.success(this.I18N.ApprovalFlows.deleteSuccess);
    this.refresh();
  }
}
