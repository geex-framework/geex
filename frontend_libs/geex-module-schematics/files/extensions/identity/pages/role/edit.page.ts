import { Component, signal, TemplateRef, ViewChild } from "@angular/core";
import { FormControl, Validators } from "@angular/forms";
import { firstValueFrom } from "rxjs";
import { EditLoadErrorComponent, EditPageLayoutComponent, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { AppPermission, AuthorizeTargetType, type CreateRoleRequest, type UpdateRoleRequest } from "@/gql";
import {
  authorize, createRole, roleAssignablePermissions, roleById, rolePermissionPreview, updateRole,
  type RoleDetail, type rolePermissionPreviewResult,
} from "../../graphql/role.operations.gql";

type PermissionPreview = rolePermissionPreviewResult["rolePermissionPreview"] & { roleName: string; changed: boolean };
type RoleFields = { name: string; code: string; permissions: string[] };

export type RoleEditComponentParams = {
  id: string;
};

@Component({
  selector: "app-role-edit",
  templateUrl: "./edit.page.html",
  standalone: true,
  imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent],
})
export class RoleEditComponent extends RoutedEditComponent<RoleEditComponentParams, RoleDetail, RoleFields> {
  @ViewChild("permissionPreview") private permissionPreview!: TemplateRef<unknown>;
  readonly availablePermissions = signal<string[] | undefined>(undefined);
  readonly loadFailed = signal(false);
  private stale = false;
  readonly preview = signal<PermissionPreview | undefined>(undefined);
  routeParamsMappings: RouteParamsMappings<RoleEditComponentParams> = {
    id: { position: "pathParams", default: null },
  };

  override async onRouted(params: RoleEditComponentParams) {
    this.title.set(params.id ? this.I18N.Identity.role.editTitle : this.I18N.Identity.role.createTitle);
    this.stale = false;
    await this.readRole(params);
  }

  private async readRole(params: RoleEditComponentParams) {
    let entity: RoleDetail | undefined;
    if (params.id) {
      const res = await this.apollo
        .query({
          query: roleById,
          variables: {
            id: params.id,
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        })
        .firstValuePromise();
      if (params !== this.params()) return;
      if (res.error) throw res.error;
      const items = res.data?.roles?.items;
      if (!Array.isArray(items)) throw new Error("Missing roles.items");
      if (!items.length) return this.close();
      entity = items[0];
      if (entity?.id !== params.id) throw new Error("Unexpected role detail");
    }
    let available: string[] | undefined;
    const canGrant = this.can(AppPermission.authorization_mutation_authorize);
    if (canGrant) {
      try {
        available = await this.readPermissions(params);
      } catch (error) {
        if (this.stale) throw error;
      }
      if (params !== this.params()) return;
    }
    if (entity) this.title.set(entity.name);
    this.entity = entity;
    this.availablePermissions.set(available);
    this.loadFailed.set(canGrant && !available);
    this.stale = false;
    this.bindForm(this.fb.build({
      name: new FormControl(this.entity?.name ?? "", {
        nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)],
      }),
      code: new FormControl(this.entity?.code ?? "", { nonNullable: true }),
      permissions: new FormControl({
        value: [...(this.entity?.permissions ?? [])].sort(),
        disabled: !canGrant,
      }, { nonNullable: true }),
    }));
  }

  private async readPermissions(params: RoleEditComponentParams): Promise<string[]> {
    const result = await firstValueFrom(this.apollo.query({
      query: roleAssignablePermissions, variables: { roleId: params.id || null }, fetchPolicy: "no-cache", errorPolicy: "none",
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

  private async confirmPermissions(roleId: string | null, roleName: string, permissions: string[], original: string[]): Promise<boolean> {
    let change: rolePermissionPreviewResult["rolePermissionPreview"];
    try {
      const { data, error } = await firstValueFrom(this.apollo.query({
        query: rolePermissionPreview,
        variables: { roleId, allowedPermissions: permissions as AppPermission[] },
        fetchPolicy: "no-cache", errorPolicy: "none",
      }));
      if (error || !data?.rolePermissionPreview) throw error ?? new Error("Missing preview");
      change = data.rolePermissionPreview;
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
    return await firstValueFrom(dialog.afterClose) === true;
  }

  private async refreshConflict(form: GeexTypedFormGroup<RoleFields>): Promise<false> {
    if (form !== this.entityForm || !(this.stale || this.mutation.conflicted)) return false;
    this.stale = true;
    if (!await this.mutation.confirmRefresh() || form !== this.entityForm) return false;
    try {
      await this.readRole(this.params());
    } catch {
      this.msgSrv.error(this.I18N.Geex.editLoadFailed);
    }
    return false;
  }

  readonly save = async (form: GeexTypedFormGroup<RoleFields>): Promise<boolean> => {
    if (this.stale) return this.refreshConflict(form);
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
    if (permissionsChanged) {
      if (!this.can(AppPermission.authorization_mutation_authorize)) return false;
      const original = [...(this.entity?.permissions ?? [])].sort();
      if (!await this.confirmPermissions(id || null, name, permissions, original) || form !== this.entityForm) return false;
    }
    const grants = permissionsChanged ? { allowedPermissions: permissions } : {};
    if (!id) {
      const request: CreateRoleRequest = { roleName: name, roleCode: form.value.code?.trim() || name, ...grants };
      const result = await this.mutation.run(createRole, { request }, data => !!data.createRole?.id);
      if (!result) return false;
      if (form === this.entityForm) {
        this.entity = result.createRole;
        form.controls.code.setValue(result.createRole.code, { emitEvent: false });
      }
    } else if (roleChanged) {
      const request: UpdateRoleRequest = { id, name, ...grants };
      const updated = await this.mutation.run(updateRole, { request }, data =>
        data.updateRole?.id === id && data.updateRole.name === name);
      if (!updated) return this.refreshConflict(form);
    } else if (permissionsChanged) {
      if (!await this.mutation.run(authorize, {
        request: { authorizeTargetType: AuthorizeTargetType.Role, target: id, allowedPermissions: permissions },
      }, data => data.authorize === true)) return this.refreshConflict(form);
    }
    if (form === this.entityForm && this.entity) {
      if (id) this.entity = { ...this.entity, name, permissions: permissions ?? this.entity.permissions };
      this.title.set(this.entity.name);
    }
    this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
    return true;
  };
}
