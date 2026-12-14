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
      let entity = res.data.roles.items[0];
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
  }

  async close() {
    if (this.allowedPermissions.sequenceEqual(this.originalAllowedPermissions) && (this.paramsForm.value.roleName ?? "") === this.savedName) {
      this.location.back();
    } else {
      this.nzModalSrv.confirm({
        nzTitle: this.I18N.Identity.common.unsavedLeaveConfirm,
        nzOnOk: () => {
          this.location.back();
        },
      });
    }
  }

  async submit(): Promise<void> {
    const name = this.paramsForm.value.roleName;
    if (!this.paramsForm.value.id) {
      const newRole = await this.mutation.run(
        createRole,
        {
          request: {
            roleName: this.paramsForm.value.roleName,
            roleCode: this.paramsForm.value.roleName,
          } as CreateRoleRequest,
        },
        data => !!data.createRole?.id,
      );
      if (!newRole) return;
      this.savedName = newRole.createRole.name;
      this.paramsForm.controls.id.setValue(newRole.createRole.id, { emitEvent: false });
    } else if (name !== this.savedName) {
      const id = this.paramsForm.value.id;
      const updated = await this.mutation.run(
        updateRole,
        { request: { id, name } },
        data => data.updateRole?.id === id && data.updateRole.name === name,
      );
      if (!updated) return;
      this.savedName = updated.updateRole.name;
    }

    if (!this.allowedPermissions.sequenceEqual(this.originalAllowedPermissions) && !(await this.mutation.run(
      authorize,
      {
        request: {
          authorizeTargetType: AuthorizeTargetType.Role,
          target: this.paramsForm.value.id,
          allowedPermissions: this.allowedPermissions as AppPermission[],
        },
      },
      data => data.authorize === true,
    ))) return;
    this.originalAllowedPermissions = [...this.allowedPermissions];
    this.msgSrv.success(this.I18N.Identity.role.updateSuccess);
    await this.router.navigate(["/identity/role"], { relativeTo: this.route, replaceUrl: true, forceReload: true });
  }
}


