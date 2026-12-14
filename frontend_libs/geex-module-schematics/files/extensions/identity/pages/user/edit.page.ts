import { EditPageLayoutComponent, changedFields } from "@geexcode/geex-angular";
import { Component, inject, Injector, Signal, signal, ViewChild } from "@angular/core";

import { SFComponent, SFSchema, SFSelectWidgetSchema, SFUISchema } from "@delon/form";
import { _HttpClient, ModalHelper } from "@delon/theme";
import { RoutedComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { CreateUserRequest, EditUserRequest, ResetUserPasswordRequest } from "@/gql";
import { OrgTypeEnum } from "@/gql";
import { userById, createUser, editUser, resetUserPassword } from "../../graphql/user.operations.gql";
import { GeexUploadWidgetSchema } from "@/modules/blob-storage/widgets/upload";
import { OrgTreeSelectWidgetSchema } from "@/modules/identity/widgets/org-tree";
import SparkMD5 from "spark-md5";

type UserForm = Omit<Partial<CreateUserRequest>, "avatarFileId"> & { avatarFileId?: string | string[] | null };

function editableUserFields(value: UserForm) {
  const avatar = Array.isArray(value.avatarFileId) ? value.avatarFileId[0] : value.avatarFileId;
  return {
    avatarFileId: value.avatarFileId === undefined ? undefined : avatar || null,
    email: value.email === undefined ? undefined : value.email || null,
    phoneNumber: value.phoneNumber === undefined ? undefined : value.phoneNumber || null,
    isEnable: value.isEnable,
    orgCodes: value.orgCodes?.slice(),
    roleIds: value.roleIds?.slice(),
  };
}

@Component({
  selector: "app-user-edit",
  templateUrl: "./edit.page.html",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent],
})
export class UserEditPage extends RoutedComponent<{ id?: string }> {
  private original?: ReturnType<typeof editableUserFields>;
  private mh = inject(ModalHelper);
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = {
    id: { position: "pathParams" },
  };
  override async onRouted(params: { id?: string }): Promise<any> {
    this.id.set(params.id);
    const id = this.id();
    this.title.set(id ? this.I18N.Identity.user.editTitle : this.I18N.Identity.user.createUser);
    this.original = undefined;
    this.createOrEditRequest.set(undefined);
    this.schema.properties!.username.readOnly = !!id;
    this.schema.required = id ? ["username"] : ["password", "roleIds", "username"];
    if (id) {
      this.resetUserPasswordRequest.userId = id;
      const res = await this.apollo
        .query({
          query: userById,
          variables: {
            id: id,
          },
        })
        .firstValuePromise();
      const entity = res.data?.users?.items?.[0];
      if (!entity) return;
      this.original = editableUserFields(entity);
      this.createOrEditRequest.set({
        id: entity.id,
        isEnable: entity.isEnable,
        email: entity.email,
        avatarFileId: entity.avatarFileId,
        phoneNumber: entity.phoneNumber,
        roleIds: entity.roleIds,
        orgCodes: entity.orgCodes,
        username: entity.username,
      } as Partial<EditUserRequest>);
    } else {
      this.createOrEditRequest.set({
        email: undefined,
        orgCodes: [],
        phoneNumber: undefined,
        roleIds: [],
        avatarFileId: undefined,
        isEnable: true,
        username: undefined,
      });
    }
  }
  id = signal<string>(undefined);
  resetUserPasswordRequest = {
    userId: undefined,
    password: undefined,
  };
  isChecked = signal(false);
  isVisible = signal(false);
  createOrEditRequest = signal<UserForm | undefined>(undefined);
  schema: SFSchema = this.buildSchema();
  ui: SFUISchema = {
    "*": {
      spanLabelFixed: 100,
      grid: { span: 12 },
      class: "text-left",
    },
  };

  private buildSchema(): SFSchema {
    const t = this.I18N.Identity.user;
    return {
      properties: {
        username: {
          type: "string",
          title: t.schemaUsername,
          readOnly: this.isChecked,
          ui: {
            placeholder: t.schemaUsernamePlaceholder,
          },
        },
        password: {
          type: "string",
          title: t.schemaPassword,
          ui: {
            type: "password",
            placeholder: t.schemaPasswordPlaceholder,
            visibleIf: {
              password: () => this.id() == undefined,
            },
          },
        },
        phoneNumber: { type: "string", title: t.schemaPhone, format: "mobile", ui: { placeholder: t.schemaPhonePlaceholder } },
        email: { type: "string", title: t.schemaEmail, format: "email", ui: { placeholder: t.schemaEmailPlaceholder } },
        isEnable: { type: "boolean", title: t.schemaIsEnable },
        orgCodes: {
          type: "string",
          title: t.schemaOrgCodes,
          ui: {
            widget: "org-tree-select",
            multiple: true,
            checkable: true,
            orgType: [OrgTypeEnum.Default],
            filter: x => true,
          } as OrgTreeSelectWidgetSchema,
        },
        avatarFileId: {
          type: "string",
          title: t.schemaAvatar,
          ui: {
            widget: "geex-upload",
            valueEmitType: "id",
            limitFileCount: 1,
            listType: "picture-card",
          } as GeexUploadWidgetSchema,
        } as SFSchema,
        roleIds: {
          type: "number",
          title: t.schemaRoles,
          ui: {
            widget: "role-transfer",
          } as SFSelectWidgetSchema,
        },
      } as unknown as { [key in keyof EditUserRequest]: SFSchema },
      required: ["password", "roleIds", "username"],
    };
  }

  close(): void {
    if (this.paramsForm.dirty) {
      this.nzModalSrv.confirm({
        nzTitle: this.I18N.Identity.common.unsavedLeaveConfirm,
        nzOnOk: () => {
          this.location.back();
        },
      });
    } else {
      this.location.back();
    }
  }

  async submit(value: UserForm): Promise<void> {
    const id = this.id();
    const fields = editableUserFields(value);
    if (id) {
      if (!this.original) return;
      const request: EditUserRequest = { id, ...changedFields(this.original, fields) };
      if (!(await this.mutation.run(editUser, { request }, data => data.editUser?.id === id))) return;
      this.msgSrv.success(this.I18N.Identity.user.updateSuccess);
    } else {
      const request: CreateUserRequest = { ...fields, username: value.username!, password: value.password };
      if (!(await this.mutation.run(createUser, { request }, data => !!data.createUser?.id))) return;
      this.msgSrv.success(this.I18N.Identity.user.createSuccess);
    }
    await this.router.navigate(["/identity/user"], { replaceUrl: true, forceReload: true });
  }

  showModal() {
    this.isVisible.set(true);
  }

  async handleOk() {
    const { userId, password } = this.resetUserPasswordRequest;
    if (!userId || !password) return;
    const request: ResetUserPasswordRequest = { userId, password: SparkMD5.hash(password) };
    if (!(await this.mutation.run(resetUserPassword, { request }, data => data.resetUserPassword?.id === userId))) return;
    this.resetUserPasswordRequest.password = undefined;
    this.isVisible.set(false);
    this.msgSrv.success(this.I18N.Identity.user.resetSuccess);
  }

  handleCancel(): void {
    this.isVisible.set(false);
  }
}
