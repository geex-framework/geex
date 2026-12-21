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
  readonly preview = signal<PermissionPreview | undefined>(undefined);
  routeParamsMappings: RouteParamsMappings<RoleEditComponentParams> = {
    id: { position: "pathParams", default: null },
  };

  override async onRouted(params: RoleEditComponentParams) {
    this.title.set(params.id ? this.I18N.Identity.role.editTitle : this.I18N.Identity.role.createTitle);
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
      const entity = items[0];
      if (entity?.id !== params.id) throw new Error("Unexpected role detail");
      this.title.set(entity.name);
      this.entity = entity;
    } else {
      this.entity = undefined;
    }
    this.availablePermissions.set(undefined);
    this.loadFailed.set(false);
    if (this.can(AppPermission.authorization_mutation_authorize)) {
      await this.loadPermissions(params);
      if (params !== this.params()) return;
    }
    this.bindForm(this.fb.build({
      name: new FormControl(this.entity?.name ?? "", {
        nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)],
      }),
      code: new FormControl(this.entity?.code ?? "", { nonNullable: true }),
      permissions: new FormControl({
        value: [...(this.entity?.permissions ?? [])].sort(),
        disabled: !this.can(AppPermission.authorization_mutation_authorize),
      }, { nonNullable: true }),
    }));
  }

  async loadPermissions(params: RoleEditComponentParams): Promise<void> {
    this.loadFailed.set(false);
    try {
      const { data } = await firstValueFrom(this.apollo.query({
        query: roleAssignablePermissions, variables: { roleId: params.id || null }, fetchPolicy: "no-cache",
      }));
      if (params === this.params()) this.availablePermissions.set(data.roleAssignablePermissions);
    } catch {
      if (params === this.params()) this.loadFailed.set(true);
    }
  }

  private async confirmPermissions(roleId: string | null, roleName: string, permissions: string[], original: string[]): Promise<boolean> {
    let change: rolePermissionPreviewResult["rolePermissionPreview"];
    try {
      const { data } = await firstValueFrom(this.apollo.query({
        query: rolePermissionPreview,
        variables: { roleId, allowedPermissions: permissions as AppPermission[] },
        fetchPolicy: "no-cache",
      }));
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

  readonly save = async (form: GeexTypedFormGroup<RoleFields>): Promise<boolean> => {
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
      if (form === this.entityForm) this.entity = result.createRole;
    } else if (roleChanged) {
      const request: UpdateRoleRequest = { id, name, ...grants };
      const updated = await this.mutation.run(updateRole, { request }, data =>
        data.updateRole?.id === id && data.updateRole.name === name);
      if (!updated) return false;
    } else if (permissionsChanged) {
      if (!await this.mutation.run(authorize, {
        request: { authorizeTargetType: AuthorizeTargetType.Role, target: id, allowedPermissions: permissions },
      }, data => data.authorize === true)) return false;
    }
    if (form === this.entityForm && this.entity) {
      if (id) this.entity = { ...this.entity, name, permissions: permissions ?? this.entity.permissions };
      this.title.set(this.entity.name);
    }
    this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
    return true;
  };
}
