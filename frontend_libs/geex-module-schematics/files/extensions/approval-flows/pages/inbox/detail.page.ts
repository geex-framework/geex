import { DetailPageLayoutComponent, GEEX_I18N, GeexDataChanges, isRouteActive, GeexMutation, GeexTabService, injectGeexCanLeave, injectGeexListRefresh } from "@geexcode/geex-angular";
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, OnInit, QueryList, signal, ViewChild, ViewChildren } from "@angular/core";
import { ActivatedRoute, Router } from "@angular/router";
import { Apollo } from "apollo-angular";
import { isEqual } from "lodash-es";
import { FavoriteButtonComponent } from "@geexcode/geex-extensions-favorites";
import { NzDescriptionsModule } from "ng-zorro-antd/descriptions";
import { NzEmptyModule } from "ng-zorro-antd/empty";
import { NzModalComponent } from "ng-zorro-antd/modal";
import { NzMessageService } from "ng-zorro-antd/message";

import { ApprovalDynamicFormComponent } from "../../components/dynamic-form/dynamic-form.component";
import { ApprovalUiValue, cleanValues } from "../../components/dynamic-form/form-model";
import {
  approveApprovalFlowNode,
  rejectApprovalFlowNode,
  saveApprovalFlowForm,
  saveApprovalFlowNodeForm,
  consultApprovalFlowNodeUsers,
  replyApprovalFlowNode,
  transferApprovalFlowNode,
  carbonCopyApprovalFlowNode,
  closeApprovalFlow,
  markApprovalFlowNodeViewed,
  type ApprovalFlowDetail,
  type ApprovalFlowNodeDetail,
} from "../../graphql/operations.gql";

import { ApprovalFlowNodeLogType } from "@/gql";
import { flowHeaderStatus } from "./header-status";
import { readApprovalFlow } from "./read-approval-flow";
import { SharedModule } from "@/shared/shared.module";

type NodeAction = "approve" | "reject" | "transfer" | "consult" | "reply" | "close";

// Dynamic controls emit empty fields even when the saved form omitted them.
function valuesByKey(values: ApprovalUiValue[]) {
  return Object.fromEntries(values.filter(item => item.values.length).map(item => [item.key, item.values]));
}

@Component({
  selector: "app-approval-flow-inbox-detail",
  standalone: true,
  imports: [SharedModule, DetailPageLayoutComponent, NzDescriptionsModule, NzEmptyModule, ApprovalDynamicFormComponent, FavoriteButtonComponent],
  templateUrl: "./detail.page.html",
  styles: [`
    .flow-main { display: grid; gap: 12px; min-width: 0; grid-template-columns: minmax(0, 1fr); }
    .flow-main[hidden] { display: none; }
    .flow-main nz-card { margin-bottom: 0; }
    .flow-main nz-collapse-panel { scroll-margin-top: var(--side-top); }
    .node-link { height: auto; max-width: 100%; white-space: normal; text-align: left; padding: 0; }
    .node-user { opacity: .75; }
    .flow-progress nz-timeline { display: block; margin-top: 8px; }
    .flow-description { white-space: pre-wrap; }
  `],
})
export class InboxDetailPage implements OnInit {
  readonly mutation = new GeexMutation();
  @ViewChildren(ApprovalDynamicFormComponent) forms?: QueryList<ApprovalDynamicFormComponent>;
  readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly route = inject(ActivatedRoute);
  private readonly tabs = inject(GeexTabService);
  private readonly router = inject(Router);
  private readonly message = inject(NzMessageService);
  readonly loading = signal(false);
  readonly loadFailed = signal(false);
  readonly canLeave = injectGeexCanLeave(this);
  private readonly invalidateOrigin = injectGeexListRefresh();
  readonly view = signal(0);
  private readonly injector = inject(Injector);
  @ViewChildren("nodePanel", { read: ElementRef }) private panels?: QueryList<ElementRef<HTMLElement>>;

