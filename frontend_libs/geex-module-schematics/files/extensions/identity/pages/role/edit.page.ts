import { Component, signal, TemplateRef, ViewChild } from "@angular/core";
import { FormControl, Validators } from "@angular/forms";
import { firstValueFrom } from "rxjs";
import { EditLoadErrorComponent, EditPageLayoutComponent, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { AppPermission, AuthorizeTargetType, type CreateRoleRequest, type UpdateRoleRequest } from "@/gql";
import {
  authorize, createRole, roleAssignablePermissions, roleById, rolePermissionPreview, updateRole,
  type RoleDetail, type RoleGrantImpact,
} from "../../graphql/role.operations.gql";
import { RoleGrantImpactComponent } from "./role-grant-impact.component";

type PermissionPreview = RoleGrantImpact & { roleName: string; changed: boolean };
type RoleFields = { name: string; code: string; permissions: string[] };
type RoleData = { entity?: RoleDetail; available?: string[]; canGrant: boolean };

// The server enumerates grants in catalog order. The permission picker emits sorted keys.
function withSortedPermissions(role: RoleDetail): RoleDetail {
  return { ...role, permissions: [...role.permissions].sort() };
}

export type RoleEditComponentParams = {
  id: string;
};

@Component({
  selector: "app-role-edit",
  templateUrl: "./edit.page.html",
  standalone: true,
  imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent, RoleGrantImpactComponent],
})
export class RoleEditComponent extends RoutedEditComponent<RoleEditComponentParams, RoleDetail, RoleFields> {
  protected override readonly listPermission = AppPermission.identity_query_roles;
  @ViewChild("permissionPreview") private permissionPreview!: TemplateRef<unknown>;
  readonly availablePermissions = signal<string[] | undefined>(undefined);
  readonly loadFailed = signal(false);
  readonly preview = signal<PermissionPreview | undefined>(undefined);
  routeParamsMappings: RouteParamsMappings<RoleEditComponentParams> = {
    id: { position: "pathParams", default: null },
  };

  override async onRouted(params: RoleEditComponentParams) {
    this.title.set(params.id ? this.I18N.Identity.role.editTitle : this.I18N.Identity.role.createTitle);
    const state = await this.readRole(params);
    if (state && params === this.params()) this.applyRole(state);
  }

  private async readDetail(id: string) {
    const res = await this.apollo.query({
      query: roleById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    if (res.error) throw res.error;
    const items = res.data?.roles?.items;
    if (!Array.isArray(items)) throw new Error("Missing roles.items");
    if (!items.length) return;
    const entity = items[0];
    if (entity?.id !== id || typeof entity.revision !== "string" ||
        (!entity.revision && this.entity?.id === id && this.entity.revision)) throw new Error("Unexpected role ID or revision");
    return withSortedPermissions(entity);
  }

  private async readRole(params: RoleEditComponentParams, editing = false, initial?: { entity?: RoleDetail }) {
    const id = editing ? this.entity?.id : params.id;
    const entity = initial ? initial.entity : id ? await this.readDetail(id) : undefined;
    if (params !== this.params() || (entity && entity.id !== id)) return;
    if (id && !entity) {
      if (editing) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      else await this.close();
      return;
    }
    let available: string[] | undefined;
    const canGrant = this.can(AppPermission.authorization_mutation_authorize);
    if (canGrant) {
      try {
        available = await this.readPermissions(params, id);
      } catch (error) {
        if (editing) throw error;
      }
      if (params !== this.params()) return;
    }
    return { entity, available, canGrant };
  }

  private applyRole({ entity, available, canGrant }: RoleData) {
    this.preview.set(undefined);
    if (entity) this.title.set(entity.name);
    this.entity = entity;
    this.availablePermissions.set(available);
    this.loadFailed.set(canGrant && !available);
    this.bindForm(this.fb.build({
      name: new FormControl(this.entity?.name ?? "", {
        nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)],
      }),
      code: new FormControl(this.entity?.code ?? "", { nonNullable: true }),
      permissions: new FormControl({
        value: [...(this.entity?.permissions ?? [])],
        disabled: !canGrant,
      }, { nonNullable: true }),
    }));
  }

  private async readPermissions(params: RoleEditComponentParams, id = params.id): Promise<string[]> {
    const result = await firstValueFrom(this.apollo.query({
      query: roleAssignablePermissions, variables: { roleId: id || null }, fetchPolicy: "no-cache", errorPolicy: "none",
    }));
    if (result.error || !Array.isArray(result.data?.roleAssignablePermissions)) throw result.error ?? new Error("Missing permissions");
    return result.data.roleAssignablePermissions;
  }

  async loadPermissions(params: RoleEditComponentParams): Promise<void> {
    this.loadFailed.set(false);
    try {
      const available = await this.readPermissions(params);
      if (params === this.params()) this.availablePermissions.set(available);
    } catch {
      if (params === this.params()) this.loadFailed.set(true);
    }
  }

