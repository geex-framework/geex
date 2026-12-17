import { GeexEditDraft } from "@geexcode/geex-angular";
import { Component } from "@angular/core";

import { EditPageLayoutComponent, RoutedComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";

import { AppPermission, AuthorizeTargetType } from "@/gql";
import type { CreateRoleRequest } from "@/gql";
import { roleById, createRole, updateRole } from "../../graphql/role.operations.gql";
import type { RoleDetail } from "../../graphql/role.operations.gql";
import { authorize } from "../../graphql/role.operations.gql";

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
  allowedPermissions: string[];
  originalAllowedPermissions: string[];
  private savedName = "";
  id?: string;
  entity?: Hint<RoleDetail>;
  routeParamsMappings: RouteParamsMappings<RoleEditComponentParams> = {
    id: { position: "pathParams", default: null },
    roleName: { position: "queryParams", default: null },
  };

  override async onRouted(params: RoleEditComponentParams) {
    this.title.set(params.id ? this.I18N.Identity.role.editTitle : this.I18N.Identity.role.createTitle);
    this.id = params.id;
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
      this.savedName = entity.name;
      this.paramsForm.controls.roleName.setValue(entity.name, { emitEvent: false });
      this.originalAllowedPermissions = [...entity.permissions];
      this.allowedPermissions = [...entity.permissions];
      this.entity = entity;
    } else {
      this.savedName = "";
      this.originalAllowedPermissions = [];
      this.allowedPermissions = [];
      this.entity = undefined;
    }
    this.draft.bind(() => ({ name: this.paramsForm.value.roleName ?? "", permissions: [...this.allowedPermissions].sort() }));
  }

  async close(): Promise<void> {
    await this.tabs.closeCurrent({ fallbackUrl: "/identity/role" });
  }

  async submit(): Promise<void> {
    if (this.entity?.isStatic || !this.paramsForm.value.roleName?.trim()) return;
    await this.draft.save(async ({ name, permissions }) => {
      let id = this.paramsForm.value.id;
      if (!id) {
        const request: CreateRoleRequest = { roleName: name, roleCode: name };
        const result = await this.mutation.run(createRole, { request }, data => !!data.createRole?.id);
        if (!result) return false;
        id = result.createRole.id;
        this.savedName = result.createRole.name;
        this.paramsForm.controls.id.setValue(id, { emitEvent: false });
      } else if (name !== this.savedName) {
        const updated = await this.mutation.run(updateRole, { request: { id, name } },
          data => data.updateRole?.id === id && data.updateRole.name === name);
        if (!updated) return false;
        this.savedName = updated.updateRole.name;
      }
      if (!permissions.sequenceEqual([...this.originalAllowedPermissions].sort())) {
        if (!await this.mutation.run(authorize, {
          request: { authorizeTargetType: AuthorizeTargetType.Role, target: id, allowedPermissions: permissions as AppPermission[] },
        }, data => data.authorize === true)) return false;
        this.originalAllowedPermissions = permissions;
      }
      this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
      return true;
    }, "/identity/role");
  }
}
