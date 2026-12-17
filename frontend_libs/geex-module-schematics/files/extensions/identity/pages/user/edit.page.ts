import { EditPageLayoutComponent, changedFields } from "@geexcode/geex-angular";
import { afterNextRender, Component, inject, Injector, signal, ViewChild } from "@angular/core";

import { SFComponent, SFSchema, SFUISchema } from "@delon/form";
import { RoutedComponent, RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { CreateUserRequest, EditUserRequest, ResetUserPasswordRequest } from "@/gql";
import { OrgTypeEnum } from "@/gql";
import { userById, createUser, editUser, resetUserPassword, userHandoverItems, type userHandoverItemsResult } from "../../graphql/user.operations.gql";
import { GeexUploadWidgetSchema } from "@/modules/blob-storage/widgets/upload";
import { OrgTreeSelectWidgetSchema } from "@/modules/identity/widgets/org-tree";
import type { RoleTransferWidgetSchema } from "@/modules/identity/widgets/role-transfer.widget";
import { geex, passwordDigest, GeexEditDraft } from "@geexcode/geex-angular";

type UserForm = Omit<Partial<CreateUserRequest>, "avatarFileId"> & { avatarFileId?: string | string[] | null };

function editableUserFields(value: UserForm) {
  const avatar = Array.isArray(value.avatarFileId) ? value.avatarFileId[0] : value.avatarFileId;
  return {
    avatarFileId: value.avatarFileId === undefined ? undefined : avatar || null,
    email: value.email === undefined ? undefined : value.email || null,
    phoneNumber: value.phoneNumber === undefined ? undefined : value.phoneNumber || null,
    isEnable: value.isEnable,
    deactivationDate: value.isEnable && value.deactivationDate ? value.deactivationDate : null,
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
  private readonly formInjector = inject(Injector);
  readonly draft = new GeexEditDraft<UserForm>();
  readonly handover = signal<userHandoverItemsResult["userHandoverItems"] | null | undefined>(undefined);
  @ViewChild("sf") private sf?: SFComponent;
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = {
    id: { position: "pathParams" },
  };
  private tenantCode?: string | null;
  private readonly sameTenant = (item: { tenantCode?: string | null }) =>
    (item.tenantCode ?? "") === (this.tenantCode ?? "");

  override async onRouted(params: { id?: string }): Promise<any> {
    this.id.set(params.id);
    this.tenantCode = geex.multiTenant?.current()?.code;
    const id = this.id();
    this.title.set(id ? this.I18N.Identity.user.editTitle : this.I18N.Identity.user.createUser);
    this.createOrEditRequest.set(undefined);
    this.handover.set(undefined);
    this.schema.properties!.username.readOnly = !!id;
    this.schema.required = id ? ["username"] : ["password", "roleIds", "username"];
    if (id) {
      this.resetUserPasswordRequest.userId = id;
      const res = await this.apollo
        .query({
          query: userById, fetchPolicy: "no-cache",
          variables: {
            id: id,
          },
        })
        .firstValuePromise();
      const entity = res.data?.users?.items?.[0];
      if (params !== this.params()) return;
      if (!entity) return this.close();
      this.tenantCode = entity.tenantCode;
      this.title.set(entity.username);
      void this.checkHandover(entity.id);
      this.createOrEditRequest.set({
        id: entity.id,
        isEnable: entity.isEnable,
        deactivationDate: entity.deactivationDate,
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
    // SF normalizes empty controls while rendering the schema. Compare like-for-like snapshots.
    afterNextRender(() => {
      if (params !== this.params() || !this.sf) return;
      const sf = this.sf;
      this.draft.bind(() => {
        const value: UserForm = sf.value;
        return { ...editableUserFields(value), username: value.username, password: value.password };
      });
    }, { injector: this.formInjector });
  }
  id = signal<string>(undefined);
  resetUserPasswordRequest = {
    userId: undefined,
    password: undefined,
  };
  isVisible = signal(false);
  createOrEditRequest = signal<UserForm | undefined>(undefined);
  schema: SFSchema = this.buildSchema();
  ui: SFUISchema = {
    "*": {
      spanLabelFixed: 100,
      grid: { xs: 24, md: 12 },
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
        deactivationDate: {
          type: "string",
          // SF emits an empty string when the date picker is cleared. The root schema validates it before submit.
          anyOf: [{ const: "" }, { format: "date" }],
          title: t.deactivationDate,
          description: t.deactivationHelp,
          ui: { widget: "date", format: "yyyy-MM-dd", visibleIf: { isEnable: [true] }, allowClear: true },
        },
        orgCodes: {
          type: "string",
          title: t.schemaOrgCodes,
          ui: {
            widget: "org-tree-select",
            multiple: true,
            checkable: true,
            orgType: [OrgTypeEnum.Default],
            filter: this.sameTenant,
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
            filter: this.sameTenant,
          } as RoleTransferWidgetSchema,
        },
      } as unknown as { [key in keyof EditUserRequest]: SFSchema },
      required: ["password", "roleIds", "username"],
    };
  }

  private async checkHandover(userId: string) {
    try {
      const { data } = await this.apollo.query({
        query: userHandoverItems, variables: { userId }, fetchPolicy: "no-cache",
      }).firstValuePromise();
      if (this.id() === userId) this.handover.set(data.userHandoverItems);
    } catch {
      if (this.id() === userId) this.handover.set(null);
    }
  }

  async close(): Promise<void> {
    await this.tabs.closeCurrent({ fallbackUrl: "/identity/user" });
  }

  async submit(): Promise<void> {
    if (!this.sf?.valid || this.mutation.pending()) return;
    await this.draft.save(async (value, original) => {
      const id = this.id();
      const fields = editableUserFields(value);
      if (id) {
        const request: EditUserRequest = { id, ...changedFields(editableUserFields(original), fields) };
        if (!await this.mutation.run(editUser, { request }, data => data.editUser?.id === id)) return false;
        this.msgSrv.success(this.I18N.Identity.user.updateSuccess);
      } else {
        if (!value.username || !value.password) return false;
        const request: CreateUserRequest = { ...fields, username: value.username, password: passwordDigest(value.password) };
        const result = await this.mutation.run(createUser, { request }, data => !!data.createUser?.id);
        if (!result) return false;
        this.id.set(result.createUser.id);
        this.resetUserPasswordRequest.userId = result.createUser.id;
        this.msgSrv.success(this.I18N.Identity.user.createSuccess);
      }
      return true;
    }, "/identity/user");
  }

  showModal() {
    this.isVisible.set(true);
  }

  async handleOk() {
    const { userId, password } = this.resetUserPasswordRequest;
    if (!userId || !password) return;
    const request: ResetUserPasswordRequest = { userId, password: passwordDigest(password) };
    if (!(await this.mutation.run(resetUserPassword, { request }, data => data.resetUserPassword?.id === userId))) return;
    this.resetUserPasswordRequest.password = undefined;
    this.isVisible.set(false);
    this.msgSrv.success(this.I18N.Identity.user.resetSuccess);
  }

  handleCancel(): void {
    this.resetUserPasswordRequest.password = undefined;
    this.isVisible.set(false);
  }
}
