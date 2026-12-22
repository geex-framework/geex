function section(name, lines, indent = "  ", marker = "//") {
  const end = marker === "<!--" ? " -->" : "";
  return [`${marker} <geex:${name}>${end}`, ...lines, `${marker} </geex:${name}>${end}`]
    .map(line => indent + line).join("\n");
}

const tsType = f => ({ decimal: "number", int: "number", bool: "boolean", string: "string" })[f.type];

function listColumn(field, index) {
  const width = { string: 180, decimal: 144, int: 120, bool: 104 }[field.type];
  const fixed = index === 0 && field.type === "string" ? ', fixed: "left"' : "";
  const alignment = { number: "text-right", boolean: "text-center" }[tsType(field)];
  const style = alignment ? `, className: "${alignment}"` : "";
  const boolean = field.type === "bool" ? ', type: "yn"' : "";
  const format = boolean && (field.create === "optional" || field.edit === "clearable")
    ? `, format: row => row.${field.key} == null ? "" : row.${field.key} ? this.labels.yes : this.labels.no`
    : "";
  return `{ title: this.labels.fields.${field.key}, width: ${width}${fixed}, index: "${field.key}"${boolean}${style}${format} },`;
}

function control(field, filter) {
  const ref = `[formControl]="${filter ? "paramsForm" : "entityForm"}.controls.${field.key}"`;
  if (field.type === "bool") return `<nz-select ${ref} nzAllowClear style="min-width: 100px"><nz-option [nzValue]="true" [nzLabel]="labels.yes" /><nz-option [nzValue]="false" [nzLabel]="labels.no" /></nz-select>`;
  const type = field.type === "string" ? "text" : "number";
  return `<input nz-input type="${type}" ${ref} />`;
}