  showNode(id: string, index: number): void {
    this.view.set(0);
    this.expanded.add(id);
    afterNextRender(() => this.panels?.get(index)?.nativeElement.scrollIntoView({ block: "start" }), { injector: this.injector });
  }
  readonly flow = signal<ApprovalFlowDetail | null>(null);
  readonly timelineItems = computed(() =>
    (this.flow()?.nodes ?? [])
      .flatMap(node => node.chatLogs.map(log => ({ ...log, nodeId: node.id, nodeName: node.name, nodeIndex: node.index })))
      .sort((a, b) => new Date(b.creationTime).getTime() - new Date(a.creationTime).getTime()),
  );
  get titles(): Record<NodeAction, string> {
    return {
      approve: this.I18N.ApprovalFlows.detail.approve,
      reject: this.I18N.ApprovalFlows.approve.reject,
      transfer: this.I18N.ApprovalFlows.detail.transfer,
      consult: this.I18N.ApprovalFlows.detail.consult,
      reply: this.I18N.ApprovalFlows.detail.reply,
      close: this.I18N.ApprovalFlows.detail.close,
    };
  }
  flowValues: ApprovalUiValue[] = [];
  nodeValues: Record<string, ApprovalUiValue[]> = {};
  carbonCopyValues: Record<string, string[]> = {};
  expanded = new Set<string>();
  saving = false;
  nodeAction: NodeAction | null = null;
  actionNode: ApprovalFlowNodeDetail | null = null;
  actionMessage = "";
  selectedUser = "";
  selectedUsers: string[] = [];
  targetNodeId = "";

  @ViewChild(NzModalComponent) private actionDialog?: NzModalComponent;
  private readonly changes = inject(GeexDataChanges);
  private readonly lifetime = inject(DestroyRef);

  ngOnInit(): void {
    const page = this;
    this.changes.watch(this.lifetime, {
      types: ["ApprovalFlow"],
      // 行内弹窗每次打开都有新引用. 只有办理窗本身在最前时才消费它的通知.
      get modal() { return page.actionDialog?.getModalRef() ?? undefined; },
      active: () => isRouteActive(this.router, this.route),
      busy: () => this.loading() || this.saving,
      check: current => this.checkFlow(current),
    });
    void this.load();
  }

  _onReuseInit(): void {
    if (this.router.lastSuccessfulNavigation?.extras.forceReload) void this.load(true);
  }

  private loadSequence = 0;
  private submitted?: { nodeId?: string; values: ApprovalUiValue[] };
  private pendingOpinion?: { nodeId: string; message: string };
  readonly approvalUnconfirmed = signal(false);
  readonly refreshRequired = signal(false);

  private async finishSubmission(): Promise<void> {
    try {
      if (this.mutation.conflicted) {
        this.refreshRequired.set(true);
        if (await this.mutation.confirmRefresh()) await this.load();
      }
    } finally {
      this.saving = false;
    }
  }

  private formChanged(saved: ApprovalUiValue[], draft: ApprovalUiValue[], nodeId?: string): boolean {
    const baseline = this.submitted && this.submitted.nodeId === nodeId ? this.submitted.values : saved;
    return !isEqual(valuesByKey(baseline), valuesByKey(draft));
  }

  get dirty(): boolean {
    if (this.pendingOpinion?.message || (this.nodeAction && (
      this.actionMessage || this.selectedUser || this.selectedUsers.length || this.targetNodeId
    ))) return true;
    const flow = this.flow();
    if (!flow) return false;
    if (this.hasFormDraft()) return true;
    return flow.nodes.some(node =>
      this.hasFormDraft(node) ||
      (node.canOperate && this.newCarbonCopyIds(node).length > 0));
  }

  private async checkFlow(current: () => boolean): Promise<void> {
    const original = this.flow(), sequence = this.loadSequence;
    if (!original || this.refreshRequired()) return;
    const latest = await readApprovalFlow(this.apollo, original.id);
    const active = () => current() && this.flow() === original && sequence === this.loadSequence &&
      this.route.snapshot.paramMap.get("id") === original.id && !this.saving && !this.loading();
    if (!active() || this.refreshRequired() || latest?.revision === original.revision) return;
    if (this.dirty || this.nodeAction || this.approvalUnconfirmed()) {
      this.refreshRequired.set(true);
      if (!await this.mutation.confirmRefresh(this.I18N.Geex.mutation.draftChanged) || !active()) return;
    }
    await this.load(false, { flow: latest });
  }

