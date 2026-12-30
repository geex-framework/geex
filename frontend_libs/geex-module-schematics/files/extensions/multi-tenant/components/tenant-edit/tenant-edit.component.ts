import { Component, inject, OnInit, signal, TemplateRef, ViewChild } from "@angular/core";
import { FormControl, Validators } from "@angular/forms";
import { Apollo } from "apollo-angular";
import { NzModalService } from "ng-zorro-antd/modal";
import { firstValueFrom } from "rxjs";
import { AppPermission } from "@/gql";
import { ModalComponentBase, GEEX_I18N, GeexMutation, passwordDigest } from "@geexcode/geex-angular";

import {
  editTenant, createTenant, tenantPermissionOptions,
  type editTenantResult, type tenantPermissionOptionsResult,
} from "../../graphql/operations.gql";
import { SharedModule } from "@/shared/shared.module";
import { TenantTargetCheck } from "../tenant-target";

type PermissionOptions = tenantPermissionOptionsResult["tenantPermissionOptions"];

@Component({
  selector: "app-tenant-edit",
  templateUrl: "./tenant-edit.component.html",
  standalone: true,
  imports: [SharedModule],
  styles: [`
    form { max-height: 68vh; overflow: auto; padding-inline: 2px 8px; }
    .permission-heading, .role { display: flex; align-items: baseline; justify-content: space-between; gap: 8px; }
    .permission-heading { margin-bottom: 4px; }
    .limit { margin-top: 12px; height: clamp(160px, 28vh, 310px); overflow: auto; }
    .role, .change { overflow-wrap: anywhere; }
    .confirm { margin-block: 10px; }
  `],
})
export class TenantEditComponent extends ModalComponentBase implements OnInit {
  readonly I18N = inject(GEEX_I18N);
  readonly mutation = new GeexMutation();
  readonly target = new TenantTargetCheck();
  readonly code = new FormControl("", { nonNullable: true, validators: Validators.pattern(/\S/) });
  readonly name = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] });
  readonly initialize = new FormControl(false, { nonNullable: true });
  readonly adminUsername = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] });
  readonly password = new FormControl("", { nonNullable: true, validators: [Validators.required, Validators.minLength(6)] });
  private readonly apollo = inject(Apollo);
  private readonly modal = inject(NzModalService);
  @ViewChild("revokePreview") private revokePreview!: TemplateRef<unknown>;
  readonly options = signal<PermissionOptions | undefined>(undefined);
  readonly loadingPermissions = signal(false);
  readonly confirming = signal(false);
  readonly roleCodes = ["admin", "user"];
  confirmed = false;
  stale = false;
  selected: string[] = [];
  tenant?: editTenantResult["editTenant"];

  ngOnInit(): void {
    if (this.tenant) {
      this.name.setValue(this.tenant.name);
      this.watchChanges(["Tenant", "Role", "User"], () => this.busy, async current => {
        if (!this.stale) await this.loadPermissions(current);
      });
    }
    else this.code.addValidators(Validators.required);
    this.code.updateValueAndValidity();
    this.configureForm({
      title: this.tenant ? this.I18N.MultiTenant.edit.updateTitle : this.I18N.MultiTenant.edit.createTitle,
      dirty: () => !!this.code.value || this.name.value.trim() !== (this.tenant?.name ?? "") || this.initialize.value ||
        this.confirmed || this.added.length > 0 || this.removed.length > 0,
      saving: () => this.busy,
      disabled: () => this.target.blocked || this.invalid,
      save: () => this.submit(),
    });
    void this.loadPermissions();
  }

  get busy(): boolean { return this.mutation.pending() || this.confirming() || this.loadingPermissions() || this.target.checking; }

  get added(): string[] {
    const data = this.options();
    return data ? this.selected.filter(key => !data.allowedPermissions.includes(key)) : [];
  }

  get removed(): string[] {
    return this.options()?.allowedPermissions.filter(key => !this.selected.includes(key)) ?? [];
  }

  roles(code: string) {
    return this.options()?.roles.filter(role => role.code === code) ?? [];
  }

  get blocked(): boolean {
    return this.roleCodes.some(code => this.roles(code).length > 1 || this.roles(code).some(role => !role.isEnabled));
  }

  get invalid(): boolean {
    if (this.code.invalid || this.name.invalid || this.loadingPermissions()) return true;
    if (!this.tenant) return !this.options() || (this.initialize.value && (
      this.adminUsername.invalid || this.password.invalid || !this.selected.some(key => this.options()!.availablePermissions.includes(key))));
    if (!this.options()?.tenantRevision) return true;
    if (this.added.length || this.removed.length) return !!this.options()?.requiresConfirmation && !this.confirmed;
    return !this.confirmed && this.name.value.trim() === this.tenant.name;
  }

  async loadPermissions(current?: () => boolean): Promise<void> {
    const previous = this.options();
    if (this.target.blocked || this.loadingPermissions() || (previous && !this.stale && !current)) return;
    this.loadingPermissions.set(true);
    try {
      const result = await firstValueFrom(this.apollo.query({
        query: tenantPermissionOptions, variables: { code: this.tenant?.code }, fetchPolicy: "no-cache", errorPolicy: "none",
      }));
      const options = result.data?.tenantPermissionOptions;
      if (result.error || !options) return;
      const keys = new Set<string>(Object.values(AppPermission));
      if (options.availablePermissions.some(key => !keys.has(key))) return;
      if (this.tenant) {
        if (!options.tenantName || !options.tenantRevision || (current && !current())) return;
        if (current && previous?.version === options.version && previous.tenantRevision === options.tenantRevision) return;
        const draft = this.name.value.trim();
        const rename = draft !== this.tenant.name;
        const permissions = this.confirmed || !!this.added.length || !!this.removed.length;
        // 首次读取也可能是失败后的重试. 列表名称是此时仅有的编辑基线.
        const firstDraft = !previous && rename;
        const changedName = options.tenantName !== this.tenant.name;
        let retainDraft = firstDraft && !changedName;
        if (previous ? this.stale || rename || permissions : firstDraft && changedName) {
          this.stale = true;
          if (permissions || !rename) {
            if (!await this.mutation.confirmRefresh()) return;
          } else {
            const action = await this.mutation.reviewChanges([{
              label: this.I18N.MultiTenant.edit.name, baseline: this.tenant.name, latest: options.tenantName, draft, changed: true,
            }], true);
            if (action === "keep") return;
            retainDraft = action === "overwrite";
          }
          if (current && !current()) return;
        }
        this.name.reset(retainDraft ? draft : options.tenantName);
        if (retainDraft) this.name.markAsDirty();
        this.tenant = { ...this.tenant, name: options.tenantName };
      }
      this.confirmed = false;
      this.selected = [...options.allowedPermissions];
      this.options.set(options);
      this.stale = false;
    } catch {
      // A failed refresh keeps the last complete baseline and the user's edits.
    } finally {
      this.loadingPermissions.set(false);
    }
  }

  private async confirmRevocation(): Promise<boolean> {
    this.confirming.set(true);
    try {
      const labels = this.I18N.MultiTenant.edit;
      const dialog = this.modal.create({
        nzTitle: labels.confirmRevoke, nzContent: this.revokePreview,
        nzBodyStyle: { maxHeight: "58vh", overflow: "auto" },
        nzOkDanger: true, nzOkText: labels.revoke, nzCancelText: this.I18N.Geex.cancel,
        nzCentered: true, nzMaskClosable: false, nzAutofocus: "cancel", nzOnOk: () => true,
      });
      return await firstValueFrom(dialog.afterClose) === true;
    } finally {
      this.confirming.set(false);
    }
  }

  async submit(): Promise<void> {
    if (this.busy) return;
    if (this.tenant && this.target.blocked) return this.target.verify(this.apollo, this.tenant, this.nzModalRef);
    if (this.invalid) return;
    if (this.stale) return this.loadPermissions();
    const tenant = this.tenant;
    const code = tenant?.code ?? this.code.value.trim();
    const name = this.name.value.trim();
    const options = this.options();
    const allowedPermissions = Object.values(AppPermission).filter(key =>
      options?.availablePermissions.includes(key) && this.selected.includes(key));
    if (tenant) {
      if (this.removed.length && !await this.confirmRevocation()) return;
      const permissionLimit = options && (this.confirmed || this.added.length || this.removed.length)
        ? { version: options.version, allowedPermissions } : undefined;
      if (!options?.tenantRevision) return;
      const request = { code, ...(name === tenant.name ? {} : { name, revision: options.tenantRevision }), permissionLimit };
      const result = await this.mutation.run(editTenant, { request },
        ({ editTenant: updated }) => updated?.id === tenant.id && updated.code === code && updated.name === name);
      if (result) this.success();
      else if (this.mutation.notFound) await this.target.verify(this.apollo, tenant, this.nzModalRef);
      else if (this.mutation.conflicted) {
        this.stale = true;
        await this.loadPermissions();
      }
      return;
    }
    const initialization = this.initialize.value ? {
      adminUsername: this.adminUsername.value.trim(), password: passwordDigest(this.password.value),
    } : undefined;
    const result = await this.mutation.run(createTenant, { request: { code, name, allowedPermissions, initialization } },
      ({ createTenant: created }) => !!created?.id && created.code === code && created.name === name);
    if (result) this.success();
  }
}
