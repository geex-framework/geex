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

  override async onRouted(params: { id?: string }): Promise<void> {
    this.editConflict.reset();
    this.loadState.set("loading");
    if (this.id !== params.id) this.revision = "";
    this.id = params.id;
    this.savedTemplate = undefined;
    try {
      const apply = await this.readTemplate(params);
      if (params !== this.params() || this.lifetime.destroyed) return;
      if (apply === null) await this.close(true);
      else apply?.();
    } catch {
      if (params === this.params()) this.loadState.set("failed");
    }
  }

  private async readDetail(id: string) {
    const result = await this.apollo.query({
      query: approvalFlowTemplateById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    const template = result.data?.approvalFlowTemplateById;
    if (result.error || template === undefined) throw new Error("Missing template result");
    if (template === null) return null;
    if (template.id !== id || typeof template.revision !== "string" ||
        (!template.revision && this.id === id && this.revision)) throw new Error("Unexpected template ID or revision");
    if (!template.name || !Array.isArray(template.tags) || !Array.isArray(template.formFields) || !Array.isArray(template.nodes) ||
      template.nodes.some(node => !node?.id || !node.name || !Array.isArray(node.formFields)))
      throw new Error("Incomplete approval template");
    return template;
  }

  private async readTemplate(params: { id?: string }, initial?: ApprovalFlowTemplateDetail): Promise<(() => void) | null | undefined> {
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
    const template = initial ?? await this.readDetail(this.id);
    if (params !== this.params() || this.lifetime.destroyed) return;
    if (template === null) {
      this.msgSrv.error(this.I18N.ApprovalFlows.notFound);
      return null;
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
    const params = this.params(), revision = this.revision, saved = this.savedTemplate;
    const latest = await this.readDetail(id);
    const current = () => active() && id === this.id && params === this.params() && revision === this.revision &&
      saved === this.savedTemplate && !this.mutation.pending();
    if (!current() || this.saving || this.editConflict.has(this.form) || latest?.revision === revision) return;
    if (this.acceptCommittedTemplate(latest)) return;
    await this.refreshConflict(id, latest && !this.form.dirty ? { template: latest, current } : undefined);
  }

  private refreshConflict(id?: string, initial?: { template: ApprovalFlowTemplateDetail; current(): boolean }): Promise<false> {
    const params = this.params();
    const tenant = geex.multiTenant?.current()?.code;
    const current = () => !this.lifetime.destroyed && id === this.id && params === this.params() &&
      tenant === geex.multiTenant?.current()?.code;
    return this.editConflict.reject(this.form, {
      current,
      confirm: async () => !!initial || this.mutation.confirmRefresh(),
      read: async () => {
        const first = initial;
        initial = undefined;
        const valid = () => current() && (!first || first.current());
        try {
          if (first) {
            const apply = await this.readTemplate(params, first.template);
            if (!valid()) return;
            if (!this.form.dirty) return apply;
            if (!await this.mutation.confirmRefresh() || !current()) return;
          }
          await geex.identity.init(true);
          if (!current()) return;
          if (!id) return () => this.form.controls.organization.setValue(null);
          return await this.readTemplate(params);
        } catch {
          if (valid()) this.msgSrv.error(this.I18N.ApprovalFlows.detail.refreshFailed);
          return;
        }
      },
      apply: apply => apply(),
    });
  }

  private acceptCommittedTemplate(current: ApprovalFlowTemplateDetail | null): boolean {
    if (!current || !this.savedTemplate) return false;
    if (!current.revision) throw new Error("Missing committed template revision");
    const fields = ({ revision, modifiedOn, ...rest }: ApprovalFlowTemplateDetail) => rest;
    if (!isEqual(fields(current), fields(this.savedTemplate))) return false;
    this.revision = current.revision;
    this.savedTemplate = undefined;
    return true;
  }

  private async verifySaved(id: string): Promise<boolean> {
    const saved = this.savedTemplate;
    if (!saved) return true;
    try {
      const current = await this.readDetail(id);
      if (id !== this.id || saved !== this.savedTemplate || this.lifetime.destroyed) return false;
      if (this.acceptCommittedTemplate(current)) return true;
      return await this.refreshConflict(id);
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
        data => !!data.createApprovalFlowTemplate?.id);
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