  async load(preserveDrafts = false, snapshot?: { flow: ApprovalFlowDetail | null }): Promise<void> {
    const id = this.route.snapshot.paramMap.get("id");
    if (!id) return;
    if (preserveDrafts && this.refreshRequired()) {
      if (!await this.mutation.confirmRefresh(this.I18N.Geex.mutation.draftChanged)) return;
      preserveDrafts = false;
    }
    // A new revision must be reviewed outside the confirmation dialog.
    if (this.nodeAction === "approve") this.suspendApproval();
    const sequence = ++this.loadSequence;
    this.loading.set(true);
    try {
      const flow = snapshot ? snapshot.flow : await readApprovalFlow(this.apollo, id);
      if (sequence !== this.loadSequence) return;
      if (preserveDrafts && this.nodeAction && ["reject", "transfer", "close", "consult"].includes(this.nodeAction) &&
          this.flow()?.revision !== flow?.revision) {
        this.refreshRequired.set(true);
        if (await this.mutation.confirmRefresh() && sequence === this.loadSequence) await this.load();
        return;
      }
      if (!snapshot && flow?.activeNode?.canOperate && !flow.activeNode.nodeStatus?.isViewed) {
        const viewed = await this.mutation.run(
          markApprovalFlowNodeViewed,
          { nodeId: flow.activeNode.id },
          data => data.markApprovalFlowNodeViewed === true,
        );
        if (sequence !== this.loadSequence) return;
        if (viewed) await this.load(preserveDrafts);
        else this.loadFailed.set(true);
        return;
      }
      const previous = preserveDrafts && this.flow()?.id === flow?.id ? this.flow() : null;
      const previousNodes = new Map(previous?.nodes.map(node => [node.id, node]));
      const latest = new Map(flow?.nodes.map(node => [node.id, node]));
      let staleDraft = preserveDrafts && !previous && this.dirty;
      if (previous) {
        staleDraft = (!flow?.canEditForm && this.hasFormDraft()) ||
          previous.nodes.some(node => {
            const current = latest.get(node.id);
            return (!current?.canEditForm && this.hasFormDraft(node)) ||
              (!current?.canOperate && this.newCarbonCopyIds(node).some(id => !current?.carbonCopyUserIds.includes(id)));
          }) ||
          (!!this.pendingOpinion?.message && !latest.get(this.pendingOpinion.nodeId)?.canOperate) ||
          (!!this.nodeAction && !!this.actionNode && (this.nodeAction === "reply"
            ? !this.actionNode.pendingConsultationId || latest.get(this.actionNode.id)?.pendingConsultationId !== this.actionNode.pendingConsultationId
            : !latest.get(this.actionNode.id)?.canOperate));
      }
      const merge = (before: ApprovalUiValue[] | undefined, current: ApprovalUiValue[], draft: ApprovalUiValue[], nodeId?: string) => {
        if (!before || !draft || !this.formChanged(before, draft, nodeId)) return cleanValues(current);
        // A complete draft can only be reused if its own persisted baseline is unchanged.
        if (this.formChanged(before, current, nodeId) && !isEqual(valuesByKey(current), valuesByKey(draft))) staleDraft = true;
        return draft;
      };
      const flowValues = merge(flow?.canEditForm ? previous?.formValues : undefined, flow?.formValues ?? [], this.flowValues);
      const nodeValues = Object.fromEntries(
        (flow?.nodes ?? []).map(node => [
          node.id,
          merge(node.canEditForm ? previousNodes.get(node.id)?.formValues : undefined, node.formValues, this.nodeValues[node.id], node.id),
        ]),
      );
      if (staleDraft) {
        this.refreshRequired.set(true);
        if (await this.mutation.confirmRefresh(this.I18N.Geex.mutation.draftChanged) && sequence === this.loadSequence) await this.load();
        return;
      }
      const carbonCopyValues = Object.fromEntries(
        (flow?.nodes ?? []).map(node => {
          const old = previousNodes.get(node.id);
          const drafts = old && node.canOperate ? this.newCarbonCopyIds(old) : [];
          return [node.id, [...new Set([...node.carbonCopyUserIds, ...drafts])]];
        }),
      );
      if (flow?.activeNode && previous?.activeNode?.id !== flow.activeNode.id) this.expanded.add(flow.activeNode.id);
      this.flowValues = flowValues;
      this.nodeValues = nodeValues;
      this.carbonCopyValues = carbonCopyValues;
      if (!previous || !flow?.nodes.some(node => node.id === this.pendingOpinion?.nodeId && node.canOperate)) {
        this.pendingOpinion = undefined;
      }
      this.flow.set(flow);
      this.submitted = undefined;
      if (!preserveDrafts) {
        this.nodeAction = null;
        this.actionNode = null;
        this.actionMessage = "";
        this.selectedUser = "";
        this.selectedUsers = [];
        this.targetNodeId = "";
      }
      this.refreshRequired.set(false);
      this.approvalUnconfirmed.set(false);
      this.loadFailed.set(false);
    } catch {
      if (sequence === this.loadSequence) this.loadFailed.set(true);
    } finally {
      if (sequence === this.loadSequence) this.loading.set(false);
    }
  }

