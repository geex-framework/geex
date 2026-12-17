import { Component, signal, TemplateRef, ViewChild } from "@angular/core";
import { firstValueFrom } from "rxjs";
import { EditPageLayoutComponent, GeexEditDraft, RoutedComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { AppPermission, AuthorizeTargetType, type CreateRoleRequest, type UpdateRoleRequest } from "@/gql";
import {
  authorize, createRole, roleById, rolePermissionPreview, updateRole,
  type RoleDetail, type rolePermissionPreviewResult,
} from "../../graphql/role.operations.gql";

type PermissionPreview = rolePermissionPreviewResult["rolePermissionPreview"] & { roleName: string; changed: boolean };


export type RoleEditComponentParams = {
  id: string;
  roleName: string;
};

@Component({
  selector: "app-role-edit",
  templateUrl: "./edit.page.html",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent],
})
export class RoleEditComponent extends RoutedComponent<RoleEditComponentParams> {
  readonly draft = new GeexEditDraft<{ name: string; permissions: string[] }>();
  @ViewChild("permissionPreview") private permissionPreview!: TemplateRef<unknown>;
  readonly preview = signal<PermissionPreview | undefined>(undefined);
  allowedPermissions: string[];
  originalAllowedPermissions: string[];
  entity?: Hint<RoleDetail>;
  routeParamsMappings: RouteParamsMappings<RoleEditComponentParams> = {
    id: { position: "pathParams", default: null },
    roleName: { position: "queryParams", default: "" },
  };

  override async onRouted(params: RoleEditComponentParams) {
    this.title.set(params.id ? this.I18N.Identity.role.editTitle : this.I18N.Identity.role.createTitle);
    if (params.id) {
      let res = await this.apollo
        .query({
          query: roleById,
          variables: {
            id: params.id,
          },
          fetchPolicy: "no-cache",
        })
        .firstValuePromise();
      if (params !== this.params()) return;
      const entity = res.data.roles.items[0];
      if (!entity) return this.close();
      this.title.set(entity.name);
      this.paramsForm.controls.roleName.setValue(entity.name, { emitEvent: false });
      this.originalAllowedPermissions = [...entity.permissions];
      this.allowedPermissions = [...entity.permissions];
      this.entity = entity;
    } else {
      this.originalAllowedPermissions = [];
      this.allowedPermissions = [];
      this.entity = undefined;
    }
    this.draft.bind(() => ({
      name: this.paramsForm.value.roleName ?? "", permissions: [...this.allowedPermissions].sort(),
    }));
  }

  async close(): Promise<void> {
    await this.tabs.closeCurrent({ source: this.route, fallbackUrl: "/identity/role" });
  }

  private async confirmPermissions(roleId: string | null, roleName: string, permissions: string[]): Promise<boolean> {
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
      changed: ![...change.before].sort().sequenceEqual([...this.originalAllowedPermissions].sort()),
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


  async submit(): Promise<void> {
    if (this.entity?.isStatic || !this.paramsForm.value.roleName?.trim()) return;
    await this.draft.save(async ({ name, permissions }, original) => {
      let id = this.paramsForm.value.id;
      const roleChanged = !id || name !== original.name;
      if (roleChanged && !this.can(id ? AppPermission.identity_mutation_editRole : AppPermission.identity_mutation_createRole)) return false;
      const permissionsChanged = !permissions.sequenceEqual([...this.originalAllowedPermissions].sort());
      if (permissionsChanged && (!this.can(AppPermission.authorization_mutation_authorize) || !await this.confirmPermissions(id || null, name, permissions))) return false;
      let savedName = name;
      if (!id) {
        const request: CreateRoleRequest = { roleName: name, roleCode: name };
        const result = await this.mutation.run(createRole, { request }, data => !!data.createRole?.id);
        if (!result) return false;
        id = result.createRole.id;
        savedName = result.createRole.name;
        this.paramsForm.controls.id.setValue(id, { emitEvent: false });
      } else if (roleChanged) {
        const request: UpdateRoleRequest = { id, name };
        const updated = await this.mutation.run(updateRole, { request }, data =>
          data.updateRole?.id === id && data.updateRole.name === name);
        if (!updated) return false;
        savedName = updated.updateRole.name;
      }
      this.title.set(savedName);
      if (permissionsChanged) {
        if (!await this.mutation.run(authorize, {
          request: { authorizeTargetType: AuthorizeTargetType.Role, target: id, allowedPermissions: permissions as AppPermission[] },
        }, data => data.authorize === true)) {
          return roleChanged ? { saved: { ...original, name: savedName } } : false;
        }
        this.originalAllowedPermissions = permissions;
      }
      this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
      return true;
    }, "/identity/role");
  }
}
