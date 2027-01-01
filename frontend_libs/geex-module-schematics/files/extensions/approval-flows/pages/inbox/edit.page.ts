import { EditLoadErrorComponent, EditPageLayoutComponent, geex, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { Component, DestroyRef, inject, signal } from "@angular/core";
import { FormArray, FormControl, FormGroup, Validators } from "@angular/forms";
import { isEqual } from "lodash-es";

import { ApprovalFlowNodesEditorComponent, ApprovalFlowNodeFormValue, createApprovalFlowNodeGroup } from "../../components/nodes-editor";
import { type ApprovalFlowDetail, type ApprovalFlowNodeDetail, editApprovalFlow } from "../../graphql/operations.gql";

import { flowHeaderStatus } from "./header-status";
import { readApprovalFlow } from "./read-approval-flow";
import { SharedModule } from "@/shared/shared.module";

function configuration(name: string, description: string, nodes: (ApprovalFlowNodeFormValue | ApprovalFlowNodeDetail)[]) {
  return {
    name, description,
    nodes: nodes.map(node => ({
      id: node.id, index: node.index, name: node.name, description: node.description ?? "",
      auditUserId: node.auditUserId, auditRole: node.auditRole || null,
      carbonCopyUserIds: [...(node.carbonCopyUserIds ?? [])],
    })),
  };
}

@Component({
  selector: "app-approval-flow-inbox-edit",
  standalone: true,
  imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent, ApprovalFlowNodesEditorComponent],
  templateUrl: "./edit.page.html",
})
export class InboxEditPage extends RoutedEditComponent {
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = { id: { position: "pathParams" } };
  readonly loadState = signal<"loading" | "ready" | "failed">("loading");
  private readonly lifetime = inject(DestroyRef);
  flow?: ApprovalFlowDetail;
  private savedConfiguration?: ReturnType<typeof configuration>;
  id?: string;
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true, validators: Validators.required }),
    nodes: new FormArray<ReturnType<typeof createApprovalFlowNodeGroup>>([]),
  });

  protected override get unsavedConfirmTitle(): string {
    return this.I18N.ApprovalFlows.unsavedLeaveConfirm;
  }

  private ready(): void {
    this.form.markAsPristine();
    this.loadState.set("ready");
  }

  get nodes() {
    return this.form.controls.nodes;
  }

  readonly headerStatus = flowHeaderStatus;

  override async onRouted(params: { id?: string }): Promise<void> {
    this.editConflict.reset();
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
    const flow = await readApprovalFlow(this.apollo, this.id);
    if (params !== this.params()) return;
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
    this.applyFlow(flow);
  }

  private applyFlow(flow: ApprovalFlowDetail): void {
    if (this.form.disabled) this.form.enable();
    this.flow = flow;
    this.savedConfiguration = undefined;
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
        if (node.nodeStatus?.isConsulting) this.nodes.at(-1).controls.auditUserId.disable();
      }
    }
    this.ready();
  }

  protected override get fallbackUrl(): string {
    return "/approval-flows/inbox/" + this.id;
  }

  protected override readonly changeTypes = ["ApprovalFlow"];

  protected override async checkDataChange(active = () => true): Promise<void> {
    const flow = this.flow;
    if (!flow || this.loadState() !== "ready" || this.editConflict.has(this.form)) return;
    const fresh = await readApprovalFlow(this.apollo, flow.id);
    if (!active() || this.saving || this.mutation.pending() || flow !== this.flow || fresh?.revision === flow.revision) return;
    if (!this.form.dirty && fresh?.canEdit && fresh.canEditForm) this.applyFlow(fresh);
    else await this.refreshConflict(flow);
  }

  private refreshConflict(flow: ApprovalFlowDetail): Promise<false> {
    const params = this.params();
    const tenant = geex.multiTenant?.current()?.code;
    const current = () => !this.lifetime.destroyed && params === this.params() && this.id === flow.id &&
      flow === this.flow && tenant === geex.multiTenant?.current()?.code;
    return this.editConflict.reject(this.form, {
      current,
      confirm: () => this.mutation.confirmRefresh(),
      read: async () => {
        try {
          const latest = await readApprovalFlow(this.apollo, flow.id);
          if (!current()) return;
          if (latest === null || latest?.canEdit === false || latest?.canEditForm === false) {
            this.msgSrv.error(latest ? this.I18N.ApprovalFlows.cannotEdit : this.I18N.ApprovalFlows.notFound);
            this.form.disable();
            return;
          }
          if (latest?.canEdit && latest.canEditForm && latest.name && latest.nodes?.length &&
            latest.nodes.every(node => node?.id && node.name && Number.isInteger(node.index) && Array.isArray(node.carbonCopyUserIds)))
            return latest;
        } catch {
          // Keep the current form mounted until a complete replacement is available.
        }
        if (current()) this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
        return;
      },
      apply: latest => this.applyFlow(latest),
    });
  }

  private async revisionFor(flow: ApprovalFlowDetail) {
    if (!this.savedConfiguration) return flow.revision;
    // The mutation result precedes commit. Only adopt a new revision if our saved configuration is still current.
    let current: ApprovalFlowDetail | null | undefined;
    try {
      current = await readApprovalFlow(this.apollo, flow.id);
    } catch {
      this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
      return;
    }
    if (flow !== this.flow) return;
    if (!current?.revision || !current.canEdit || !current.canEditForm ||
      !isEqual(this.savedConfiguration, configuration(current.name, current.description ?? "",
        [...current.nodes].sort((a, b) => a.index - b.index)))) {
      await this.refreshConflict(flow);
      return;
    }
    this.flow = current;
    this.savedConfiguration = undefined;
    return current.revision;
  }

  readonly save = async (): Promise<boolean> => {
    if (this.loadState() !== "ready" || !this.flow || this.flow.id !== this.id) return false;
    if (this.editConflict.has(this.form)) return this.editConflict.retry(this.form);
    if (!this.form.valid || !this.nodes.length) {
      this.form.markAllAsTouched();
      this.msgSrv.error(this.I18N.ApprovalFlows.formInvalid);
      return false;
    }
    const { id } = this.flow;
    const value = this.form.getRawValue();
    const updated = configuration(value.name, value.description, value.nodes);
    const revision = await this.revisionFor(this.flow);
    if (revision == null || this.id !== id || this.loadState() !== "ready") return false;
    const baseline = this.flow;
    if (!(await this.mutation.run(
      editApprovalFlow,
      { request: { id, revision, ...updated } },
      data => data.editApprovalFlow?.id === id,
    ))) {
      if (this.mutation.conflicted) return this.refreshConflict(baseline);
      return false;
    }
    if (this.flow.id === id) {
      this.savedConfiguration = updated;
      this.flow = { ...this.flow, name: value.name };
    }
    this.msgSrv.success(this.I18N.ApprovalFlows.saveSuccess);
    return true;
  };
}