  readonly headerStatus = flowHeaderStatus;

  entityStatusLabel(status: string): string {
    return ({ Default: this.I18N.ApprovalFlows.detail.draft, Submitted: this.I18N.ApprovalFlows.detail.submitted, Approved: this.I18N.ApprovalFlows.detail.approved } as Record<string, string>)[status] ?? status;
  }

  nodeStatusLabel(node: ApprovalFlowNodeDetail): string {
    if (node.nodeStatus?.isTransferred) return this.I18N.ApprovalFlows.detail.transferred;
    if (node.nodeStatus?.isRejected) return this.I18N.ApprovalFlows.rejectSuccess;
    if (node.nodeStatus?.isApproved) return this.I18N.ApprovalFlows.nodeApproved;
    if (node.nodeStatus?.isConsulting) return this.I18N.ApprovalFlows.detail.consulting;
    return node.nodeStatus?.isStarted ? this.I18N.ApprovalFlows.detail.pending : this.I18N.ApprovalFlows.detail.inactive;
  }

  userLabel(user?: { username: string; nickname?: string | null } | null, id?: string | null): string {
    if (user) return user.nickname || user.username;
    for (const node of this.flow()?.nodes ?? []) {
      if (node.auditUser?.id === id) return node.auditUser.nickname || node.auditUser.username;
      for (const log of node.chatLogs) {
        if (log.from?.id === id) return log.from.nickname || log.from.username;
        if (log.to?.id === id) return log.to.nickname || log.to.username;
      }
    }
    return id || "—";
  }

  logTypeLabel(type: ApprovalFlowNodeLogType): string {
    return this.I18N.ApprovalFlows.logType.get(type, type);
  }
  logColor(type: ApprovalFlowNodeLogType): string {
    return type === ApprovalFlowNodeLogType.Approve ? "green" : type === ApprovalFlowNodeLogType.Reject ? "red" : "blue";
  }
  toggle(id: string, open: boolean): void {
    if (open) this.expanded.add(id);
    else this.expanded.delete(id);
  }
  rejectTargets(): ApprovalFlowNodeDetail[] {
    const flow = this.flow();
    if (!flow) return [];
    const targets = new Set(flow.rejectTargetNodeIds);
    return flow.nodes.filter(node => targets.has(node.id)).sort((a, b) => a.index - b.index);
  }

  async saveFlow(form: ApprovalDynamicFormComponent): Promise<void> {
    const flow = this.flow();
    if (!flow || !form.validate() || !this.canSubmit()) return;
    this.saving = true;
    try {
      const values = form.readValues();
      if (!(await this.mutation.run(
        saveApprovalFlowForm,
        { id: flow.id, revision: flow.revision, values },
        data => data.saveApprovalFlowForm?.id === flow.id,
      ))) return;
      this.invalidateOrigin();
      this.submitted = { values };
      this.message.success(this.I18N.ApprovalFlows.detail.flowSaved);
      await this.load(true);
    } finally {
      await this.finishSubmission();
    }
  }

