import { Component, computed, Injector, signal, TemplateRef, viewChild, ViewChild } from "@angular/core";
import { Validators } from "@angular/forms";
import { STChange, STColumn, STComponent } from "@delon/abc/st";
import { _HttpClient } from "@delon/theme";
import { escape } from "lodash-es";
import { firstValueFrom, map } from "rxjs";

import { AppPermission } from "@/gql";
import type { IRoleFilterInput } from "@/gql";
import { roleLists, setRoleDefault, updateRole, deleteRole, copyRole, roleCopyPreview } from "../../graphql/role.operations.gql";
import type { RoleBrief, roleCopyPreviewResult } from "../../graphql/role.operations.gql";
import { RoleGrantImpactComponent } from "./role-grant-impact.component";

import { RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { GeexEditConflict, isGeexConflict, ListPageLayoutComponent } from "@geexcode/geex-angular";
import { GeexFilterBarComponent, RoutedListComponent } from "@geexcode/geex-angular";

type RoleRow = RoleBrief & { defaultRoleRevision: string };
type CopyPreview = roleCopyPreviewResult["roleCopyPreview"];

export type RoleParams = {
  pi: number;
  ps: number;
  name: string;
};

@Component({
  selector: "app-role-list",
  templateUrl: "./list.page.html",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent, RoleGrantImpactComponent],
})
export class RoleListComponent extends RoutedListComponent<RoleParams, RoleRow> {
  protected override readonly changeTypes = ["Role"];
  private readonly copyAcl = {
    mode: "allOf" as const,
    role: [AppPermission.identity_mutation_copyRole, AppPermission.authorization_mutation_authorize],
  };
  override columns? = computed<Array<STColumn<RoleRow>>>(() => [
    {
      title: "",
      width: 30,
      type: "checkbox",
      index: "checked",
      fixed: "left",
      className: ["text-center"],
    },
    {
      title: this.I18N.Common.list.name,
      index: "name", width: 240, fixed: "left",
    },
    {
      title: this.I18N.Identity.role.codeLabel,
      index: "code", width: 180,
    },
    {
      title: this.I18N.Identity.role.status,
      index: "isEnabled", width: 120,
      format: item => item.isEnabled ? this.I18N.Identity.role.active : this.I18N.Identity.role.inactive,
      className: "text-center",
    },
    {
      title: this.I18N.Identity.role.columnIsDefault,
      index: "isDefault", width: 124,
      type: "yn",
      className: "text-center",
    },
    {
      title: this.I18N.Identity.user.columnCreatedOn,
      type: "date",
      index: "createdOn",
      className: "text-center",
    },
    {
      title: this.I18N.Common.list.actions,
      fixed: "right",
      buttons: [
        {
          icon: "copy",
          text: this.I18N.Identity.role.copy,
          click: item => this.copy(item),
          acl: this.copyAcl,
        },
        {
          icon: "edit",
          text: this.I18N.Identity.role.setDefault,
          iif(item, btn, column) {
            return !item.isDefault;
          },
          iifBehavior: "disabled",
          click: item => this.setRoleDefault(item),
          acl: AppPermission.identity_mutation_setRoleDefault,
        },
        {
          icon: "edit",
          text: this.I18N.Common.action.edit,
          iif: item => this.can(AppPermission.authorization_mutation_authorize) ||
            (!item.isStatic && this.can(AppPermission.identity_mutation_editRole)),
          click: item => this.tabs.open(["edit", item.id], { relativeTo: this.route }),
        },
        {
          text: this.I18N.Common.action.enable,
          iif: item => !item.isStatic && !item.isEnabled,
          click: item => this.setAvailability(item, true),
          acl: AppPermission.identity_mutation_editRole,
        },
        {
          text: this.I18N.Common.action.disable,
          iif: item => !item.isStatic && item.isEnabled,
          click: item => this.setAvailability(item, false),
          acl: AppPermission.identity_mutation_editRole,
        },
        {
          icon: "delete",
          text: this.I18N.Common.action.delete,
          iif: item => !item.isStatic,
          click: item => this.batchDelete(item),
          acl: AppPermission.identity_mutation_deleteRole,
        },
      ],
      className: "text-center",
    },
  ]);

