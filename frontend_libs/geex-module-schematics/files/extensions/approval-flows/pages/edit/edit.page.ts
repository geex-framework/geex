import { geex, EditLoadErrorComponent, EditPageLayoutComponent, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { Component, signal } from "@angular/core";
import { isEqual } from "lodash-es";
import { FormArray, FormControl, FormGroup, Validators } from "@angular/forms";

import { ApprovalFieldEditorComponent } from "../../components/dynamic-form/field-editor.component";
import { ApprovalUiField, cleanFields } from "../../components/dynamic-form/form-model";
import { ApprovalFlowNodesEditorComponent, ApprovalFlowNodeFormValue, createApprovalFlowNodeGroup } from "../../components/nodes-editor";
import {
  approvalFlowTemplateById,
  type ApprovalFlowTemplateDetail,
  createApprovalFlowTemplate,
  editApprovalFlowTemplate,
  approvalFlowTags,
} from "../../graphql/operations.gql";

import type { ApprovalFlowNodeTemplateDataInput, OrganizationReferenceInput } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-approval-flow-template-edit",
  standalone: true,
  imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent, ApprovalFlowNodesEditorComponent, ApprovalFieldEditorComponent],
  templateUrl: "./edit.page.html",
})
export class ApprovalFlowTemplateEditPage extends RoutedEditComponent {
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = { id: { position: "pathParams" } };
  readonly loadState = signal<"loading" | "ready" | "failed">("loading");
  recordName = "";
  private revision = "";
  private savedTemplate?: ApprovalFlowTemplateDetail;
  id?: string;
  tags: string[] = [];
  readonly form = new FormGroup({
    name: new FormControl("", { nonNullable: true, validators: Validators.required }),
    description: new FormControl("", { nonNullable: true, validators: Validators.required }),
    organization: new FormControl<OrganizationReferenceInput | null>(null),
    nodes: new FormArray<FormGroup>([]),
    tags: new FormControl<string[]>([], { nonNullable: true }),
    formFields: new FormControl<ApprovalUiField[]>([], { nonNullable: true }),
  });

  protected override get unsavedConfirmTitle(): string {
    return this.I18N.ApprovalFlows.unsavedLeaveConfirm;
  }

  private ready(): void {
    this.form.markAsPristine();
    this.loadState.set("ready");
  }

  get nodes(): FormArray<FormGroup> {
    return this.form.controls.nodes;
  }

  override onRouted(params: { id?: string }): Promise<void> {
    return this.open(params, params.id);
  }

  private async open(params: { id?: string }, id?: string): Promise<void> {
    this.loadState.set("loading");
    this.id = id;
    this.savedTemplate = undefined;
    try {
      await this.load(params);
    } catch {
      if (params === this.params()) this.loadState.set("failed");
    }
  }

  private async load(params: { id?: string }): Promise<void> {
    const tags = await this.apollo
      .query({ query: approvalFlowTags, fetchPolicy: "no-cache", errorPolicy: "none" })
      .firstValuePromise();
    if (params !== this.params()) return;
    if (!this.id) {
      this.tags = tags.data.approvalFlowTags;
      this.nodes.clear();
      this.form.reset();
      this.nodes.push(createApprovalFlowNodeGroup("template"));
      this.ready();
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
    if (params !== this.params()) return;
    const template = result.data.approvalFlowTemplateById;
    if (!template) {
      this.msgSrv.error(this.I18N.ApprovalFlows.notFound);
      await this.close(true);
      return;
    }
    const findOrg = () => template.orgCode ? geex.identity.orgs().find(org =>
      (org.tenantCode ?? "") === (geex.multiTenant?.current()?.code ?? "") && org.code === template.orgCode) : undefined;
    let org = findOrg();
    if (template.orgCode && !org) {
      await geex.identity.init(true);
      if (params !== this.params()) return;
      org = findOrg();
      if (!org) throw new Error("Missing template organization");
    }
    this.tags = tags.data.approvalFlowTags;
    this.savedTemplate = undefined;
    this.recordName = template.name;
    this.revision = template.revision;
    this.form.patchValue({
      name: template.name,
      description: template.description,
      organization: org ? { id: org.id, code: org.code } : null,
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
    this.ready();
  }

  private async refreshConflict(id?: string): Promise<void> {
    const params = this.params();
    if (id !== this.id || !await this.mutation.confirmRefresh() || params !== this.params()) return;
    try {
      await geex.identity.init(true);
      if (params !== this.params() || id !== this.id) return;
      if (id) await this.load(params);
      else this.form.controls.organization.setValue(null);
    } catch {
      if (params === this.params()) this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
    }
  }

  private async verifySaved(id: string): Promise<boolean> {
    if (!this.savedTemplate) return true;
    try {
      const result = await this.apollo.query({
        query: approvalFlowTemplateById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
      }).firstValuePromise();
      if (id !== this.id) return false;
      const current = result.data.approvalFlowTemplateById;
      const fields = ({ revision, modifiedOn, ...rest }: ApprovalFlowTemplateDetail) => rest;
      if (!current || !isEqual(fields(current), fields(this.savedTemplate))) {
        await this.refreshConflict(id);
        return false;
      }
      this.revision = current.revision;
      this.savedTemplate = undefined;
      return true;
    } catch {
      this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
      return false;
    }
  }

  readonly save = async (): Promise<boolean> => {
    if (this.loadState() !== "ready") return false;
    if (!this.form.valid || !this.nodes.length) {
      this.form.markAllAsTouched();
      this.msgSrv.error(this.I18N.ApprovalFlows.formInvalid);
      return false;
    }
    const value = this.form.getRawValue();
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
      name: value.name, description: value.description, organization: value.organization, approvalFlowNodeTemplates: nodes, tags: value.tags,
      formFields: cleanFields(value.formFields, true).map(field => ({ ...field, allowEdit: !!field.allowEdit })),
    };
    const id = this.id;
    let saved: ApprovalFlowTemplateDetail | undefined;
    if (id) {
      if (!await this.verifySaved(id)) return false;
      const result = await this.mutation.run(editApprovalFlowTemplate, { request: { id, revision: this.revision, ...fields } },
        data => data.editApprovalFlowTemplate?.id === id);
      if (!result) {
        if (this.mutation.conflicted) await this.refreshConflict(id);
        return false;
      }
      saved = result.editApprovalFlowTemplate;
    } else {
      const result = await this.mutation.run(createApprovalFlowTemplate, { request: fields },
        data => !!data.createApprovalFlowTemplate?.id);
      if (!result) {
        if (fields.organization && this.mutation.conflicted) await this.refreshConflict();
        return false;
      }
      saved = result.createApprovalFlowTemplate;
    }
    if (!saved || this.id !== id) return false;
    this.id = saved.id;
    this.savedTemplate = saved;
    for (const node of saved.nodes) this.nodes.at(node.index).controls["id"]?.setValue(node.id);
    this.recordName = value.name;
    this.msgSrv.success(this.I18N.ApprovalFlows.saveSuccess);
    return true;
  };
}