  async saveNode(node: ApprovalFlowNodeDetail): Promise<void> {
    const flow = this.flow();
    if (!flow || !this.canSubmit()) return;
    this.saving = true;
    try {
      const values = cleanValues(this.nodeValues[node.id]);
      if (!(await this.mutation.run(
        saveApprovalFlowNodeForm,
        { nodeId: node.id, revision: flow.revision, values },
        data => data.saveApprovalFlowNodeForm?.id === node.id,
      ))) return;
      this.invalidateOrigin();
      this.submitted = { nodeId: node.id, values };
      this.message.success(this.I18N.ApprovalFlows.detail.nodeSaved);
      await this.load(true);
    } finally {
      await this.finishSubmission();
    }
  }

  setCarbonCopy(node: ApprovalFlowNodeDetail, selected: string[]): void {
    this.carbonCopyValues[node.id] = [...new Set([...node.carbonCopyUserIds, ...selected])];
  }

  newCarbonCopyIds(node: ApprovalFlowNodeDetail): string[] {
    return (this.carbonCopyValues[node.id] ?? []).filter(id => !node.carbonCopyUserIds.includes(id));
  }

  async saveCarbonCopy(node: ApprovalFlowNodeDetail): Promise<void> {
    if (!node.canOperate || !this.canSubmit()) return;
    const additions = this.newCarbonCopyIds(node);
    if (!additions.length) return;
    this.saving = true;
    try {
      for (const userId of additions) {
        const result = await this.mutation.run(
          carbonCopyApprovalFlowNode,
          { nodeId: node.id, userId },
          data => data.carbonCopyApprovalFlowNode?.id === node.id,
        );
        if (!result) {
          if (userId !== additions[0]) this.invalidateOrigin();
          this.message.warning(this.I18N.ApprovalFlows.detail.copyIncomplete);
          if (!this.mutation.conflicted) await this.load(true);
          return;
        }
        this.flow.update(current => {
          if (!current) return current;
          const nodes = current.nodes.map(item =>
            item.id === node.id ? { ...item, carbonCopyUserIds: [...item.carbonCopyUserIds, userId] } : item,
          );
          return { ...current, nodes, activeNode: nodes.find(item => item.id === current.activeNode?.id) ?? current.activeNode };
        });
      }
      this.invalidateOrigin();
      this.message.success(this.I18N.ApprovalFlows.detail.copySaved);
      await this.load(true);
    } finally {
      await this.finishSubmission();
    }
  }

  hasFormDraft(node?: ApprovalFlowNodeDetail): boolean {
    if (node) return node.canEditForm && this.formChanged(node.formValues, this.nodeValues[node.id], node.id);
    const flow = this.flow();
    return !!flow?.canEditForm && this.formChanged(flow.formValues, this.flowValues);
  }

  discardForm(node?: ApprovalFlowNodeDetail): void {
    if (node) this.nodeValues[node.id] = cleanValues(node.formValues);
    else this.flowValues = cleanValues(this.flow()?.formValues ?? []);
  }

  private preservesDrafts(action: NodeAction, node: ApprovalFlowNodeDetail): boolean {
    if (action === "consult" || action === "reply") return true;
    const flow = this.flow();
    if (!flow) return false;
    const endsFlow = action === "close" || (action === "approve" && !flow.nodes.some(other => other.index > node.index));
    const losesDraft = this.newCarbonCopyIds(node).length > 0 ||
      (action !== "approve" && this.hasFormDraft(node)) ||
      (endsFlow && (this.hasFormDraft() || flow.nodes.some(other => other.id !== node.id &&
        (this.hasFormDraft(other) || this.newCarbonCopyIds(other).length > 0))));
    if (losesDraft) this.message.warning(this.I18N.ApprovalFlows.detail.resolveDrafts);
    return !losesDraft;
  }

  openAction(action: NodeAction, node: ApprovalFlowNodeDetail): void {
    if (!this.preservesDrafts(action, node)) return;
    this.nodeAction = action;
    this.actionNode = node;
    this.actionMessage = action === "approve" && this.pendingOpinion && this.pendingOpinion.nodeId === node?.id
      ? this.pendingOpinion.message : "";
    if (action === "approve") this.pendingOpinion = undefined;
    this.selectedUser = "";
    this.selectedUsers = [];
    this.targetNodeId = "";
  }

  private suspendApproval(): void {
    if (this.actionNode) this.pendingOpinion = { nodeId: this.actionNode.id, message: this.actionMessage };
    this.nodeAction = null;
  }