  private async confirmPermissions(roleId: string | null, roleName: string, permissions: string[], original: string[]) {
    let change: RoleGrantImpact;
    try {
      const { data, error } = await firstValueFrom(this.apollo.query({
        query: rolePermissionPreview,
        variables: { roleId, allowedPermissions: permissions as AppPermission[] },
        fetchPolicy: "no-cache", errorPolicy: "none",
      }));
      if (error || !data?.rolePermissionPreview) throw error ?? new Error("Missing preview");
      change = data.rolePermissionPreview;
      if (roleId && !change.permissionRevision) throw new Error("Missing grant revision");
    } catch {
      this.msgSrv.error(this.I18N.Identity.permission.loadFailed);
      return false;
    }
    this.preview.set({
      ...change, roleName,
      changed: ![...change.before].sort().sequenceEqual(original),
    });
    const dialog = this.nzModalSrv.create({
      nzTitle: this.I18N.Identity.permission.preview,
      nzContent: this.permissionPreview,
      nzWidth: 800,
      nzCentered: true,
      nzBodyStyle: { maxHeight: "65vh", overflow: "auto" },
      nzMaskClosable: false,
      nzOkText: this.I18N.Identity.permission.confirm,
      nzCancelText: this.I18N.Geex.cancel,
      nzOnOk: () => true,
    });
    return await firstValueFrom(dialog.afterClose) === true ? change : false;
  }

  protected override readonly changeTypes = ["Role"];

  protected override async checkDataChange(active = () => true): Promise<void> {
    const params = this.params(), form = this.entityForm, item = this.entity;
    if (!item?.id || !form || this.editConflict.has(form)) return;
    const entity = await this.readDetail(item.id);
    const current = () => active() && !this.mutation.pending();
    if (!current() || this.saving || this.entity !== item || form !== this.entityForm ||
        params !== this.params() || this.editConflict.has(form) || entity?.revision === item.revision) return;
    if (this.acceptCommitted(entity)) return;
    await this.refreshConflict(form, true, { entity, current });
  }

  private async refreshConflict(
    form: GeexTypedFormGroup<RoleFields>, changed = this.mutation.conflicted, initial?: { entity?: RoleDetail; current?(): boolean },
  ): Promise<false> {
    if (!changed) return false;
    const params = this.params(), baseline = this.entity;
    const notification = !!initial?.current;
    const current = () => form === this.entityForm && params === this.params() && baseline === this.entity;
    return this.editConflict.reject(form, {
      current,
      read: async () => {
        const first = initial;
        initial = undefined;
        const valid = () => current() && (first?.current?.() ?? true);
        try {
          const state = await this.readRole(params, true, first);
          if (valid()) return state;
        } catch {
          if (valid()) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
        }
        return;
      },
      review: async state => {
        if (notification && !form.dirty) return "refresh";
        const edits = form.getChanges();
        const rename = edits.name !== undefined;
        return this.mutation.reviewChanges([
          { label: this.I18N.Common.list.name, baseline: this.entity?.name, latest: state.entity?.name,
            draft: edits.name, changed: rename },
        ], rename && !edits.permissions && !!state.entity && !state.entity.isStatic &&
          this.can(AppPermission.identity_mutation_editRole));
      },
      apply: (state, overwrite) => {
        const name = form.controls.name.value;
        this.applyRole(state);
        if (overwrite && this.entityForm) {
          this.entityForm.controls.name.setValue(name);
          this.entityForm.controls.name.markAsDirty();
        }
      },
    });
  }

  readonly save = async (form: GeexTypedFormGroup<RoleFields>): Promise<boolean> => {
    if (form !== this.entityForm) return false;
    if (this.editConflict.has(form)) return this.editConflict.retry(form);
    const id = this.entity?.id;
    const name = form.value.name;
    const changes = form.getChanges();
    const roleChanged = !id || changes.name !== undefined;
    const permissions = changes.permissions as AppPermission[] | undefined;
    const permissionsChanged = permissions !== undefined;
    if (!roleChanged && !permissionsChanged) {
      this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
      return false;
    }
    if (roleChanged && (this.entity?.isStatic || !this.can(id ? AppPermission.identity_mutation_editRole : AppPermission.identity_mutation_createRole))) return false;
    let permissionRevision: string | undefined;
    if (permissionsChanged) {
      if (!this.can(AppPermission.authorization_mutation_authorize)) return false;
      const review = await this.confirmPermissions(id || null, name, permissions, this.entity?.permissions ?? []);
      if (!review || form !== this.entityForm) return false;
      permissionRevision = review.permissionRevision ?? undefined;
      if (id && !permissionRevision) return false;
    }
    const grants = permissionsChanged ? { allowedPermissions: permissions } : {};
    if (!id) {
      const request: CreateRoleRequest = { roleName: name, roleCode: form.value.code?.trim() || name, ...grants };
      const result = await this.mutation.run(createRole, { request }, data => !!data.createRole?.id);
      if (!result) return false;
      if (form === this.entityForm) {
        this.rememberSaved(withSortedPermissions(result.createRole));
        form.controls.code.setValue(result.createRole.code, { emitEvent: false });
      }
    } else if (roleChanged) {
      if (this.entity?.id !== id) return false;
      const revision = await this.revisionForEdit(this.entity, key => this.readDetail(key),
        (entity?: RoleDetail) => this.refreshConflict(form, true, { entity }));
      if (revision === undefined || form !== this.entityForm) return false;
      const request: UpdateRoleRequest = { id, revision, name, ...grants, ...(permissionRevision ? { permissionRevision } : {}) };
      const updated = await this.mutation.run(updateRole, { request }, data =>
        data.updateRole?.id === id && data.updateRole.name === name);
      if (!updated) return this.refreshConflict(form);
    } else if (permissionsChanged && permissionRevision) {
      if (!await this.mutation.run(authorize, {
        request: { authorizeTargetType: AuthorizeTargetType.Role, target: id, allowedPermissions: permissions, permissionRevision },
      }, data => data.authorize === true)) return this.refreshConflict(form);
    }
    if (form === this.entityForm && this.entity) {
      if (id) this.rememberSaved({ ...this.entity, name, permissions: permissions ?? this.entity.permissions });
      this.title.set(this.entity.name);
    }
    this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
    return true;
  };
}
