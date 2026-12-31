import { afterNextRender, Component, computed, inject, Injector, signal, ViewChild } from "@angular/core";
import { FormControl } from "@angular/forms";
import { type FormProperty, SFComponent, SFSchema, SFUISchema } from "@delon/form";
import {
  EditLoadErrorComponent, EditPageLayoutComponent, GeexFieldTextDirective, type GeexFieldText, geex, type GeexTypedFormGroup, passwordDigest, RoutedEditComponent, type RouteParamsMappings,
} from "@geexcode/geex-angular";

import { SharedModule } from "@/shared/shared.module";
import { ResetUserPasswordModalComponent } from "../../components/modals/reset-user-password-modal.component";
import type { Org } from "@geexcode/geex-extensions-identity";
import { AppPermission, type CreateUserRequest, type EditUserRequest, OrgTypeEnum } from "@/gql";
import { userById, createUser, editUser, userHandoverItems, type UserDetail, type userHandoverItemsResult } from "../../graphql/user.operations.gql";
import { GeexUploadWidgetSchema } from "@/modules/blob-storage/widgets/upload";
import { OrgTreeSelectWidgetSchema } from "@/modules/identity/widgets/org-tree";
import type { RoleTransferWidgetSchema } from "@/modules/identity/widgets/role-transfer.widget";

type UserForm = Omit<Partial<CreateUserRequest>, "avatarFileId" | "organizations"> & {
  avatarFileId?: string | string[] | null;
  orgCodes?: string[];
};

type UserFields = { fields: ReturnType<typeof editableUserFields> };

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

// An empty string is allowed. All failing branches describe the same format error.
function optionalFormatErrors(message: () => string) {
  return { const: message, format: message, anyOf: message };
}

@Component({
  selector: "app-user-edit",
  templateUrl: "./edit.page.html",
  standalone: true,
  imports: [SharedModule, GeexFieldTextDirective, EditLoadErrorComponent, EditPageLayoutComponent],
})
export class UserEditPage extends RoutedEditComponent<{ id?: string }, UserDetail, UserFields> {
  protected override readonly listPermission = AppPermission.identity_query_users;
  private readonly formInjector = inject(Injector);
  readonly handover = signal<userHandoverItemsResult["userHandoverItems"] | null | undefined>(undefined);
  @ViewChild("sf") private sf?: SFComponent;
  override routeParamsMappings: RouteParamsMappings<{ id?: string }> = {
    id: { position: "pathParams" },
  };
  private tenantCode?: string | null;
  private organizationOptions: Org[] = [];
  private readonly sameTenant = (item: { tenantCode?: string | null }) =>
    (item.tenantCode ?? "") === (this.tenantCode ?? "");

  override async onRouted(params: { id?: string }): Promise<any> {
    this.id.set(params.id);
    this.schema.properties!.orgCodes.readOnly = !this.can(AppPermission.identity_mutation_assignOrgs);
    this.schema.properties!.roleIds.readOnly = !this.can(AppPermission.identity_mutation_assignRoles);
    this.tenantCode = geex.multiTenant?.current()?.code;
    const id = this.id();
    this.title.set(id ? this.I18N.Identity.user.editTitle : this.I18N.Identity.user.createUser);
    this.entityForm = undefined;
    this.createOrEditRequest.set(undefined);
    this.handover.set(undefined);
    const state = await this.readForm(params);
    if (state && params === this.params()) this.applyForm(params, state);
  }

