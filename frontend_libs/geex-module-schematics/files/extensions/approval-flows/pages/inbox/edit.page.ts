import { EditPageLayoutComponent, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { Component, signal } from "@angular/core";
import { FormArray, FormControl, FormGroup, Validators } from "@angular/forms";

import { ApprovalFlowNodesEditorComponent, ApprovalFlowNodeFormValue, createApprovalFlowNodeGroup } from "../../components/nodes-editor";
import { type ApprovalFlowDetail, approvalFlowById, editApprovalFlow } from "../../graphql/operations.gql";

import { flowHeaderStatus } from "./header-status";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-approval-flow-inbox-edit",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent, ApprovalFlowNodesEditorComponent],
  templateUrl: "./edit.page.html",
})
export class InboxEditPage extends RoutedEditComponent {
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = { id: { position: "pathParams" } };
  readonly loadState = signal<"loading" | "ready" | "failed">("loading");
  flow?: ApprovalFlowDetail;
  id?: string;
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true, validators: Validators.required }),
    nodes: new FormArray<FormGroup>([]),
  });

  protected override get unsavedConfirmTitle(): string {
    return this.I18N.ApprovalFlows.unsavedLeaveConfirm;
  }

  private ready(): void {
    this.form.markAsPristine();
    this.loadState.set("ready");
  }

  get nodes(): FormArray {
    return this.form.controls.nodes;
  }

  readonly headerStatus = flowHeaderStatus;

  override async onRouted(params: { id?: string }): Promise<void> {
    this.loadState.set("loading");
    this.id = params.id;
    try {
      await this.load(params);
    } catch {
      if (params === this.params()) this.loadState.set("failed");
    }
  }

  private async load(params: { id?: string }): Promise<void> {
    if (!this.id) {
      await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/approval-flows/inbox" });
      return;
    }
    const result = await this.apollo
      .query({
        query: approvalFlowById,
        variables: { id: this.id },
        fetchPolicy: "no-cache",
        errorPolicy: "none",
      })
      .firstValuePromise();
    if (params !== this.params()) return;
    const flow = result.data.approvalFlowById;
    if (!flow) {
      this.msgSrv.error(this.I18N.ApprovalFlows.notFound);
      await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/approval-flows/inbox" });
      return;
    }
    if (!flow.canEdit || !flow.canEditForm) {
      this.msgSrv.error(this.I18N.ApprovalFlows.cannotEdit);
      await this.close();
      return;
    }
    this.flow = flow;
    this.form.patchValue({
      name: flow.name,
      description: flow.description ?? "",
    });
    this.nodes.clear();
    const sorted = [...(flow.nodes ?? [])].sort((a, b) => a.index - b.index);
    if (!sorted.length) {
      this.nodes.push(createApprovalFlowNodeGroup("runtime"));
    } else {
      for (const node of sorted) {
        this.nodes.push(
          createApprovalFlowNodeGroup(
            "runtime",
            {
              id: node.id,
              name: node.name,
              description: node.description ?? "",
              auditUserId: node.auditUserId ?? "",
              auditRole: node.auditRole ?? "",
              index: node.index,
              carbonCopyUserIds: node.carbonCopyUserIds ?? [],
            },
            node.index,
          ),
        );
      }
    }
    this.ready();
  }

  protected override get fallbackUrl(): string {
    return "/approval-flows/inbox/" + this.id;
  }

  readonly save = async (): Promise<boolean> => {
    if (this.loadState() !== "ready" || !this.id) return false;
    if (!this.form.valid || !this.nodes.length) {
      this.form.markAllAsTouched();
      this.msgSrv.error(this.I18N.ApprovalFlows.formInvalid);
      return false;
    }
    const id = this.id;
    const value = this.form.getRawValue();
    if (!(await this.mutation.run(
      editApprovalFlow,
      {
        request: {
          id,
          name: value.name,
          description: value.description,
          nodes: value.nodes.map((node: ApprovalFlowNodeFormValue, index: number) => ({
            id: node.id,
            name: node.name,
            description: node.description,
            auditUserId: node.auditUserId,
            auditRole: node.auditRole || null,
            index,
            carbonCopyUserIds: node.carbonCopyUserIds ?? [],
          })),
        },
      },
      data => data.editApprovalFlow?.id === id,
    ))) return false;
    if (this.flow?.id === id) this.flow = { ...this.flow, name: value.name };
    this.msgSrv.success(this.I18N.ApprovalFlows.saveSuccess);
    return true;
  };
}