  protected override async loadPage(params: RoleParams) {
    let filter = undefined as IRoleFilterInput;
    if (params.name) {
      filter = {
        ...filter,
        name: {
          contains: params.name,
        },
      };
    }
    let res = await this.apollo
      .query({
        query: roleLists,
        errorPolicy: "none",
        variables: {
          skip: (params.pi - 1) * params.ps,
          take: params.ps,
          filter,
        },
        fetchPolicy: "no-cache",
      })
      .firstValuePromise();
    const { roles, defaultRoleRevision } = res.data;
    if (res.error || typeof defaultRoleRevision !== "string") throw res.error ?? new Error("Missing default role revision");
    return { ...roles, items: roles.items?.map(role => ({ ...role, defaultRoleRevision })) };
  }
  override routeParamsMappings: RouteParamsMappings<RoleParams> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    name: { position: "queryParams", default: "" },
  };

  selectChange(data: RoleRow[]): void {
    //console.log(data);
  }

  batchApprove(approvePassOrCancel: boolean) {}

  add(): void {
    this.tabs.open(["edit"], { relativeTo: this.route });
  }
  private readonly copyTpl = viewChild.required<TemplateRef<unknown>>("copyTpl");
  private readonly copyReviewTpl = viewChild.required<TemplateRef<unknown>>("copyReviewTpl");
  readonly copyReview = signal<CopyPreview | undefined>(undefined);
  readonly copySource = signal<RoleBrief | undefined>(undefined);
  readonly copyForm = this.fb.nonNullable.group({
    toRoleCode: this.fb.nonNullable.control("", [
      Validators.required, Validators.pattern(/\S/),
      control => control.value.trim() === this.copySource()?.code ? { sameRole: true } : null,
    ]),
    toRoleName: [""],
  });
  // The first invalid save touches the field without emitting a status change.
  readonly copyCodeInvalid = this.copyForm.controls.toRoleCode.events.pipe(
    map(({ source }) => source.invalid && (source.touched || source.dirty)),
  );

  private async readCopySource(id: string) {
    const { data, error } = await this.apollo.query({
      query: roleLists, variables: { take: 1, filter: { id: { eq: id } } }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    const fresh = data?.roles?.items?.[0];
    if (error) throw error;
    if (data?.roles?.totalCount !== 1 || fresh?.id !== id || typeof fresh.revision !== "string") {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      return;
    }
    return fresh;
  }

  private async confirmCopy(preview: CopyPreview) {
    this.copyReview.set(preview);
    try {
      const dialog = this.nzModalSrv.create({
        nzTitle: this.I18N.Identity.permission.preview,
        nzContent: this.copyReviewTpl(),
        nzWidth: 800,
        nzCentered: true,
        nzBodyStyle: { maxHeight: "65vh", overflow: "auto" },
        nzMaskClosable: false,
        nzAutofocus: "cancel",
        nzOkDanger: true,
        nzOkText: this.I18N.Identity.role.copyReplace,
        nzCancelText: this.I18N.Geex.cancel,
        nzOnOk: () => true,
      });
      return await firstValueFrom(dialog.afterClose, { defaultValue: false }) === true;
    } finally {
      this.copyReview.set(undefined);
    }
  }

  copy(item: RoleRow): void {
    if (!this.can(this.copyAcl) || this.mutation.pending()) return;
    this.copySource.set(item);
    this.copyForm.reset({ toRoleCode: "", toRoleName: "" });
    const recovery = new GeexEditConflict();
    const recover = (source: RoleBrief) => recovery.reject(source, {
      current: () => this.copySource() === source,
      confirm: () => this.mutation.confirmRefresh(this.I18N.Geex.mutation.selectionChanged),
      read: () => this.readCopySource(source.id),
      apply: fresh => {
        this.copySource.set(fresh);
        this.copyForm.controls.toRoleCode.updateValueAndValidity();
      },
    });
    this.mutation.openForm({
      nzTitle: this.I18N.Identity.role.copyTitle,
      nzContent: this.copyTpl(),
      form: this.copyForm,
      review: {
        required: () => recovery.has(this.copySource()),
        refresh: () => recovery.retry(this.copySource()!),
      },
      watch: {
        types: this.changeTypes,
        check: async current => {
          const source = this.copySource()!;
          if (recovery.has(source)) return;
          const fresh = await this.readCopySource(source.id);
          if (current() && fresh?.revision !== source.revision) await recover(source);
        },
      },
      afterSuccess: () => this.refresh(),
      submit: async () => {
        const source = this.copySource()!;
        if (!this.can(this.copyAcl) || this.copyForm.invalid || recovery.has(source)) return false;
        const form = this.copyForm.getRawValue();
        const variables = { source: { id: source.id, revision: source.revision }, toRoleCode: form.toRoleCode.trim() };
        let preview: CopyPreview;
        try {
          const { data, error } = await this.apollo.query({
            query: roleCopyPreview, variables, fetchPolicy: "no-cache", errorPolicy: "none",
          }).firstValuePromise();
          if (error) throw error;
          preview = data?.roleCopyPreview;
          const revision = preview?.permissions?.permissionRevision;
          if (!preview?.permissions || (preview.targetId === null
            ? revision !== null || preview.targetName !== null
            : !preview.targetId || !preview.targetName || !revision)) throw new Error("Incomplete role copy preview");
        } catch (error) {
          if (isGeexConflict(error)) return recover(source);
          this.msgSrv.error(this.I18N.Identity.permission.loadFailed);
          return false;
        }
        if (preview.targetId === null) {
          if (!this.can(AppPermission.identity_mutation_createRole)) {
            this.msgSrv.warning(this.I18N.Identity.role.copyCreateRequired);
            return false;
          }
        } else if (!await this.confirmCopy(preview)) return false;
        if (!this.can(this.copyAcl) || this.copySource() !== source || recovery.has(source)) return false;
        const saved = await this.mutation.run(copyRole, {
          request: { ...variables, targetPermissionRevision: preview.permissions.permissionRevision,
            toRoleName: preview.targetId === null ? form.toRoleName.trim() || null : null },
        }, data => !!data.copyRole?.id && data.copyRole.code === variables.toRoleCode &&
          (preview.targetId === null ? data.copyRole.id !== source.id : data.copyRole.id === preview.targetId));
        if (!saved) return this.mutation.conflicted ? recover(source) : false;
        this.msgSrv.success(this.I18N.Identity.role.copySuccess);
        return true;
      },
    });
  }
  private setAvailability(role: RoleBrief, isEnabled: boolean): void {
    if (role.isStatic || role.isEnabled === isEnabled || this.mutation.pending() || !this.can(AppPermission.identity_mutation_editRole)) return;
    const rows = this.data();
    if (this.pageConflict.has(rows)) {
      void this.pageConflict.retry(rows);
      return;
    }
    const labels = this.I18N.Identity.role;
    this.nzModalSrv.confirm({
      nzTitle: (isEnabled ? labels.confirmEnable : labels.confirmDisable).replace("{name}", () => escape(role.name)),
      nzContent: isEnabled ? labels.enableHint : labels.disableHint,
      nzOkText: isEnabled ? this.I18N.Common.action.enable : this.I18N.Common.action.disable,
      nzCancelText: this.I18N.Geex.cancel,
      nzOnCancel: () => !this.mutation.pending(),
      nzOnOk: async () => {
        if (!this.can(AppPermission.identity_mutation_editRole)) return false;
        if (this.data() !== rows) return true;
        if (this.pageConflict.has(rows)) return this.pageConflict.retry(rows);
        const result = await this.mutation.run(updateRole, { request: { id: role.id, revision: role.revision, isEnabled } },
          data => data.updateRole?.id === role.id && data.updateRole.isEnabled === isEnabled);
        if (!result) {
          if (!this.mutation.conflicted) return false;
          await this.rejectPage(rows);
          return true;
        }
        this.msgSrv.success(this.I18N.Common.message.operationSuccess);
        await this.refresh();
        return true;
      },
    });
  }

  async setRoleDefault({ id, revision, defaultRoleRevision }: RoleRow): Promise<void> {
    if (this.mutation.pending() || this.pageConflict.refreshing()) return;
    const rows = this.data();
    if (this.pageConflict.has(rows)) {
      await this.pageConflict.retry(rows);
      return;
    }
    if (!rows.some(row => row.id === id && row.revision === revision && row.defaultRoleRevision === defaultRoleRevision)) return;
    const saved = await this.mutation.run(setRoleDefault, { roleId: id, revision, defaultRoleRevision }, data => data.setRoleDefault === true);
    if (saved) await this.refresh();
    else if (this.mutation.conflicted) await this.rejectPage(rows);
  }
  async sync() {
    this.msgSrv.warning(this.I18N.Identity.role.syncNotAvailable);
    return;
  }

  batchDelete(item?: RoleRow) {
    if (item ? item.isStatic : this.selectedData().some(role => role.isStatic)) {
      this.msgSrv.warning(this.I18N.Identity.role.staticDelete);
      return Promise.resolve(false);
    }
    return this.reviewedOperation(item ? [item] : this.selectedData(), async targets =>
      !!await this.mutation.run(deleteRole, { targets }, data => data.deleteRole === true), {
      title: item ? this.I18N.Identity.role.confirmDelete.replace("{name}", () => item.name) : this.I18N.Identity.role.confirmBatchDelete,
    });
  }
}
