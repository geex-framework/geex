import { ChangeDetectorRef, Component, DestroyRef, inject, Injectable, OnInit, ViewChild } from "@angular/core";
import { FormControl, FormGroup, Validators } from "@angular/forms";
import { confirmDiscard, geex, GEEX_I18N, GeexDataChanges, GeexEditConflict, GeexMutation, registerModalForm, requireListPage } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";
import { NzEmptyModule } from "ng-zorro-antd/empty";
import { NzMessageService } from "ng-zorro-antd/message";
import { NZ_MODAL_DATA, NzModalRef, NzModalService } from "ng-zorro-antd/modal";
import { NzPaginationModule } from "ng-zorro-antd/pagination";
import { NzRadioModule } from "ng-zorro-antd/radio";
import { NzResultModule } from "ng-zorro-antd/result";
import { NzStepsModule } from "ng-zorro-antd/steps";

import {
  approvalFlowTags,
  approvalFlowTemplates,
  approvalFlowTemplateById,
  createApprovalFlow,
  ApprovalFlowTemplateDetail,
} from "../../graphql/operations.gql";
import { ApprovalDynamicFormComponent } from "../dynamic-form/dynamic-form.component";
import { ApprovalUiValue, cleanValues } from "../dynamic-form/form-model";

import { ApprovalFlowAssociatedEntityType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

export interface StartApprovalFlowContext {
  title?: string;
  information?: string;
  entityType?: ApprovalFlowAssociatedEntityType;
  entityId?: string;
  entityName?: string;
  entityRevision?: string;
  readEntity?: (id: string) => Promise<{ id: string; revision: string; name: string; information?: string } | null | undefined>;
  templateId?: string;
  onCreated?: (id: string) => void;
}

interface FlowDraft {
  name: string;
  description: string;
  values: ApprovalUiValue[];
  auditors: string[];
}

@Injectable({ providedIn: "root" })
export class StartApprovalFlowService {
  readonly I18N = inject(GEEX_I18N);
  private readonly modal = inject(NzModalService);
  open(context: StartApprovalFlowContext = {}): NzModalRef {
    const title = context.title ?? this.I18N.ApprovalFlows.start.open;
    const dialog = this.modal.create<StartApprovalFlowComponent>({
      nzTitle: title,
      nzContent: StartApprovalFlowComponent,
      nzData: context,
      nzWidth: 920,
      nzFooter: null,
      nzMaskClosable: false,
      nzCloseOnNavigation: false,
      nzOnCancel: (): Promise<false | undefined> => cancel(),
    });
    const cancel = registerModalForm(dialog, {
      saving: () => dialog.getContentComponent().saving(),
      dirty: () => dialog.getContentComponent().hasDraft,
      confirm: () => confirmDiscard(this.modal, this.I18N.Geex.editDraft, title),
    });
    return dialog;
  }
}

@Component({
  selector: "approval-start-flow",
  host: { "[inert]": "saving()" },
  standalone: true,
  imports: [SharedModule, NzStepsModule, NzResultModule, NzEmptyModule, NzRadioModule, NzPaginationModule, ApprovalDynamicFormComponent],
  template: `
    <nz-steps [nzCurrent]="step" nzSize="small" class="mb-lg">
      <nz-step [nzTitle]="I18N.ApprovalFlows.start.choose" /><nz-step [nzTitle]="I18N.ApprovalFlows.start.fill" /><nz-step [nzTitle]="I18N.ApprovalFlows.start.done" />
    </nz-steps>
    @if (context.information) {
      <nz-alert nzType="info" [nzMessage]="context.information!" nzShowIcon class="mb-md" />
    }
    <div style="max-height:60vh;overflow:auto;padding:2px">
      @if (step === 0) {
        <div nz-row [nzGutter]="16" class="mb-md">
          <div nz-col [nzXs]="24" [nzMd]="12"
            ><nz-form-item
              ><nz-form-label>{{ I18N.ApprovalFlows.start.templateName }}</nz-form-label
              ><nz-form-control>
                <input
                  nz-input
                  [(ngModel)]="search"
                  [placeholder]="I18N.ApprovalFlows.start.searchHint"
                  (keyup.enter)="loadTemplates(true)"
                /> </nz-form-control></nz-form-item
          ></div>
          <div nz-col [nzXs]="24" [nzMd]="12"
            ><nz-form-item
              ><nz-form-label>{{ I18N.ApprovalFlows.tags.label }}</nz-form-label
              ><nz-form-control>
                <nz-select [(ngModel)]="tag" nzAllowClear [nzPlaceHolder]="I18N.ApprovalFlows.tags.all" style="width:100%" (ngModelChange)="loadTemplates(true)">
                  @for (item of tags; track item) {
                    <nz-option [nzLabel]="item" [nzValue]="item" />
                  }
                </nz-select> </nz-form-control></nz-form-item
          ></div>
        </div>
        <button nz-button (click)="loadTemplates(true)" [nzLoading]="loading" class="mb-md">{{ I18N.ApprovalFlows.start.search }}</button>
        <nz-radio-group [(ngModel)]="selectedId" style="width:100%">
          @for (template of templates; track template.id) {
            <nz-card class="mb-sm" nzSize="small" (click)="selectedId = template.id" style="cursor:pointer">
              <label nz-radio [nzValue]="template.id"
                ><strong>{{ template.name }}</strong></label
              >
              <p class="mt-sm mb-sm">{{ template.description }}</p>
              @for (tag of template.tags; track tag) {
                <nz-tag nzColor="purple">{{ tag }}</nz-tag>
              }
              <span>{{ I18N.ApprovalFlows.start.summary.replace("{fields}", "" + template.formFields.length).replace("{nodes}", "" + template.nodes.length) }}</span>
            </nz-card>
          } @empty {
            <nz-empty [nzNotFoundContent]="I18N.ApprovalFlows.start.empty" />
          }
        </nz-radio-group>
        <nz-pagination [nzPageIndex]="page" [nzTotal]="total" [nzPageSize]="10" (nzPageIndexChange)="page = $event; loadTemplates()" />
      }
      @if (step === 1 && selected) {
        @if (templateIssue) {
          <nz-alert nzType="warning" nzShowIcon class="mb-md"
            [nzMessage]="templateIssue === 'missing' ? I18N.ApprovalFlows.start.missing : I18N.ApprovalFlows.loadFailed" />
        }
        <h3>{{ selected.name }}</h3>
        <form nz-form [formGroup]="form" nzLayout="vertical">
          <nz-form-item
            ><nz-form-label nzRequired>{{ I18N.ApprovalFlows.start.name }}</nz-form-label
            ><nz-form-control [nzErrorTip]="I18N.ApprovalFlows.start.nameRequired"> <input nz-input formControlName="name" /> </nz-form-control
          ></nz-form-item>
          <nz-form-item
            ><nz-form-label>{{ I18N.ApprovalFlows.start.description }}</nz-form-label
            ><nz-form-control>
              <textarea nz-input formControlName="description" rows="2"></textarea></nz-form-control
          ></nz-form-item>
        </form>
        <nz-divider [nzText]="I18N.ApprovalFlows.form.title" />
        <approval-dynamic-form [fields]="selected.formFields" [(values)]="draft.values" [editable]="true" [creating]="true" [flow]="true" />
        <nz-divider [nzText]="I18N.ApprovalFlows.nodes" />
        @for (node of selected.nodes; track node.id; let i = $index) {
          <nz-form-item
            ><nz-form-label nzRequired>{{ i + 1 }}. {{ node.name }}</nz-form-label
            ><nz-form-control>
              <nz-select [(ngModel)]="draft.auditors[i]" user-select [userScope]="{ enabledOnly: true, orgCode: selected.orgCode }" style="width:100%" [nzPlaceHolder]="I18N.ApprovalFlows.start.chooseAuditor" />
              <small>{{ I18N.ApprovalFlows.start.nodeSummary.replace("{count}", "" + node.formFields.length) }}</small>
            </nz-form-control></nz-form-item
          >
        }
      }
      @if (step === 2) {
        <nz-result nzStatus="success" [nzTitle]="I18N.ApprovalFlows.start.created" [nzSubTitle]="createdName" />
      }
    </div>
    <div class="mt-lg" style="display:flex;justify-content:flex-end;gap:8px">
      @if (step < 2) {
        <button nz-button (click)="close()" [disabled]="saving()">{{ I18N.Common.action.cancel }}</button>
      }
      @if (step === 0) {
        <button nz-button nzType="primary" [disabled]="!selectedId || loading" (click)="next()">{{ I18N.ApprovalFlows.start.next }}</button>
      }
      @if (step === 1) {
        <button nz-button [disabled]="saving() || linkedConflict" (click)="back()">{{ I18N.ApprovalFlows.start.previous }}</button>
        @if (templateIssue === "unavailable" || (templateIssue !== "missing" && editConflict.has(form))) {
          <button nz-button [disabled]="saving()" (click)="refreshDraft()">{{ I18N.Geex.mutation.refreshData }}</button>
        }
        <button nz-button nzType="primary" [disabled]="!!templateIssue || checkingTemplate" [nzLoading]="saving()" (click)="submit()">{{ I18N.ApprovalFlows.start.submit }}</button>
      }
      @if (step === 2) {
        <button nz-button nzType="primary" (click)="close()">{{ I18N.ApprovalFlows.start.finish }}</button>
      }
    </div>
  `,
})
export class StartApprovalFlowComponent implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly context = { ...inject<StartApprovalFlowContext>(NZ_MODAL_DATA) };
  private readonly apollo = inject(Apollo);
  private readonly modal = inject(NzModalRef);
  private readonly message = inject(NzMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  @ViewChild(ApprovalDynamicFormComponent) dynamicForm?: ApprovalDynamicFormComponent;
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true }),
  });
  step = 0;
  loading = false;
  readonly mutation = new GeexMutation();
  readonly editConflict = new GeexEditConflict();
  private readonly lifetime = inject(DestroyRef);
  private readonly changes = inject(GeexDataChanges);
  private readonly dialogs = inject(NzModalService);
  readonly saving = () => this.mutation.pending() || this.editConflict.refreshing();
  search = "";
  tag?: string;
  tags: string[] = [];
  templates: ApprovalFlowTemplateDetail[] = [];
  selectedId?: string;
  selected?: ApprovalFlowTemplateDetail;
  page = 1;
  total = 0;
  createdName = "";
  createdId?: string;
  draft: FlowDraft = { name: "", description: "", values: [], auditors: [] };
  private readonly drafts = new Map<string, { revision: string; rejected: boolean; dirty: boolean; draft: FlowDraft }>();
  private loadSequence = 0;
  templateIssue?: "missing" | "unavailable";
  checkingTemplate = false;

  async ngOnInit(): Promise<void> {
    this.changes.watch(this.lifetime, {
      types: ["ApprovalFlowTemplate"],
      modal: this.modal,
      active: () => this.step !== 2 && this.dialogs.openModals.includes(this.modal),
      busy: () => this.saving() || this.loading,
      check: current => this.checkTemplate(current),
    });
    this.selectedId = this.context.templateId;
    const result = await this.apollo.query({ query: approvalFlowTags, fetchPolicy: "no-cache" }).firstValuePromise();
    this.tags = result.data.approvalFlowTags;
    this.cdr.markForCheck();
    await this.loadTemplates();
  }

  async loadTemplates(reset = false): Promise<void> {
    if (reset) this.page = 1;
    const sequence = ++this.loadSequence;
    this.loading = true;
    try {
      const result = await this.apollo
        .query({
          query: approvalFlowTemplates,
          errorPolicy: "none",
          variables: { request: { name: this.search || null, tag: this.tag || null }, skip: (this.page - 1) * 10, take: 10 },
          fetchPolicy: "no-cache",
        })
        .firstValuePromise();
      if (sequence !== this.loadSequence) return;
      const page = requireListPage(result.data.approvalFlowTemplate);
      this.templates = page.items.filter((x): x is ApprovalFlowTemplateDetail => !!x);
      this.total = page.totalCount;
    } catch {
      if (sequence !== this.loadSequence) return;
      this.templates = [];
      this.selectedId = undefined;
    } finally {
      if (sequence === this.loadSequence) this.loading = false;
      this.cdr.markForCheck();
    }
  }

  private async readTemplate(id: string): Promise<ApprovalFlowTemplateDetail | null | undefined> {
    try {
      const result = await this.apollo
        .query({ query: approvalFlowTemplateById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none" })
        .firstValuePromise();
      if (result.error) return;
      const template = result.data?.approvalFlowTemplateById;
      if (template === null) return null;
      if (template?.id === id && typeof template.revision === "string" && template.name &&
        Array.isArray(template.formFields) && template.nodes?.length &&
        template.nodes.every(node => node?.id && node.name && Array.isArray(node.formFields))) return template;
    } catch {
      // 读取失败时保留填写内容, 允许重新核对原模板.
    }
    return undefined;
  }

  async next(): Promise<void> {
    const id = this.selectedId;
    if (!id || this.step !== 0 || this.loading) return;
    const sequence = ++this.loadSequence;
    const template = await this.readTemplate(id);
    if (sequence !== this.loadSequence || id !== this.selectedId || this.lifetime.destroyed) return;
    if (!template) {
      this.message.error(template === null ? this.I18N.ApprovalFlows.start.missing : this.I18N.ApprovalFlows.loadFailed);
      return;
    }
    const previous = this.drafts.get(id);
    if (previous && (previous.rejected || previous.revision !== template.revision)) {
      if (!await this.mutation.confirmRefresh(this.I18N.Geex.mutation.draftChanged) ||
        sequence !== this.loadSequence || id !== this.selectedId || this.lifetime.destroyed) return;
      this.drafts.delete(id);
    }
    this.applyTemplate(template, this.drafts.get(id)?.draft);
  }

  private initialDraft(template: ApprovalFlowTemplateDetail): FlowDraft {
    return {
      name: this.context.entityName ? `${template.name} - ${this.context.entityName}` : template.name,
      description: template.description ?? "",
      values: [],
      auditors: template.nodes.map(node => node.auditUserId ?? ""),
    };
  }

  private get currentChanged(): boolean {
    if (this.step !== 1 || !this.selected) return false;
    const initial = this.initialDraft(this.selected);
    const { name, description } = this.form.getRawValue();
    return name !== initial.name || description !== initial.description ||
      this.draft.auditors.some((id, index) => id !== initial.auditors[index]) ||
      (this.dynamicForm?.readValues() ?? this.draft.values).some(field => field.values.length > 0) ||
      !!this.dynamicForm?.uploads?.toArray().some(upload => upload.fileList.length > 0);
  }

  get hasDraft(): boolean {
    if (this.step === 2) return false;
    if (this.currentChanged) return true;
    for (const [id, saved] of this.drafts) {
      if (saved.dirty && (this.step === 0 || id !== this.selected?.id)) return true;
    }
    return false;
  }

  private applyTemplate(template: ApprovalFlowTemplateDetail, draft?: FlowDraft): void {
    this.templateIssue = undefined;
    this.selected = template;
    this.draft = draft ?? this.initialDraft(template);
    this.form.reset({ name: this.draft.name, description: this.draft.description });
    this.step = 1;
    this.cdr.markForCheck();
  }

  get linkedConflict(): boolean {
    return this.templateIssue !== "missing" && this.context.entityRevision !== undefined && this.editConflict.has(this.form);
  }

  back(): void {
    if (!this.selected || this.saving() || this.linkedConflict) return;
    if (!this.dynamicForm?.filesReady()) return;
    this.drafts.set(this.selected.id, {
      revision: this.selected.revision,
      rejected: !!this.templateIssue || this.editConflict.has(this.form),
      dirty: this.currentChanged,
      draft: {
        ...this.draft,
        ...this.form.getRawValue(),
        values: this.dynamicForm?.readValues() ?? this.draft.values,
      },
    });
    this.editConflict.reset();
    this.step = 0;
    if (this.templateIssue) {
      this.templateIssue = undefined;
      this.selectedId = undefined;
      void this.loadTemplates();
    }
  }

  async refreshDraft(): Promise<void> {
    if (this.saving() || !this.dynamicForm?.filesReady()) return;
    if (this.templateIssue === "unavailable" && !this.editConflict.has(this.form))
      return this.checkTemplate(() => !this.lifetime.destroyed);
    await this.editConflict.retry(this.form);
  }

  private async checkTemplate(current: () => boolean): Promise<void> {
    if (this.step === 0) return this.loadTemplates();
    const selected = this.selected, sequence = this.loadSequence;
    if (!selected || this.step !== 1 || this.checkingTemplate || this.templateIssue === "missing" || this.editConflict.has(this.form)) return;
    const tenant = geex?.multiTenant?.current()?.code;
    const active = () => current() && this.step === 1 && this.selected === selected &&
      this.selectedId === selected.id && sequence === this.loadSequence && tenant === geex?.multiTenant?.current()?.code;
    this.checkingTemplate = true;
    const latest = await this.readTemplate(selected.id);
    this.checkingTemplate = false;
    if (!active() || this.saving() || this.editConflict.has(this.form)) return;
    this.templateIssue = latest === null ? "missing" : !latest ? "unavailable" : undefined;
    this.cdr.markForCheck();
    if (!latest || latest.revision === selected.revision) return;
    if (!this.currentChanged) {
      this.drafts.delete(selected.id);
      this.applyTemplate(latest);
    } else {
      await this.reviewTemplate(selected, active);
    }
    this.cdr.markForCheck();
  }

  private async reviewTemplate(selected: ApprovalFlowTemplateDetail, current: () => boolean): Promise<void> {
    await this.editConflict.reject(this.form, {
      current,
      confirm: () => this.mutation.confirmRefresh(),
      read: async () => {
        const template = await this.readTemplate(selected.id);
        if (!current()) return;
        this.templateIssue = template === null ? "missing" : !template ? "unavailable" : undefined;
        if (!template) return;
        const { entityRevision, readEntity, entityId } = this.context;
        if (entityRevision === undefined) return { template, entity: undefined };
        const entity = entityId ? await readEntity?.(entityId) : undefined;
        if (!entity || entity.id !== entityId || typeof entity.revision !== "string") {
          this.message.error(this.I18N.ApprovalFlows.loadFailed);
          return;
        }
        return { template, entity };
      },
      apply: ({ template, entity }) => {
        if (entity) {
          if (this.context.entityRevision !== entity.revision) {
            for (const saved of this.drafts.values()) saved.rejected = true;
          }
          this.context.entityRevision = entity.revision;
          this.context.entityName = entity.name;
          this.context.information = entity.information;
        }
        this.drafts.delete(selected.id);
        this.applyTemplate(template);
      },
    });
  }

  async submit(): Promise<void> {
    if (this.step !== 1 || this.saving() || this.checkingTemplate || this.templateIssue || !this.selected) return;
    if (this.editConflict.has(this.form)) return this.refreshDraft();
    if (!this.dynamicForm?.filesReady()) return;
    this.form.markAllAsTouched();
    if (!this.form.valid || !this.dynamicForm?.validate() || this.draft.auditors.some(id => !id)) {
      this.message.warning(this.I18N.ApprovalFlows.start.incomplete);
      return;
    }
    const selected = this.selected;
    const tenant = geex?.multiTenant?.current()?.code;
    const sequence = this.loadSequence;
    const current = () => !this.lifetime.destroyed && this.step === 1 && this.selected === selected &&
      this.selectedId === selected.id && sequence === this.loadSequence && tenant === geex?.multiTenant?.current()?.code;
    try {
      const result = await this.mutation.run(
        createApprovalFlow,
        {
          request: {
            ...this.form.getRawValue(),
            templateId: this.selected.id,
            templateRevision: this.selected.revision,
            associatedEntityType: this.context.entityType,
            associatedEntityId: this.context.entityId,
            associatedEntityRevision: this.context.entityRevision,
            formValues: cleanValues(this.dynamicForm.readValues()),
            nodes: this.selected.nodes.map((node, index) => ({
              id: node.id,
              name: node.name,
              index,
              auditUserId: this.draft.auditors[index],
              auditRole: node.auditRole,
              carbonCopyUserIds: node.carbonCopyUserIds ?? [],
            })),
          },
        },
        data => !!data.createApprovalFlow?.id,
      );
      if (!current()) return;
      if (!result && this.mutation.conflicted) {
        await this.reviewTemplate(selected, current);
        return;
      }
      const flow = result?.createApprovalFlow;
      if (flow) {
        this.createdId = flow.id;
        this.createdName = flow.name;
        this.step = 2;
        this.context.onCreated?.(flow.id);
      }
    } finally {
      this.cdr.markForCheck();
    }
  }

  async close(): Promise<void> {
    if (this.saving()) return;
    if (this.createdId) this.modal.close(this.createdId);
    else await this.modal.triggerCancel();
  }
}
