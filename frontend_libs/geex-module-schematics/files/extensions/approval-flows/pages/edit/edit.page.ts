import { geex, EditLoadErrorComponent, EditPageLayoutComponent, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { Component, DestroyRef, inject, signal } from "@angular/core";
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
  private readonly lifetime = inject(DestroyRef);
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
    this.editConflict.reset();
    this.loadState.set("loading");
    this.id = id;
    this.savedTemplate = undefined;
    try {
      const apply = await this.readTemplate(params);
      if (params === this.params() && !this.lifetime.destroyed) apply?.();
    } catch {
      if (params === this.params()) this.loadState.set("failed");
    }
  }

  private async readTemplate(params: { id?: string }): Promise<(() => void) | undefined> {
    const tags = await this.apollo
      .query({ query: approvalFlowTags, fetchPolicy: "no-cache", errorPolicy: "none" })
      .firstValuePromise();
    if (params !== this.params()) return;
    if (tags.error || !Array.isArray(tags.data?.approvalFlowTags)) throw new Error("Missing approval tags");
    const choices = tags.data.approvalFlowTags;
    if (!this.id) return () => {
      this.tags = choices;
      this.nodes.clear();
      this.form.reset();
      this.nodes.push(createApprovalFlowNodeGroup("template"));
      this.ready();
    };
    const result = await this.apollo
      .query({
        query: approvalFlowTemplateById,
        variables: { id: this.id },
        fetchPolicy: "no-cache",
        errorPolicy: "none",
      })
      .firstValuePromise();
    if (params !== this.params()) return;
    const template = result.data?.approvalFlowTemplateById;
    if (result.error || template === undefined) throw new Error("Missing template result");
    if (template === null) {
      this.msgSrv.error(this.I18N.ApprovalFlows.notFound);
      await this.close(true);
      return;
    }
    if (template.id !== this.id || typeof template.revision !== "string" || !template.name ||
      !Array.isArray(template.tags) || !Array.isArray(template.formFields) || !Array.isArray(template.nodes) ||
      template.nodes.some(node => !node?.id || !node.name || !Array.isArray(node.formFields)))
      throw new Error("Incomplete approval template");
    const findOrg = () => template.orgCode ? geex.identity.orgs().find(org =>
      (org.tenantCode ?? "") === (geex.multiTenant?.current()?.code ?? "") && org.code === template.orgCode) : undefined;
    let org = findOrg();
    if (template.orgCode && !org) {
      await geex.identity.init(true);
      if (params !== this.params()) return;
      org = findOrg();
      if (!org) throw new Error("Missing template organization");
    }
    const organization = org ? { id: org.id, code: org.code } : null;
    return () => this.applyTemplate(template, choices, organization);
  }

  private applyTemplate(template: ApprovalFlowTemplateDetail, tags: string[], organization: OrganizationReferenceInput | null): void {
    this.tags = tags;
    this.savedTemplate = undefined;
    this.recordName = template.name;
    this.revision = template.revision;
    this.form.patchValue({
      name: template.name,
      description: template.description,
      organization,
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

  protected override readonly changeTypes = ["ApprovalFlowTemplate"];

  protected override async checkDataChange(active = () => true): Promise<void> {
    const id = this.id;
    if (!id || this.loadState() !== "ready" || this.editConflict.has(this.form)) return;
    const params = this.params(), revision = this.revision;
    const result = await this.apollo.query({
      query: approvalFlowTemplateById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    const current = () => active() && id === this.id && params === this.params() && revision === this.revision &&
      !this.saving && !this.mutation.pending() && !this.editConflict.has(this.form);
    if (!current() || result.data?.approvalFlowTemplateById?.revision === revision) return;
    if (!this.form.dirty && result.data?.approvalFlowTemplateById) {
      const apply = await this.readTemplate(params);
      if (!current()) return;
      if (apply && !this.form.dirty) { apply(); return; }
    }
    await this.refreshConflict(id);
  }

  private refreshConflict(id?: string): Promise<false> {
    const params = this.params();
    const tenant = geex.multiTenant?.current()?.code;
    const current = () => !this.lifetime.destroyed && id === this.id && params === this.params() &&
      tenant === geex.multiTenant?.current()?.code;
    return this.editConflict.reject(this.form, {
      current,
      confirm: () => this.mutation.confirmRefresh(),
      read: async () => {
        try {
          await geex.identity.init(true);
          if (!current()) return;
          if (!id) return () => this.form.controls.organization.setValue(null);
          return await this.readTemplate(params);
        } catch {
          if (current()) this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
          return;
        }
      },
      apply: apply => apply(),
    });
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
    if (this.editConflict.has(this.form)) return this.editConflict.retry(this.form);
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
      const params = this.params();
      const result = await this.mutation.run(createApprovalFlowTemplate, { request: fields },
        data => !!data.createApprovalFlowTemplate?.id, { createFor: () => this.params() });
      if (params !== this.params() || this.lifetime.destroyed) return false;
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