exports.clientFiles = ({ module: M, entity: E, alias, operation: op, fields, route, title }) => {
  const recordFields = ["name", "title"].filter(key => fields.some(f => f.key === key && f.type === "string"));
  const recordName = [...recordFields, "id"].map(key => "item." + key).join(" || ");
  const filter = fields.filter(f => f.filter);
  const edit = fields.filter(f => f.edit !== "omit");
  const list = fields.filter(f => f.list);
  const permissions = {
    read: `AppPermission.${alias}_query_${op}`,
    edit: `AppPermission.${alias}_mutation_edit${E}`,
    create: `AppPermission.${alias}_mutation_create${E}`,
  };
  const result = {};
  result["index.ts"] = `import type { Menu } from "@delon/theme";
import { AppPermission } from "@/gql";
import zhCN from "./i18n/zh-CN";
import enUS from "./i18n/en-US";

export const i18n = { "zh-CN": zhCN, "en-US": enUS };
export const menuContribution: Menu[] = [
  { text: ${JSON.stringify(title)}, i18n: "${M}.title", link: "/${route}", icon: "anticon-profile", acl: ${permissions.read} },
];`;
  for (const [locale, labels] of [
    ["zh-CN", { title, createTitle: "新建" + title, editTitle: "编辑" + title, search: "查询", create: "新建", edit: "编辑", save: "保存", back: "返回", saved: "已保存", yes: "是", no: "否" }],
    ["en-US", { title: M, createTitle: "Create " + M, editTitle: "Edit " + M, search: "Search", create: "Create", edit: "Edit", save: "Save", back: "Back", saved: "Saved", yes: "Yes", no: "No" }],
  ]) {
    result[`i18n/${locale}.ts`] = `export default {
${Object.entries(labels).map(([k, v]) => `  ${k}: ${JSON.stringify(v)},`).join("\n")}
  permissionLabels: {
    ${alias}: ${JSON.stringify(labels.title)},
    ${alias}_query_${op}: ${JSON.stringify(labels.search + " " + labels.title)},
    ${alias}_mutation_create${E}: ${JSON.stringify(labels.create + " " + labels.title)},
    ${alias}_mutation_edit${E}: ${JSON.stringify(labels.edit + " " + labels.title)},
  },
  fields: {
${section("labels", fields.map(f => `${f.key}: ${JSON.stringify(locale === "zh-CN" ? f.label : f.name)},`), "    ")}
  },
};`;
  }
  result[`${route}.routes.ts`] = `import { inject } from "@angular/core";
import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Router, type Routes } from "@angular/router";
import { ACLService } from "@delon/acl";
import { AppPermission } from "@/gql";
import { ${E}ListPage } from "./pages/list.page";
import { ${E}EditPage } from "./pages/edit.page";

const requireAccess = (permission: AppPermission) => () =>
  inject(ACLService).can(permission) || inject(Router).parseUrl("/exception/403");

export const ${alias}Routes: Routes = [
  { path: "", component: ${E}ListPage, canActivate: [requireAccess(${permissions.read})] },
  { path: "edit", data: { pageIcon: "edit" }, component: ${E}EditPage, canDeactivate: [canLeaveGeexEdit], canActivate: [requireAccess(${permissions.create})] },
  { path: "edit/:id", data: { pageIcon: "edit", tab: { reuse: "path" } }, component: ${E}EditPage, canDeactivate: [canLeaveGeexEdit], canActivate: [requireAccess(${permissions.read}), requireAccess(${permissions.edit})] },
];`;

  result["graphql/operations.gql"] = `fragment ${E}Brief on ${E} {
  id
${section("brief", list.map(f => f.key), "  ", "#")}
}

fragment ${E}Detail on ${E} {
  ...${E}Brief
  revision
${section("detail", fields.filter(f => !f.list).map(f => f.key), "  ", "#")}
}

query ${op}($request: Query${E}Request!, $skip: Int!, $take: Int!) {
  ${op}(request: $request, skip: $skip, take: $take) {
    totalCount
    items { ...${E}Brief }
  }
}

query ${op}ById($id: String!) {
  ${op}ById(id: $id) { ...${E}Detail }
}

mutation create${E}($request: Create${E}Request!) {
  create${E}(request: $request) { ...${E}Detail }
}

mutation edit${E}($request: Edit${E}Request!) {
  edit${E}(request: $request) { ...${E}Detail }
}`;
  result["pages/list.page.ts"] = `import { Component, computed } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type ListPageParams, type RouteParamsMappings } from "@geexcode/geex-angular";
import { AppPermission, type Query${E}Request } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { ${op} as listQuery, type ${E}Brief } from "../graphql/operations.gql";

type Params = ListPageParams<${E}Brief> & Query${E}Request;

@Component({
  standalone: true,
  imports: [SharedModule, GeexFilterBarComponent, ListPageLayoutComponent],
  templateUrl: "./list.page.html",
})
export class ${E}ListPage extends RoutedListComponent<Params, ${E}Brief> {
  get labels() { return this.I18N.${M}; }
  readonly createPermission = ${permissions.create};
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
${section("params", filter.map(f => `${f.key}: { position: "queryParams", default: null${f.type === "string" ? ', type: "string"' : ""} },`), "    ")}
  };
  override columns = computed<STColumn<${E}Brief>[]>(() => [
${section("columns", list.map(listColumn), "    ")}
    { title: "", buttons: [
      { text: this.labels.edit, acl: ${permissions.edit}, click: item => this.open(item.id) },
    ] },
  ]);

  override async onRouted(params: Params) {
    this.title.set(this.labels.title);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    const request: Query${E}Request = {
${section("request", filter.map(f => `${f.key}: params.${f.key} ?? undefined,`), "      ")}
    };
    const page = await this.apollo.query({
      query: listQuery, fetchPolicy: "no-cache", errorPolicy: "none",
      variables: { request, skip: (params.pi! - 1) * params.ps!, take: params.ps! },
    }).firstValuePromise();
    return page.data.${op};
  }

  open(id?: string) {
    return this.tabs.open(id ? ["edit", id] : ["edit"], { relativeTo: this.route });
  }
}`;

  result["pages/list.page.html"] = `@if (paramsForm) {
  <list-page-layout [selection]="selection" [title]="labels.title" [loading]="loading()" [data]="data()" [total]="total()"
      [pi]="params().pi" [ps]="params().ps" [columns]="columns()" [multiSort]="false"
      (refresh)="refresh()" (tableChange)="tableChange($event)">
    <form filters nz-form nzLayout="inline" [formGroup]="paramsForm" (ngSubmit)="search()">
      <geex-filter-bar (resetFilters)="reset()">
${section("filters", filter.map(f => `<nz-form-item><nz-form-label>{{ labels.fields.${f.key} }}</nz-form-label><nz-form-control>${control(f, true)}</nz-form-control></nz-form-item>`), "      ", "<!--")}
      </geex-filter-bar>
    </form>
    <ng-template #headerAction>
      @if (can(createPermission)) {
        <button nz-button nzType="primary" type="button" (click)="open()">{{ labels.create }}</button>
      }
    </ng-template>
  </list-page-layout>
}`;

  const required = (f, record) => {
    const create = f.create === "required";
    const edit = f.edit === "required";
    if (create) return edit ? "true" : "!" + record;
    // Required on edit constrains a supplied change. An untouched empty field is omitted.
    return edit ? record + "?." + f.key + " != null" : "false";
  };
  const normalize = f => f.type === "string" ? `value.${f.key}?.trim() || null` : `value.${f.key} ?? null`;
  result["pages/edit.page.ts"] = `import { Component } from "@angular/core";
import { FormControl, Validators } from "@angular/forms";
import { changedFields, EditLoadErrorComponent, EditPageLayoutComponent, type GeexTypedFormGroup, RoutedEditComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { AppPermission, type Create${E}Request, type Edit${E}Request } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { ${op}ById, create${E}, edit${E}, type ${E}Detail } from "../graphql/operations.gql";

type Params = { id?: string };
type FormValue = {
${section("fields", fields.map(f => `${f.key}: ${tsType(f)} | null;`))}
};

function editable(value: FormValue) {
  return {
${section("editable", edit.map(f => `${f.key}: ${normalize(f)},`), "    ")}
  };
}

@Component({ standalone: true, imports: [SharedModule, EditLoadErrorComponent, EditPageLayoutComponent], templateUrl: "./edit.page.html" })
export class ${E}EditPage extends RoutedEditComponent<Params, ${E}Detail, FormValue> {
  get labels() { return this.I18N.${M}; }
  override routeParamsMappings: RouteParamsMappings<Params> = { id: { position: "pathParams" } };

  protected get canEditRecord(): boolean {
    return this.can(${permissions.read}) && this.can(${permissions.edit});
  }

  private needsRevision = false;

  private async readRecord(id: string) {
    const result = await this.apollo.query({
      query: ${op}ById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
    }).firstValuePromise();
    if (result?.error) throw result.error;
    const record = result?.data?.${op}ById;
    if (record === undefined || (record && record.id !== id)) throw new Error("Unexpected record detail");
    return record;
  }

  override async onRouted(params: Params) {
    this.title.set(params.id ? this.labels.editTitle : this.labels.createTitle);
    const item = params.id ? await this.readRecord(params.id) : undefined;
    if (params !== this.params()) return;
    if (params.id && !item) return this.close();
    this.showRecord(item);
  }

  private showRecord(item: ${E}Detail | undefined, form?: GeexTypedFormGroup<FormValue>) {
    // A mutation returns its detail before the transaction assigns the committed revision.
    this.needsRevision = !!form;
    this.entity = item;
${section("recordName", [`if (item) this.title.set(${recordName});`], "    ")}
    const controls = {
${section("controls", fields.map(f => {
    const validator = f.type === "string" ? "[Validators.required, Validators.pattern(/\\S/)]" : "[Validators.required]";
    const when = required(f, "item");
    return `${f.key}: new FormControl<${tsType(f)} | null>(item?.${f.key} ?? null${when === "true" ? ", " + validator : when === "false" ? "" : ", " + when + " ? " + validator + " : []"}),`;
  }), "      ")}
    };
    if (!form) return this.bindForm(this.fb.build(controls));

    // If navigation is cancelled, use the saved record's edit rules for the next submit.
    for (const key of Object.keys(controls) as (keyof FormValue)[]) {
      const field = form.controls[key];
      field.setValidators(controls[key].validator);
      field.updateValueAndValidity({ onlySelf: true, emitEvent: false });
    }
    form.updateValueAndValidity({ emitEvent: false });
  }

  private async refreshConflict(item: ${E}Detail) {
    const form = this.entityForm;
    const params = this.params();
    if (!form) return;
    await this.editConflict.reject(form, {
      current: () => params === this.params() && form === this.entityForm && item === this.entity,
      confirm: () => this.mutation.confirmRefresh(),
      read: async () => {
        const latest = await this.readRecord(item.id);
        if (latest?.revision) return latest;
        const http = this.I18N.Geex.http;
        this.msgSrv.error(latest ? http.unknown : http.status[404]);
        return;
      },
      apply: latest => this.showRecord(latest),
    });
  }

  private async revisionFor(item: ${E}Detail) {
    if (!this.needsRevision) return item.revision;
    let current: ${E}Detail | null | undefined;
    try {
      current = await this.readRecord(item.id);
    } catch {
      // The Apollo error link reports query and transport failures.
      return;
    }
    if (item !== this.entity) return;
    const http = this.I18N.Geex.http;
    if (!current?.revision) {
      this.msgSrv.error(current ? http.unknown : http.status[404]);
      return;
    }
    if (Object.keys(changedFields(current, item)).some(key => key !== "revision")) {
      await this.refreshConflict(item);
      return;
    }
    this.entity = current;
    this.needsRevision = false;
    return current.revision;
  }

  readonly save = async (form: GeexTypedFormGroup<FormValue>): Promise<boolean> => {
    if (form !== this.entityForm) return false;
    if (this.editConflict.has(form)) return this.editConflict.retry(form);
    const item = this.entity;
    if (item?.id ? !this.canEditRecord : !this.can(${permissions.create})) return false;
    if (item?.id) {
      const { id } = item;
      const changes = form.getChanges(editable);
      if (!Object.keys(changes).length) {
        this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
        return false;
      }
      const revision = await this.revisionFor(item);
      if (!revision || form !== this.entityForm) return false;
      const request: Edit${E}Request = { id, revision, ...changes };
      const result = await this.mutation.run(edit${E}, { request }, data => data.edit${E}?.id === id);
      if (!result) {
        if (this.mutation.conflicted && form === this.entityForm && this.entity) await this.refreshConflict(this.entity);
        return false;
      }
      if (form === this.entityForm) this.showRecord(result.edit${E}, form);
    } else {
      const value = form.value;
      const request: Create${E}Request = {
${section("create", fields.map(f => `${f.key}: (${normalize(f)})${f.create === "required" ? "!" : ""},`), "        ")}
      };
      const result = await this.mutation.run(create${E}, { request }, data => !!data.create${E}?.id);
      if (!result) return false;
      if (form === this.entityForm) this.showRecord(result.create${E}, form);
    }
    this.msgSrv.success(this.labels.saved);
    return true;
  };
}`;
  result["pages/edit.page.html"] = `@if (routeLoadFailed()) {
  <geex-edit-load-error (retry)="retryRouteLoad()" (back)="close()" />
} @else if (entityForm && !loading()) {
  <edit-page-layout #editor [title]="entity ? labels.editTitle : labels.createTitle" [recordName]="entity ? title() : null"
                    [conflict]="editConflict" [form]="entityForm" [saveAction]="save" (saved)="onSaved()"
                    [backText]="labels.back" [saveText]="labels.save" (back)="close()">
    <form nz-form autocomplete="off" [formGroup]="entityForm" (ngSubmit)="editor.submit()">
${section("controls", fields.map(f => {
    const createOnly = f.edit === "omit";
    const row = `<nz-form-item><nz-form-label [nzRequired]="${required(f, "entity")}">{{ labels.fields.${f.key} }}</nz-form-label><nz-form-control>${control(f, false)}</nz-form-control></nz-form-item>`;
    return createOnly ? `@if (!entity) { ${row} }` : row;
  }), "      ", "<!--")}
    </form>
  </edit-page-layout>
}`;
  return result;
};
