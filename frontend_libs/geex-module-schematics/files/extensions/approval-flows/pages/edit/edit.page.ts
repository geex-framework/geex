import { GeexEditDraft } from "@geexcode/geex-angular";
import { EditPageLayoutComponent, GeexMutation, GeexTabService } from "@geexcode/geex-angular";
import { Component, inject, OnInit, signal } from "@angular/core";
import { FormArray, FormControl, FormGroup, Validators } from "@angular/forms";
import { ActivatedRoute } from "@angular/router";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";
import { NzMessageService } from "ng-zorro-antd/message";

import { ApprovalFieldEditorComponent } from "../../components/dynamic-form/field-editor.component";
import { ApprovalUiField, cleanFields } from "../../components/dynamic-form/form-model";
import { ApprovalFlowNodesEditorComponent, ApprovalFlowNodeFormValue, createApprovalFlowNodeGroup } from "../../components/nodes-editor";
import {
  approvalFlowTemplateById,
  createApprovalFlowTemplate,
  editApprovalFlowTemplate,
  approvalFlowTags,
} from "../../graphql/operations.gql";

import type { ApprovalFlowNodeTemplateDataInput } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-approval-flow-template-edit",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent, ApprovalFlowNodesEditorComponent, ApprovalFieldEditorComponent],
  templateUrl: "./edit.page.html",
})
export class ApprovalFlowTemplateEditPage implements OnInit {
  readonly mutation = new GeexMutation();
  readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly route = inject(ActivatedRoute);
  private readonly message = inject(NzMessageService);
  readonly loadState = signal<"loading" | "ready" | "failed">("loading");
  private readonly tabs = inject(GeexTabService);
  recordName = "";
  id = this.route.snapshot.paramMap.get("id");
  tags: string[] = [];
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true, validators: Validators.required }),
    orgCodes: new FormControl<string[]>([], {
      nonNullable: true,
    }),
    nodes: new FormArray<FormGroup>([]),
    tags: new FormControl<string[]>([], { nonNullable: true }),
    formFields: new FormControl<ApprovalUiField[]>([], { nonNullable: true }),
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

  async ngOnInit(): Promise<void> {
    try {
      await this.load();
    } catch {
      this.loadState.set("failed");
    }
  }

  private async load(): Promise<void> {
    const tags = await this.apollo
      .query({ query: approvalFlowTags, fetchPolicy: "no-cache", errorPolicy: "none" })
      .firstValuePromise();
    this.tags = tags.data.approvalFlowTags;
    if (!this.id) {
      this.nodes.push(createApprovalFlowNodeGroup("template"));
      this.bindDraft();
      return;
    }
    const result = await this.apollo
      .query({
        query: approvalFlowTemplateById,
        variables: { id: this.id },
        fetchPolicy: "no-cache",
        errorPolicy: "none",
      })
      .firstValuePromise();
    const template = result.data.approvalFlowTemplateById;
    if (!template) {
      this.message.error(this.I18N.ApprovalFlows.notFound);
      await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/approval-flows", refreshOrigin: true });
      return;
    }
    this.recordName = template.name;
    this.form.patchValue({
      name: template.name,
      description: template.description,
      orgCodes: template.orgCode ? [template.orgCode] : [],
      tags: template.tags,
      formFields: cleanFields(template.formFields, true),
    });
    this.nodes.clear();
    const sorted = [...(template.nodes ?? [])].sort((a, b) => a.index - b.index);
    if (!sorted.length) {
      this.nodes.push(createApprovalFlowNodeGroup("template"));
    } else {
      for (const node of sorted) {
        this.nodes.push(
          createApprovalFlowNodeGroup(
            "template",
            {
              id: node.id,
              name: node.name,
              auditRole: node.auditRole,
              index: node.index,
              carbonCopyUserIds: node.carbonCopyUserIds ?? [],
              auditUserId: node.auditUserId ?? "",
              description: node.description ?? "",
              formFields: cleanFields(node.formFields, false),
            },
            node.index,
          ),
        );
      }
    }
    this.bindDraft();
  }

  async cancel(): Promise<void> {
    await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/approval-flows" });
  }

  async submit(): Promise<void> {
    if (this.loadState() !== "ready") return;
    if (this.saving() || this.form.invalid || !this.nodes.length) {
      this.form.markAllAsTouched();
      if (!this.saving()) {
        this.message.error(this.I18N.ApprovalFlows.formInvalid);
      }
      return;
    }
    await this.draft.save(async value => {
      const orgCode = value.orgCodes?.[0] || undefined;
      const nodes: ApprovalFlowNodeTemplateDataInput[] = value.nodes.map((node: ApprovalFlowNodeFormValue, index: number) => ({
        id: node.id || "",
        name: node.name,
        auditRole: node.auditRole,
        index,
        carbonCopyUserIds: node.carbonCopyUserIds ?? [],
        auditUserId: node.auditUserId || null,
        description: node.description,
        formFields: cleanFields(node.formFields ?? [], false),
      }));
      const fields = {
        name: value.name, description: value.description, orgCode, approvalFlowNodeTemplates: nodes, tags: value.tags,
        formFields: cleanFields(value.formFields, true).map(field => ({ ...field, allowEdit: !!field.allowEdit })),
      };
      const id = this.id;
      if (id) {
        if (!await this.mutation.run(editApprovalFlowTemplate, { request: { id, ...fields } },
          data => data.editApprovalFlowTemplate?.id === id)) return false;
      } else {
        const result = await this.mutation.run(createApprovalFlowTemplate, { request: fields },
          data => !!data.createApprovalFlowTemplate?.id);
        if (!result) return false;
        this.id = result.createApprovalFlowTemplate.id;
      }
      this.recordName = value.name;
      this.message.success(this.I18N.ApprovalFlows.saveSuccess);
      return true;
    }, "/approval-flows");
  }
}
