import { EditPageLayoutComponent, GeexMutation, GeexEditDraft, GeexTabService } from "@geexcode/geex-angular";
import { Component, inject, OnInit, signal } from "@angular/core";
import { FormArray, FormControl, FormGroup, Validators } from "@angular/forms";
import { ActivatedRoute } from "@angular/router";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";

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
export class InboxEditPage implements OnInit {
  readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly route = inject(ActivatedRoute);
  private readonly message = inject(NzMessageService);
  readonly loadState = signal<"loading" | "ready" | "failed">("loading");
  private readonly tabs = inject(GeexTabService);
  flow?: ApprovalFlowDetail;
  id = this.route.snapshot.paramMap.get("id");
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true, validators: Validators.required }),
    nodes: new FormArray<FormGroup>([]),
  });

  readonly draft = new GeexEditDraft<ReturnType<typeof this.form.getRawValue>>(() => this.I18N.ApprovalFlows.unsavedLeaveConfirm);
  readonly saving = this.draft.pending;

  private bindDraft(): void {
    this.draft.bind(() => this.form.getRawValue(), () => this.form.markAsPristine());
    this.loadState.set("ready");
  }

  get nodes(): FormArray {
    return this.form.controls.nodes;
  }

  readonly headerStatus = flowHeaderStatus;

  async ngOnInit(): Promise<void> {
    try {
      await this.load();
    } catch {
      this.loadState.set("failed");
    }
  }

  private async load(): Promise<void> {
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
    const flow = result.data.approvalFlowById;
    if (!flow) {
      this.message.error(this.I18N.ApprovalFlows.notFound);
      await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/approval-flows/inbox" });
      return;
    }
    if (!flow.canEdit || !flow.canEditForm) {
      this.message.error(this.I18N.ApprovalFlows.cannotEdit);
      await this.cancel();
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
    this.bindDraft();
  }

  private get fallbackUrl(): string {
    return "/approval-flows/inbox/" + this.id;
  }

  async cancel(): Promise<void> {
    await this.tabs.closeCurrent({ source: this.route, fallbackUrl: this.fallbackUrl });
  }

  async submit(): Promise<void> {
    if (this.loadState() !== "ready") return;
    if (this.saving() || !this.id || this.form.invalid || !this.nodes.length) {
      this.form.markAllAsTouched();
      if (!this.saving()) {
        this.message.error(this.I18N.ApprovalFlows.formInvalid);
      }
      return;
    }
    const id = this.id;
    await this.draft.save(async value => {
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
      this.message.success(this.I18N.ApprovalFlows.saveSuccess);
      return true;
    }, this.fallbackUrl);
  }
}