  cancelAction(): void {
    if (this.saving) return;
    if (this.nodeAction === "approve" && this.approvalUnconfirmed()) this.suspendApproval();
    else this.nodeAction = null;
  }

  async submitAction(): Promise<void> {
    if (!this.nodeAction || !this.actionNode || !this.canSubmit()) return;
    if (this.nodeAction === "approve" && this.approvalUnconfirmed()) return;
    const flow = this.flow();
    const action = this.nodeAction;
    if (!flow || !this.preservesDrafts(action, this.actionNode)) return;
    const nodeId = this.actionNode.id;
    const message = this.actionMessage.trim();
    if ((["reject", "consult", "reply"] as NodeAction[]).includes(action) && !message) {
      this.message.warning(this.I18N.ApprovalFlows.detail.messageRequired);
      return;
    }
    if (action === "transfer" && !this.selectedUser) {
      this.message.warning(this.I18N.ApprovalFlows.detail.selectUser);
      return;
    }
    if (action === "consult" && !this.selectedUsers.length) {
      this.message.warning(this.I18N.ApprovalFlows.detail.selectConsultants);
      return;
    }
    if (action === "reject" && !this.targetNodeId) {
      this.message.warning(this.I18N.ApprovalFlows.detail.selectTarget);
      return;
    }
    this.saving = true;
    try {
      switch (action) {
        case "approve": {
          const values = this.nodeValues[nodeId];
          const changed = this.actionNode.canEditForm && this.formChanged(this.actionNode.formValues, values, nodeId);
          const finalValues = changed ? cleanValues(values) : undefined;
          if (!(await this.mutation.run(
            approveApprovalFlowNode,
            { request: { nodeId, revision: flow.revision, message, ...(finalValues ? { values: finalValues } : {}) } },
            data => data.approveApprovalFlowNode?.id === nodeId,
          ))) {
            this.approvalUnconfirmed.set(true);
            return;
          }
          if (finalValues) this.submitted = { nodeId, values: finalValues };
          break;
        }
        case "reject":
          if (!(await this.mutation.run(
            rejectApprovalFlowNode,
            { nodeId, revision: flow.revision, message, targetNodeId: this.targetNodeId },
            data => data.rejectApprovalFlowNode?.id === nodeId,
          ))) return;
          break;
        case "transfer":
          if (!(await this.mutation.run(
            transferApprovalFlowNode,
            { nodeId, revision: flow.revision, userId: this.selectedUser },
            data => data.transferApprovalFlowNode?.id === nodeId,
          ))) return;
          break;
        case "consult":
          if (!(await this.mutation.run(
            consultApprovalFlowNodeUsers,
            { nodeId, revision: flow.revision, userIds: this.selectedUsers, message },
            data => data.consultApprovalFlowNodeUsers?.id === nodeId,
          ))) return;
          break;
        case "reply":
          if (!this.actionNode.pendingConsultationId) return;
          if (!(await this.mutation.run(
            replyApprovalFlowNode,
            { nodeId, consultationId: this.actionNode.pendingConsultationId, message },
            data => data.replyApprovalFlowNode?.id === nodeId,
          ))) return;
          break;
        case "close": {
          const result = await this.mutation.run(closeApprovalFlow, { nodeId, revision: flow.revision }, data => data.closeApprovalFlow === true);
          if (!result) return;
          break;
        }
      }
      this.nodeAction = null;
      this.invalidateOrigin();
      this.message.success(this.I18N.Common.message.operationSuccess);
      await this.load(true);
    } finally {
      await this.finishSubmission();
    }
  }

  private canSubmit(): boolean {
    return !this.saving && !this.loading() && !this.loadFailed() && !this.refreshRequired() &&
      (this.forms?.toArray().every(form => form.filesReady()) ?? true);
  }

  edit(): void {
    void this.tabs.open(["/approval-flows/inbox", this.flow()?.id, "edit"], { queryParamsHandling: "preserve" });
  }
  back(): void {
    const returnTo = this.route.snapshot.queryParamMap.get("returnTo");
    void this.tabs.closeCurrent({
      fallbackUrl: returnTo?.startsWith("/") && !returnTo.startsWith("//") ? returnTo : "/approval-flows/inbox",
    });
  }
}