  private async readDetail(id: string) {
    const res = await this.apollo.query({
      query: userById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    if (res.error) throw res.error;
    const items = res.data?.users?.items;
    if (!Array.isArray(items)) throw new Error("Missing users.items");
    if (!items.length) return;
    const entity = items[0];
    if (entity?.id !== id || typeof entity.revision !== "string" ||
        (!entity.revision && this.entity?.id === id && this.entity.revision)) throw new Error("Unexpected user ID or revision");
    return entity;
  }

  private async readForm(params: { id?: string }, editing = false, initial?: { entity?: UserDetail }) {
    const id = this.id();
    if (!id) return { entity: undefined };
    const entity = initial ? initial.entity : await this.readDetail(id);
    if (params !== this.params() || id !== this.id()) return;
    if (!entity) {
      if (editing) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
      else await this.close();
      return;
    }
    const assignmentsChanged = () => entity.orgs?.some(selected =>
      !geex.identity.orgs().some(org => org.id === selected.id && org.code === selected.code));
    if (assignmentsChanged()) {
      await geex.identity.init(true);
      if (params !== this.params() || id !== this.id()) return;
      if (assignmentsChanged()) throw new Error("User organizations changed while loading");
    }
    return { entity };
  }

  private applyForm(params: { id?: string }, { entity }: { entity?: UserDetail }) {
    this.avatarState.set(undefined);
    this.entity = entity;
    if (entity) {
      this.tenantCode = entity.tenantCode;
      this.showUser(entity.id, entity.username, {
        isEnable: entity.isEnable,
        deactivationDate: entity.deactivationDate,
        email: entity.email,
        avatarFileId: entity.avatarFileId,
        phoneNumber: entity.phoneNumber,
        roleIds: entity.roleIds,
        orgCodes: entity.orgCodes,
      });
    } else {
      this.schema.properties!.username.readOnly = false;
      this.schema.required = ["password", "username"];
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
    // Keep the identity of the options shown to this editor even if another tab refreshes the tree.
    this.organizationOptions = geex.identity.orgs().filter(this.sameTenant).map(org => ({ ...org }));
    const form = this.fb.build({
      fields: new FormControl(editableUserFields(this.createOrEditRequest()!), { nonNullable: true }),
    });
    this.entityForm = form;
    // SF normalizes empty widgets while rendering. Only baseline the editable projection.
    afterNextRender(() => {
      if (params !== this.params() || form !== this.entityForm || !this.sf) return;
      form.controls.fields.setValue(editableUserFields(this.sf.value));
      this.bindForm(form);
    }, { injector: this.formInjector });
  }

  protected readonly avatarState = signal<"uploading" | "error" | undefined>(undefined);
  protected readonly avatarHint = computed(() => {
    const state = this.avatarState();
    if (state === "error") return this.I18N.Identity.user.avatarFailed;
    return state === "uploading" ? this.I18N.Identity.user.avatarUploading : undefined;
  });

  protected userChanged(): void {
    // Username and password also count as input, but passwords never enter a form snapshot.
    if (!this.sf || !this.entityForm) return;
    this.entityForm.controls.fields.setValue(editableUserFields(this.sf.value));
    this.entityForm.controls.fields.markAsDirty();
  }

  id = signal<string>(undefined);
  createOrEditRequest = signal<UserForm | undefined>(undefined);
  readonly fieldText = computed(() => {
    const t = this.I18N.Identity.user;
    return {
      username: { title: t.schemaUsername, placeholder: t.schemaUsernamePlaceholder },
      password: { title: t.schemaPassword, placeholder: t.schemaPasswordPlaceholder },
      phoneNumber: { title: t.schemaPhone, placeholder: t.schemaPhonePlaceholder },
      email: { title: t.schemaEmail, placeholder: t.schemaEmailPlaceholder },
      isEnable: { title: t.schemaIsEnable },
      deactivationDate: { title: t.deactivationDate, description: t.deactivationHelp },
      orgCodes: { title: t.schemaOrgCodes },
      avatarFileId: { title: t.schemaAvatar },
      roleIds: { title: t.schemaRoles },
    } satisfies Partial<Record<keyof UserForm, GeexFieldText>>;
  });
  private readonly rejectedValues = new WeakMap<FormProperty, string>();

  private uniqueField(duplicate: () => string, invalid?: () => string) {
    return {
      errors: { ...(invalid && optionalFormatErrors(invalid)), duplicate },
      // Delon reruns validators on locale changes. A rejection belongs to one control and its submitted value.
      validator: (value: unknown, property: FormProperty) => {
        if (this.rejectedValues.has(property) && this.rejectedValues.get(property) === value) {
          return [{ message: duplicate() }];
        }
        this.rejectedValues.delete(property);
        return [];
      },
    };
  }

  schema: SFSchema = this.buildSchema();
  ui: SFUISchema = {
    "*": {
      spanLabelFixed: 100,
      grid: { xs: 24, md: 12 },
      class: "text-left",
    },
  };

  private buildSchema(): SFSchema {
    return {
      properties: {
        username: {
          type: "string",
          ui: this.uniqueField(() => this.I18N.Identity.user.usernameDuplicate),
        },
        password: {
          type: "string",
          ui: {
            type: "password",
            visibleIf: {
              password: () => this.id() == undefined,
            },
          },
        },
        // SF passes cleared controls to the root schema as empty strings.
        phoneNumber: {
          type: "string",
          anyOf: [{ const: "" }, { format: "mobile" }],
          ui: this.uniqueField(() => this.I18N.Identity.user.phoneDuplicate, () => this.I18N.Identity.user.phoneInvalid),
        },
        email: {
          type: "string",
          anyOf: [{ const: "" }, { format: "email" }],
          ui: this.uniqueField(() => this.I18N.Identity.user.emailDuplicate, () => this.I18N.Identity.user.emailInvalid),
        },
        isEnable: { type: "boolean" },
        deactivationDate: {
          type: "string",
          anyOf: [{ const: "" }, { format: "date" }],
          ui: {
            widget: "date", format: "yyyy-MM-dd", visibleIf: { isEnable: [true] }, allowClear: true,
            errors: optionalFormatErrors(() => this.I18N.Identity.user.dateInvalid),
          },
        },
        orgCodes: {
          type: "string",
          default: [],
          ui: {
            widget: "org-tree-select",
            multiple: true,
            checkable: true,
            orgType: [OrgTypeEnum.Default],
            options: () => this.organizationOptions,
            filter: this.sameTenant,
          } as OrgTreeSelectWidgetSchema,
        },
        avatarFileId: {
          type: "string",
          ui: {
            widget: "geex-upload",
            change: ({ fileList }) => {
              const failed = fileList.some(file => file.status === "error");
              const pending = fileList.some(file => file.status === "uploading");
              this.avatarState.set(failed ? "error" : pending ? "uploading" : undefined);
              if (failed || pending) this.userChanged();
            },
            valueEmitType: "id",
            limitFileCount: 1,
            listType: "picture-card",
          } as GeexUploadWidgetSchema,
        } as SFSchema,
        roleIds: {
          type: "number",
          ui: {
            widget: "role-transfer",
            filter: this.sameTenant,
          } as RoleTransferWidgetSchema,
        },
      } satisfies Partial<Record<keyof UserForm, SFSchema>>,
      required: ["password", "username"],
    };
  }

  private showUser(id: string, username: string, fields: UserForm): void {
    this.id.set(id);
    this.schema.properties!.username.readOnly = true;
    this.schema.required = ["username"];
    this.title.set(username);
    this.createOrEditRequest.set({ ...fields, username });
    void this.checkHandover(id);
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

  protected get canEditRecord(): boolean {
    return this.can(this.listPermission) && this.can(AppPermission.identity_mutation_editUser);
  }

  protected override readonly changeTypes = ["User"];

  protected override async checkDataChange(active = () => true): Promise<void> {
    const params = this.params(), form = this.entityForm, item = this.entity;
    if (!item?.id || !form || this.editConflict.has(form)) return;
    const entity = await this.readDetail(item.id);
    const current = () => active() && !this.mutation.pending();
    if (!current() || this.saving || this.entity !== item || form !== this.entityForm ||
        params !== this.params() || this.editConflict.has(form) || entity?.revision === item.revision) return;
    if (this.acceptCommitted(entity)) return;
    await this.refreshAssignments(form, true, { entity, current });
  }

  private refreshAssignments(
    form: GeexTypedFormGroup<UserFields>, compare = false, initial?: { entity?: UserDetail; current?(): boolean },
  ): Promise<false> {
    const params = this.params(), baseline = this.entity;
    const notification = !!initial?.current;
    const current = () => form === this.entityForm && params === this.params() && baseline === this.entity;
    return this.editConflict.reject(form, {
      current,
      confirm: () => this.mutation.confirmRefresh(),
      review: compare ? async state => {
        const latest = state.entity;
        if (!latest || latest.id !== baseline?.id) return "keep";
        if (notification && !form.dirty) return "refresh";
        const draft = form.controls.fields.value;
        const labels = this.fieldText();
        // Account credentials and access lists do not belong in the comparison.
        const fields = ["email", "phoneNumber", "isEnable", "deactivationDate"] as const;
        return this.mutation.reviewChanges(fields.flatMap(key => {
          const changed = (draft[key] ?? null) !== (baseline[key] ?? null);
          if (!changed && latest[key] === baseline[key]) return [];
          return [{ label: labels[key].title, baseline: baseline[key], latest: latest[key], draft: draft[key], changed }];
        }), false);
      } : undefined,
      read: async () => {
        const first = initial;
        initial = undefined;
        const valid = () => current() && (first?.current?.() ?? true);
        try {
          if (!first) await geex.identity.init(true);
          if (!current()) return;
          const state = await this.readForm(params, true, first);
          if (valid()) return state;
        } catch {
          if (valid()) this.msgSrv.error(this.I18N.Geex.editLoadFailed);
        }
        return;
      },
      apply: state => this.applyForm(params, state),
    });
  }

  private async rejected(form: GeexTypedFormGroup<UserFields>, submitted: UserForm): Promise<false> {
    if (form !== this.entityForm) return false;
    const conflict = this.mutation.conflict;
    if (conflict?.reason === "SelectionChanged" || conflict?.reason === "RevisionChanged")
      return this.refreshAssignments(form, conflict.reason === "RevisionChanged");
    const field = conflict?.field;
    if (conflict?.reason === "DuplicateValue" && (field === "email" || field === "phoneNumber" || field === "username")) {
      const property = this.sf?.getProperty("/" + field);
      const value = submitted[field];
      if (property && value && property.value === value) {
        this.rejectedValues.set(property, value);
        property.setErrors({ keyword: "duplicate" });
      }
    }
    return false;
  }

  readonly save = async (form: GeexTypedFormGroup<UserFields>): Promise<boolean> => {
    if (form !== this.entityForm || this.avatarState()) return false;
    if (this.editConflict.has(form)) return this.editConflict.retry(form);
    const sf = this.sf;
    if (!sf?.validator() || !sf.valid) return false;
    const id = this.id();
    const value: UserForm = { ...sf.value };
    form.controls.fields.setValue(editableUserFields(value));
    const changed: Partial<UserFields["fields"]> = id
      ? form.getChanges(input => input.fields)
      : { ...form.value.fields };
    const { orgCodes, ...other } = changed;
    if (!this.can(AppPermission.identity_mutation_assignRoles)) delete other.roleIds;
    const fields: typeof other & Pick<CreateUserRequest, "organizations"> = other;
    if (orgCodes && this.can(AppPermission.identity_mutation_assignOrgs)) {
      const ids = new Map(this.organizationOptions.map(org => [org.code, org.id]));
      if (orgCodes.some(code => !ids.has(code))) return this.refreshAssignments(form);
      fields.organizations = orgCodes.map(code => ({ id: ids.get(code)!, code }));
    }
    if (id) {
      if (!this.canEditRecord) return false;
      if (!Object.keys(fields).length) {
        this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
        return false;
      }
      if (this.entity?.id !== id) return false;
      const revision = await this.revisionForEdit(this.entity, async () => (await this.readForm(this.params(), true))?.entity,
        entity => this.refreshAssignments(form, true, { entity }));
      if (revision === undefined || form !== this.entityForm || this.avatarState()) return false;
      const request: EditUserRequest = { id, revision, ...fields };
      const result = await this.mutation.run(editUser, { request }, data => data.editUser?.id === id);
      if (!result) return this.rejected(form, value);
      if (form === this.entityForm) this.rememberSaved(result.editUser);
      this.msgSrv.success(this.I18N.Identity.user.updateSuccess);
    } else {
      if (!this.can(AppPermission.identity_mutation_createUser) || !value.username || !value.password) return false;
      const request: CreateUserRequest = { ...fields, username: value.username, password: passwordDigest(value.password) };
      const result = await this.mutation.run(createUser, { request }, data => !!data.createUser?.id);
      if (!result) return this.rejected(form, value);
      if (form !== this.entityForm || this.sf !== sf) return true;
      this.rememberSaved(result.createUser);
      const id = result.createUser.id;
      sf.setValue("/password", undefined);
      this.id.set(id);
      if (this.canEditRecord) this.showUser(id, value.username, form.value.fields);
      this.msgSrv.success(this.I18N.Identity.user.createSuccess);
    }
    return true;
  };

  showModal(): void {
    const userId = this.id();
    if (!userId || !this.can(AppPermission.identity_mutation_resetUserPassword)) return;
    ResetUserPasswordModalComponent.open(this.modal, userId, this.title());
  }
}
