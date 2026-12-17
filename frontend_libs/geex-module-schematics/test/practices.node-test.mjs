import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { createRequire } from "node:module";
import vm from "node:vm";
import { test } from "node:test";
import devkit from "@angular-devkit/core";
import { buildSchema, extendSchema, Kind, parse, validate } from "graphql";
import ts from "typescript";

const libs = path.resolve(import.meta.dirname, "../..");
const templates = path.resolve(import.meta.dirname, "../files/extensions");
const read = file => fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n");
const files = root => fs.readdirSync(root, { recursive: true, withFileTypes: true })
  .filter(entry => entry.isFile())
  .map(entry => path.relative(root, path.join(entry.parentPath, entry.name)).replaceAll("\\", "/")).sort();

function walk(file, visit) {
  const source = ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest, true);
  function traverse(node) {
    visit(node);
    ts.forEachChild(node, traverse);
  }
  traverse(source);
}

function operations(root) {
  const documents = [];
  for (const relative of files(root).filter(file => file.endsWith(".ts"))) {
    const file = path.join(root, relative);
    const fragments = new Map();
    walk(file, node => {
      if (!ts.isTaggedTemplateExpression(node) || node.tag.getText() !== "gql") return;
      const type = node.parent.type;
      assert.ok(type && ts.isTypeReferenceNode(type) && type.typeArguments?.length === 2, file);
      const template = node.template;
      let source = ts.isTemplateExpression(template) ? template.head.text : template.text;
      if (ts.isTemplateExpression(template)) {
        for (const { expression, literal } of template.templateSpans) {
          // 仅解析同一文件中已声明的静态片段, 保证校验的文档与发送的操作一致.
          assert.ok(ts.isIdentifier(expression) && fragments.has(expression.text), file);
          source += fragments.get(expression.text) + literal.text;
        }
      }
      const document = parse(source);
      if (document.definitions.every(def => def.kind === Kind.FRAGMENT_DEFINITION)) {
        assert.ok(ts.isVariableDeclaration(node.parent) && ts.isIdentifier(node.parent.name), file);
        assert.ok(node.parent.parent.flags & ts.NodeFlags.Const, file);
        fragments.set(node.parent.name.text, source);
        return;
      }
      const names = document.definitions.filter(def => def.kind === Kind.OPERATION_DEFINITION).map(def => def.name?.value);
      assert.equal(names.length, 1, file);
      assert.ok(names[0], file);
      documents.push({ name: names[0], document, file });
    });
  }
  return documents;
}

function passwords(root, expected) {
  for (const [relative, count] of Object.entries(expected)) {
    const file = path.join(root, relative);
    let actual = 0;
    walk(file, node => {
      if (ts.isCallExpression(node) && node.expression.getText() === "passwordDigest") actual++;
    });
    assert.equal(actual, count, file);
  }
}

test("login, registration, link, create, reset and password change use the same conversion", () => {
  passwords(templates, {
    "authentication/pages/login.page.ts": 1, "authentication/pages/register.page.ts": 1,
    "authentication/pages/user-login-link.page.ts": 2, "identity/pages/user/edit.page.ts": 2,
    "authentication/pages/forgot-password.page.ts": 1,
    "identity/pages/me/my-profile.page.ts": 3,
    "multi-tenant/components/tenant-edit/tenant-edit.component.ts": 1,
  });
});

function loadEditor(file, bindings, extensions = []) {
  const context = vm.createContext({ exports: {}, window: {}, geex: bindings.geex, require: () => bindings });
  for (const source of [...extensions, file]) {
    const compiled = ts.transpile(read(source), {
      target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true,
    });
    vm.runInContext(compiled, context);
  }
  return context.exports;
}

function editorFixture() {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  angular("@angular/compiler");
  const { signal } = angular("@angular/core");
  const { SFComponent } = angular("@delon/form");
  const { FormControl, FormGroup, FormArray, Validators } = angular("@angular/forms");
  const { cloneDeep, isEqual } = angular("lodash-es");
  const shared = {
    signal, cloneDeep, isEqual, FormControl, FormGroup, FormArray, Validators, inject: token => token ?? {},
    Component: () => type => type, ViewChild: () => () => {}, GeexMutation: class {},
    RoutedComponent: class {
      I18N = { Identity: { user: {}, role: {} } };
      title = signal("");
      params = signal({});
      router = { url: "/identity/user/edit" };
      msgSrv = { success() {} };
    },
  };
  const library = path.join(libs, "geex-angular/src");
  const { GeexEditDraft } = loadEditor(path.join(library, "delon/base/routed-edit.component.base.ts"), {
    ...shared, isRouteActive: () => false,
  });
  const { changedFields } = loadEditor(path.join(library, "mutation.ts"), shared);
  return { ...shared, GeexEditDraft, changedFields, SFComponent };
}

async function checkOrgOptions(file) {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const shared = editorFixture();
  const { getData, toBool } = angular("@delon/form");
  const { OrgTreeSelectWidget } = loadEditor(file, {
    ...shared, getData, toBool, ControlUIWidget: class {}, ViewEncapsulation: {}, OrgTypeEnum: {},
  });
  for (const code of [undefined, "org1"]) {
    const data = code ? [{ code, name: "Branch" }] : [];
    const nodes = data.map(row => ({ key: row.code, title: row.name }));
    const options = { where: predicate => data.filter(predicate) };
    const widget = Object.assign(Object.create(OrgTreeSelectWidget.prototype), {
      ui: { multiple: true, filter: () => true, orgType: { contains: () => true } },
      schema: { type: "string", default: [] },
      injector: { get: () => ({ arrToTreeNode: () => Object.assign(nodes, { firstOrDefault: () => nodes[0] }) }) },
      userData$: () => ({ id: "editor" }),
      orgs$: () => ({ where: () => ({ orderBy: () => options }) }),
      setValue(value) { this.value = value; },
    });
    await widget.ngOnInit();
    assert.equal(widget.schema.enum, undefined, "Tree nodes must not constrain the serialized organization codes.");
    const codes = code ? [code] : [];
    widget.reset(codes);
    assert.deepEqual(widget.value, codes);
    assert.deepEqual(Array.from(widget.nodes, node => node.key), codes);
  }
}

test("empty and populated organization trees keep the form schema valid on reset", () =>
  checkOrgOptions(path.join(templates, "identity/widgets/org-tree/org-tree-select.widget.ts")));

async function checkUserCreation(file) {
  const shared = editorFixture();
  const calls = [];
  const props = new Map();
  const sf = Object.assign(Object.create(shared.SFComponent.prototype), {
    _valid: true,
    rootProperty: { searchProperty: key => props.get(key) },
  });
  for (const key of ["/username", "/password", "/email"]) {
    props.set(key, { schema: {}, widget: { detectChanges() {} }, resetValue(value) { sf.value[key.slice(1)] = value; } });
  }
  let render;
  const { UserEditPage } = loadEditor(file, {
    ...shared, afterNextRender: fn => { render = fn; },
    OrgTypeEnum: {}, geex: {}, createUser: "createUser", editUser: "editUser", passwordDigest: () => "digest",
  });
  const page = new UserEditPage();
  page.sf = sf;
  page.apollo = { query: ({ variables }) => {
    calls.push({ handover: variables.userId });
    return { firstValuePromise: async () => ({ data: { userHandoverItems: [] } }) };
  } };
  let result;
  page.mutation = { pending: () => false, run: (operation, { request }) => {
    calls.push({ operation, request });
    return result.promise;
  } };
  await page.onRouted(page.params());
  sf._item = { ...page.createOrEditRequest() };
  render();
  sf.value.password = "example";
  assert.equal(page.draft.dirty, true);
  sf.value.password = "";
  assert.equal(page.draft.dirty, false);
  Object.assign(sf.value, { username: "operator", password: "example", roleIds: ["r1"], email: "before@example.com" });
  result = Promise.withResolvers();
  const failed = page.submit();
  assert.equal(props.get("/username").schema.readOnly, true);
  assert.equal(props.get("/password").schema.readOnly, true);
  assert.ok(!props.get("/email").schema.readOnly);
  result.resolve(undefined);
  await failed;
  assert.equal(props.get("/username").schema.readOnly, false);
  assert.equal(props.get("/password").schema.readOnly, false);
  assert.equal(sf.value.password, "example");
  result = Promise.withResolvers();
  const saved = page.submit();
  sf.value.email = "after@example.com";
  page.router.url = "/identity/role";
  result.resolve({ createUser: { id: "u1" } });
  await saved;
  assert.equal(page.title(), "operator");
  assert.equal(page.createOrEditRequest().username, "operator");
  assert.equal(page.schema.properties.username.readOnly, true);
  assert.deepEqual([...page.schema.required], ["username"]);
  assert.equal(page.createOrEditRequest().password, undefined);
  assert.equal("password" in page.draft.original, false);
  assert.equal(page.resetUserPasswordRequest.userId, "u1");
  assert.equal(page.handover().length, 0);
  assert.deepEqual(calls[2], { handover: "u1" });
  sf._item = { ...page.createOrEditRequest() };
  assert.equal(sf.value.email, "after@example.com");
  assert.equal(page.draft.dirty, true);
  result = Promise.withResolvers();
  const update = page.submit();
  result.resolve({ editUser: { id: "u1" } });
  await update;
  assert.deepEqual(JSON.parse(JSON.stringify(calls[3])), { operation: "editUser", request: { id: "u1", email: "after@example.com" } });
  assert.equal(page.draft.dirty, false);
}

test("user creation locks initial credentials, restores them after failure and keeps later edits", () =>
  checkUserCreation(path.join(templates, "identity/pages/user/edit.page.ts")));

async function checkTransferSelection(file) {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { firstValueFrom, of } = angular("rxjs");
  const { UserListPage } = loadEditor(file, {
    ...editorFixture(), RoutedListComponent: class {}, MemberTransferModalComponent: {}, firstValueFrom,
  });
  for (const [codes, allowed] of [[[null, "", undefined], true], [["blue", "blue"], true],
    [[undefined, "blue"], false], [["red", "blue"], false]]) {
    const members = codes.map(tenantCode => ({ tenantCode }));
    const events = [];
    const page = Object.assign(Object.create(UserListPage.prototype), {
      I18N: { Identity: { user: { transferTenant: "wrong tenant" } } }, selectedData: () => members,
      msgSrv: { warning: message => events.push(message) },
      modal: { createStatic: (_, data) => { events.push(data.members); return of(false); } },
    });
    await page.transfer();
    assert.deepEqual(events, [allowed ? members : "wrong tenant"], file + " " + JSON.stringify(codes));
  }
}

async function checkTransferOrganizations(file) {
  const { MemberTransferModalComponent } = loadEditor(file, {
    ...editorFixture(), GEEX_I18N: { Identity: { user: {} } }, Input: () => () => {},
    ModalComponentBase: class { configureForm() {} },
  });
  const orgs = [{ code: "first", tenantCode: "" }, { code: "second", tenantCode: null },
    { code: "third" }, { code: "other", tenantCode: "blue" }];
  for (const tenantCode of [undefined, null, "", "blue"]) {
    const page = new MemberTransferModalComponent();
    const source = tenantCode ? "other" : "first";
    page.members = [{ tenantCode, orgCodes: [source] }];
    page.apollo = { query: ({ variables: { skip } }) => ({
      firstValuePromise: async () => ({ data: { orgs: { totalCount: orgs.length, items: orgs.slice(skip, skip + 2) } } }),
    }) };
    await page.ngOnInit();
    assert.deepEqual(Array.from(page.orgs, org => org.code), tenantCode ? ["other"] : ["first", "second", "third"], file);
    assert.equal(page.source, source);
  }
}

test("member transfer accepts legacy host values and rejects mixed tenants", () =>
  checkTransferSelection(path.join(templates, "identity/pages/user/list.page.ts")));
test("member transfer offers organizations from the selected tenant across pages", () =>
  checkTransferOrganizations(path.join(templates, "identity/components/modals/member-transfer-modal.component.ts")));

async function checkRoleRename(file) {
  const fixture = editorFixture();
  const { RoleEditComponent } = loadEditor(file, {
    ...fixture, AuthorizeTargetType: { Role: "role" }, updateRole: "rename", authorize: "authorize",
  }, [path.join(libs, "geex-angular/src/extensions/array.extension.ts")]);
  const page = new RoleEditComponent();
  page.params.set({ id: "r1" });
  page.paramsForm = new fixture.FormGroup({ id: new fixture.FormControl("r1"), roleName: new fixture.FormControl("") });
  const role = { id: "r1", name: "Before", permissions: ["Read"] };
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { roles: { items: [role] } } }) }) };
  await page.onRouted(page.params());
  const operations = [], refreshed = [];
  page.draft.lists = { originKey: "/roles", saved: { next: key => refreshed.push(key) } };
  page.confirmPermissions = async () => true;
  page.mutation = { run: async op => {
    operations.push(op);
    if (op === "rename") return { updateRole: { id: "r1", name: "After" } };
    if (operations.length === 4) return { authorize: true };
  } };
  page.paramsForm.controls.roleName.setValue("After");
  page.allowedPermissions = ["Read", "Write"];
  await page.submit();
  assert.equal(page.title(), "After");
  assert.equal(page.draft.original.name, "After");
  assert.deepEqual([...page.draft.original.permissions], ["Read"]);
  assert.equal(page.draft.dirty, true);
  assert.deepEqual(refreshed, ["/roles"]);
  page.allowedPermissions = ["Read"];
  assert.equal(page.draft.dirty, false);
  page.paramsForm.controls.roleName.setValue("Before");
  assert.equal(page.draft.dirty, true, "Restoring the former name now requires a write");
  page.paramsForm.controls.roleName.setValue("After");
  page.allowedPermissions = ["Read", "Write"];
  await page.submit();
  assert.deepEqual(refreshed, ["/roles"], "A failed grant alone should not invalidate a list");
  await page.submit();
  assert.deepEqual(operations, ["rename", "authorize", "authorize", "authorize"]);
  assert.deepEqual(refreshed, ["/roles", "/roles"]);
  assert.equal(page.draft.dirty, false);
}

test("role rename advances the draft even if authorization fails", () =>
  checkRoleRename(path.join(templates, "identity/pages/role/edit.page.ts")));

test("a partially saved role shows its committed name and retries just the permission change", async () => {
  const fixture = editorFixture();
  const { RoleEditComponent } = loadEditor(path.join(templates, "identity/pages/role/edit.page.ts"), {
    ...fixture, AuthorizeTargetType: { Role: "role" }, createRole: "create", authorize: "authorize",
  }, [path.join(libs, "geex-angular/src/extensions/array.extension.ts")]);
  const page = new RoleEditComponent();
  page.paramsForm = new fixture.FormGroup({ id: new fixture.FormControl(null), roleName: new fixture.FormControl("") });
  await page.onRouted(page.params());
  page.paramsForm.controls.roleName.setValue("Operator");
  page.allowedPermissions = ["Read"];
  page.confirmPermissions = async () => true;
  const operations = [];
  page.mutation = { run: async op => {
    operations.push(op);
    if (op === "create") return { createRole: { id: "r1", name: "Operator" } };
    if (operations.length === 3) return { authorize: true };
  } };
  await page.submit();
  assert.equal(page.title(), "Operator");
  assert.equal(page.paramsForm.value.id, "r1");
  assert.equal(page.draft.original.name, "Operator");
  assert.deepEqual([...page.draft.original.permissions], []);
  assert.equal(page.draft.dirty, true);
  await page.submit();
  assert.deepEqual(operations, ["create", "authorize", "authorize"]);
  assert.equal(page.draft.dirty, false);
});

function approvalEditor(dir, id) {
  const fixture = editorFixture();
  const inbox = dir === "inbox";
  const editor = path.join(templates, "approval-flows/pages", dir, "edit.page");
  const classes = loadEditor(editor + ".ts", {
    ...fixture, cleanFields: fields => fields, GEEX_I18N: { ApprovalFlows: {} },
    ActivatedRoute: { snapshot: { paramMap: { get: () => id } } },
    approvalFlowTags: "tags", approvalFlowById: "flow", approvalFlowTemplateById: "template",
    createApprovalFlowNodeGroup: () => new fixture.FormGroup({ name: new fixture.FormControl("step") }),
  });
  const page = new classes[inbox ? "InboxEditPage" : "ApprovalFlowTemplateEditPage"]();
  page.message = { success() {}, error() {} };
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { parseTemplate } = angular("@angular/compiler");
  const template = parseTemplate(read(editor + ".html"), editor + ".html");
  assert.equal(template.errors, null);
  const [layout] = template.nodes;
  // Evaluate the compiled form gate and the layout's disabled binding against the live component state.
  const evaluate = expression => vm.runInNewContext(expression.source, { ...page, nodes: page.nodes });
  const visible = () => layout.children.some(node => node.name === "form" || node.branches?.some(branch =>
    branch.children.some(child => child.name === "form") && evaluate(branch.expression)));
  const input = name => evaluate(layout.inputs.find(input => input.name === name).value);
  return { page, visible, disabled: () => input("disabled"), loading: () => input("loading") };
}

for (const [scenario, dir, id] of [["new template", "edit", null], ["existing template", "edit", "t1"], ["inbox", "inbox", "a1"]]) {
  test(scenario + " keeps approval fields hidden until all queries and draft binding finish", async () => {
    const { page, visible, disabled, loading } = approvalEditor(dir, id);
    const tags = Promise.withResolvers(), detail = Promise.withResolvers(), requested = Promise.withResolvers();
    page.apollo = { query: ({ query }) => ({ firstValuePromise() {
      if (query === "tags") return tags.promise;
      requested.resolve();
      return detail.promise;
    } }) };
    const opening = page.ngOnInit();
    assert.equal(loading(), true);
    const shownEarly = visible();
    if (shownEarly) page.form.controls.name.setValue("Early input");
    assert.equal(disabled(), true);
    assert.equal(page.draft.original, undefined);
    tags.resolve({ data: { approvalFlowTags: ["staff"] } });
    let shownBeforeDetails = false;
    if (id) {
      await requested.promise;
      shownBeforeDetails = visible();
      const record = { id, name: "Persisted", description: "Details", nodes: [], tags: [], formFields: [], canEdit: true, canEditForm: true };
      detail.resolve({ data: { [dir === "edit" ? "approvalFlowTemplateById" : "approvalFlowById"]: record } });
    }
    await opening;
    assert.equal(loading(), false);
    assert.equal(shownBeforeDetails, false, "Fields exposed while details were pending");
    assert.equal(shownEarly, false, "Fields exposed before draft binding, baseline: " + page.draft.original.name);
    assert.equal(visible(), true);
    assert.equal(page.draft.original.name, id ? "Persisted" : "");
    assert.equal(page.draft.dirty, false);
    page.form.patchValue({ name: "Typed", description: "New input" });
    assert.equal(disabled(), false);
    assert.equal(page.draft.dirty, true);
  });
}

for (const dir of ["edit", "inbox"]) {
  test(dir + " keeps approval fields hidden and allows returning after a load failure", async () => {
    const { page, visible, disabled, loading } = approvalEditor(dir, "a1");
    const closed = [];
    page.tabs = { closeCurrent: async options => closed.push(options) };
    page.apollo = { query: () => ({ firstValuePromise: async () => { throw new Error("offline"); } }) };
    await page.ngOnInit();
    assert.equal(loading(), false);
    assert.equal(page.draft.original, undefined);
    assert.equal(visible(), false);
    assert.equal(disabled(), true);
    await page.cancel();
    assert.equal(closed[0].source, page.route);
    assert.equal(closed[0].fallbackUrl, dir === "edit" ? "/approval-flows" : "/approval-flows/inbox/a1");
  });
}

test("a retained approval editor presents the submitted name while a later edit remains unsaved", async () => {
  for (const dir of ["edit", "inbox"]) {
    const { page } = approvalEditor(dir, dir === "edit" ? null : "a1");
    const flow = { id: "a1", name: "Initial", description: "Approval", nodes: [], canEdit: true, canEditForm: true };
    page.apollo = { query: () => ({
      firstValuePromise: async () => ({ data: { approvalFlowTags: [], approvalFlowById: flow } }),
    }) };
    await page.ngOnInit();
    page.form.controls.description.setValue("Approval");
    page.form.controls.name.setValue("Submitted");
    const result = Promise.withResolvers();
    page.mutation = { run: () => result.promise };
    const saving = page.submit();
    page.form.controls.name.setValue("Later");
    result.resolve(dir === "edit" ? { createApprovalFlowTemplate: { id: "a1" } } : { editApprovalFlow: { id: "a1" } });
    await saving;
    assert.equal(dir === "edit" ? page.recordName : page.flow.name, "Submitted");
    assert.equal(page.draft.dirty, true);
  }
});

function uploadCases(host, root, platform = false) {
  const componentDir = path.join(root, platform ? "components/geex-upload" : "components/upload");
  const widgetFile = path.join(root, platform ? "widgets/geex-upload.widget.ts" : "widgets/upload/geex-upload.widget.ts");
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const flush = () => new Promise(resolve => setImmediate(resolve));

  function fixture(widget, multiple = false) {
    angular("@angular/compiler");
    const lookups = [];
    const errors = [];
    const destroy = { destroyed: false };
    const { signal, DestroyRef } = angular("@angular/core");
    const { deepGet } = angular("@delon/util/other");
    const { from, firstValueFrom } = angular("rxjs");
    const bindings = {
      signal, DestroyRef, deepGet, from, get: angular("lodash-es").get,
      Component: () => type => type, Input: () => () => {}, ContentChild: () => () => {}, forwardRef: fn => fn,
      ControlUIWidget: class {}, GeexMutation: class {}, BlobStorageType: { Db: "Db" },
      inject: token => token === DestroyRef ? destroy : { handleError: error => errors.push(error) },
      geex: { blobStorage: { list: ({ filter }) => {
        const request = Promise.withResolvers();
        lookups.push({ ids: filter.id.in, ...request });
        return request.promise;
      } } },
    };
    Object.assign(bindings, loadEditor(path.join(componentDir, "blob-upload.ts"), bindings));
    const { GeexUploadWidget, GeexUploadComponent } = loadEditor(widget ? widgetFile : path.join(componentDir, "geex-upload.component.ts"), bindings);
    const upload = widget ? new GeexUploadWidget() : new GeexUploadComponent();
    const emitted = [];
    const emit = value => emitted.push(Array.isArray(value) ? Array.from(value) : value);
    if (widget) {
      upload.ui = { multiple, valueEmitType: "id", limitFileCount: multiple ? 999 : 1, idReName: "id", urlReName: "url" };
      upload.schema = {};
      upload.setValue = emit;
      upload.detectChanges = () => {};
    } else {
      upload.nzMultiple = multiple;
      upload.registerOnChange(emit);
    }
    return {
      emitted, errors, lookups, destroy,
      ids: () => Array.from(upload.fileList, file => file.uid),
      reset: value => widget ? upload.reset(value) : upload.writeValue(value),
      async load(index, ...ids) {
        const items = ids.map(id => ({ id, fileName: id + ".png", url: "/" + id, fileSize: 1 }));
        lookups[index].resolve({ blobObjects: { items } });
        await flush();
      },
      remove: file => firstValueFrom(upload.handleRemove(upload.fileList.find(item => item.uid === file))),
      start(id) {
        const file = { uid: "local-" + id, name: id + ".png", status: "uploading" };
        upload.fileList = [...upload.fileList, file];
        upload.change({ type: "start", file, fileList: upload.fileList });
        return () => {
          const target = upload.fileList.find(item => item.uid === "local-" + id);
          assert.ok(target, "NZ-ZORRO must still find the pending upload " + id);
          Object.assign(target, { status: "done", response: { id, url: "/" + id } });
          upload.change({ type: "success", file: { ...target }, fileList: upload.fileList });
        };
      },
    };
  }

  for (const timing of ["start", "success"]) {
    test(host + " upload widget retains a new avatar when the old lookup finishes after " + timing, async () => {
      const control = fixture(true);
      control.reset("old");
      const finish = control.start("new");
      if (timing === "start") await control.load(0, "old");
      finish();
      if (timing === "success") await control.load(0, "old");
      assert.deepEqual(control.ids(), ["new"]);
      assert.deepEqual(control.emitted.at(-1), ["new"]);
    });
  }

  for (const widget of [true, false]) {
    const label = host + " upload " + (widget ? "widget" : "accessor");
    test(label + " discards out-of-order lookups and clears the previous selection", async () => {
      const control = fixture(widget);
      control.reset("old");
      control.reset("current");
      await control.load(1, "current");
      await control.load(0, "old");
      assert.deepEqual(control.ids(), ["current"]);
      assert.deepEqual(Array.from(control.lookups[1].ids), ["current"]);
      control.reset("pending");
      control.reset(null);
      await control.load(2, "pending");
      assert.deepEqual(control.ids(), []);
    });

    test(label + " retains newly uploaded files when earlier metadata arrives", async () => {
      const control = fixture(widget, true);
      control.reset(["old"]);
      control.start("new")();
      await control.load(0, "old");
      assert.deepEqual(control.ids(), ["old", "new"]);
      assert.deepEqual(control.emitted.at(-1), ["old", "new"]);
    });

    test(label + " keeps existing IDs, removals and concurrent uploads while resolving names", async () => {
      const control = fixture(widget, true);
      control.reset(["kept", "removed"]);
      const finishFirst = control.start("one");
      const finishSecond = control.start("two");
      finishFirst();
      assert.deepEqual(control.ids(), ["kept", "removed", "one", "local-two"]);
      assert.deepEqual(control.emitted.at(-1), ["kept", "removed", "one"]);
      assert.equal(await control.remove("removed"), true);
      await control.load(0, "removed", "kept");
      finishSecond();
      assert.deepEqual(control.ids(), ["kept", "one", "two"]);
      assert.deepEqual(control.emitted.at(-1), ["kept", "one", "two"]);
    });

    test(label + " accepts new files after lookup failure and ignores completion after destruction", async () => {
      const control = fixture(widget, true);
      control.reset(["old"]);
      const failure = new Error("lookup failed");
      control.lookups[0].reject(failure);
      await flush();
      assert.deepEqual(control.errors, [failure]);
      control.start("new")();
      assert.deepEqual(control.emitted.at(-1), ["old", "new"]);
      control.reset(["pending"]);
      const before = structuredClone(control.emitted);
      control.destroy.destroyed = true;
      await control.load(1, "pending");
      assert.deepEqual(control.emitted, before);
    });
  }
}

uploadCases("Schematics", path.join(templates, "blob-storage"));

test("a completed upload cannot be replayed while a replacement file can still be submitted", async () => {
  const { BlobStorageEditPage } = loadEditor(path.join(templates, "blob-storage/pages/edit/edit.page.ts"), {
    ...editorFixture(), BlobStorageType: { FileSystem: "local" }, GEEX_I18N: { BlobStorage: {} },
  });
  const page = new BlobStorageEditPage();
  page.message = { success() {} };
  const result = Promise.withResolvers();
  let uploads = 0;
  page.mutation = { run: () => { uploads++; return result.promise; } };
  page.form.controls.file.setValue(new File(["first"], "first.txt"));
  const saving = page.submit();
  const other = new File(["other"], "other.txt");
  page.form.controls.file.setValue(other);
  result.resolve({ createBlobObject: { id: "file1" } });
  await saving;
  assert.equal(page.form.controls.file.value, other);
  assert.equal(page.draft.dirty, true);
  await page.submit();
  assert.equal(page.draft.dirty, false);
  await page.submit();
  assert.equal(uploads, 2);
});

async function checkDeactivationDate(file) {
  let field, map;
  walk(file, node => {
    if (ts.isFunctionDeclaration(node) && node.name?.text === "editableUserFields") map = node.getText();
    if (ts.isPropertyAssignment(node) && node.name.getText() === "deactivationDate" &&
        ts.isObjectLiteralExpression(node.initializer)) {
      field = node.initializer.properties.filter(p => !["title", "description"].includes(p.name.getText()))
        .map(p => p.getText()).join(",");
    }
  });
  assert.ok(field && map, file);
  const js = ts.transpile(`export const date = { ${field} }; export ${map}`,
    { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022 });
  const { date: { ui, ...schema }, editableUserFields } = await import("data:text/javascript," + encodeURIComponent(js));
  assert.equal(ui.widget, "date");
  assert.equal(ui.format, "yyyy-MM-dd");
  const validate = await new devkit.json.schema.CoreSchemaRegistry().compile({
    type: "object", properties: { deactivationDate: schema },
  });
  for (const [date, expected] of [["2026-12-16", "2026-12-16"], ["", null]]) {
    const form = { isEnable: true, deactivationDate: date };
    assert.equal((await validate(form)).success, true, file);
    assert.equal(editableUserFields(form).deactivationDate, expected);
  }
  assert.equal((await validate({ deactivationDate: "2026-02-30" })).success, false);
}

test("user editor validates a cleared date and sends an explicit cancellation", () =>
  checkDeactivationDate(path.join(templates, "identity/pages/user/edit.page.ts")));

test("approval inbox and template filters include all chosen organizations", async () => {
  const dir = path.join(templates, "approval-flows/pages");
  const source = read(path.join(dir, "list-filter.ts"));
  const js = ts.transpile(source, { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022 });
  const { approvalListFilter } = await import("data:text/javascript," + encodeURIComponent(js));
  assert.equal(approvalListFilter({ filterText: "", filterOrgCodes: [] }), undefined);
  assert.deepEqual(approvalListFilter({ filterText: "test", filterOrgCodes: ["AA", "BB"] }), {
    name: { contains: "test" }, orgCode: { in: ["AA", "BB"] },
  });
  for (const page of ["inbox", "list"]) {
    const text = read(path.join(dir, page, "list.page.ts"));
    assert.match(text, /filter: approvalListFilter\(params\)/);
    assert.doesNotMatch(text, /request:\s*\{[^}]*\borgCode\b/);
  }
});

test("flow categories bind their loaded list and save through the guarded draft", () => {
  const calls = new Set();
  walk(path.join(templates, "approval-flows/pages/tags/tags.page.ts"), node => {
    if (ts.isCallExpression(node)) calls.add(node.expression.getText());
  });
  for (const call of ["this.draft.bind", "this.draft.save"]) assert.ok(calls.has(call), call);
  const routes = read(path.join(templates, "approval-flows/pages/approval-flows-pages.routes.ts"));
  assert.match(routes, /component:\s*ApprovalTagsPage,\s*canDeactivate:\s*\[canLeaveGeexEdit\]/);
});

test("authentication routes expose registration and sign in without placeholder screens", () => {
  const routes = read(path.join(templates, "authentication/pages/authentication.routes.ts"));
  assert.match(routes, /path: "register", component: UserRegisterComponent/);
  assert.match(routes, /path: "login", component: UserLoginComponent/);
  assert.doesNotMatch(routes, /path: "(?:lock|register-result)"/);
});

test("settings use the schema edit permission only for write actions", () => {
  const root = path.join(templates, "settings");
  assert.doesNotMatch(read(path.join(root, "settings.menu.ts")), /\bacl:/);
  assert.match(read(path.join(root, "pages/setting-list.page.ts")), /acl: AppPermission\.settings_mutation_editSetting/);
  const routes = read(path.join(root, "pages/settings-pages.routes.ts"));
  assert.match(routes, /guard: AppPermission\.settings_mutation_editSetting/);
  assert.match(routes, /canActivate: \[aclCanActivate\]/);
  assert.deepEqual([...routes.matchAll(/path: "([^"]+)", \.\.\.editSettingRoute/g)].map(match => match[1]), ["edit/:name"]);
  assert.ok(routes.includes('{ path: "edit", redirectTo: "", pathMatch: "full" }'));
});

test("installed modules never depend on an operation left over from an earlier sync", () => {
  const paths = files(templates);
  for (const file of paths.filter(file => file.endsWith(".gql") || file.endsWith(".gql.ts"))) {
    const pair = file.endsWith(".ts") ? file.slice(0, -3) : file + ".ts";
    assert.ok(paths.includes(pair), file);
  }
});

const packages = fs.readdirSync(libs).filter(name => name.startsWith("geex-extensions-"));
const documents = packages.flatMap(pkg => operations(path.join(libs, pkg, "src")).map(doc => ({ ...doc, pkg })));

test("headless packages declare named, typed operations without duplicate owners", () => {
  const owners = new Map();
  for (const { name, pkg } of documents) {
    assert.ok(!owners.has(name), [name, pkg, owners.get(name)].join(" "));
    owners.set(name, pkg);
  }
  for (const name of ["createBlobObject", "createPayment", "checkTenant", "currentUser", "activeSettings", "generateCaptcha"]) {
    assert.ok(owners.has(name), name);
  }
});

for (const host of ["TEMPLATE", "PLATFORM"]) {
  const root = process.env["GEEX_" + host + "_ROOT"];
  const schemaFile = process.env["GEEX_" + host + "_SCHEMA"];
  if (!root && !schemaFile) continue;
  assert.ok(root && schemaFile, "Set both root and schema for " + host);
  const admin = path.join(root, "client/admin/ClientApp");
  const app = path.join(admin, "src/app");
  uploadCases(host, path.join(app, host === "TEMPLATE" ? "modules/blob-storage" : "shared"), host === "PLATFORM");
  test(host + " validates actual headless documents against its own executable schema", t => {
    const { dependencies } = JSON.parse(read(path.join(admin, "package.json")));
    const schema = buildSchema(read(schemaFile));
    // Local extensions must compose with the server contract regardless of loader order.
    extendSchema(schema, parse(read(path.join(app, "shared/graphql/schema.gql"))));
    const installed = documents.filter(({ pkg }) => dependencies["@geexcode/" + pkg]);
    assert.ok(installed.length);
    const errors = installed.flatMap(({ name, document }) =>
      validate(schema, document).map(e => name + " " + e.message));
    t.diagnostic(installed.length + " operations from " + new Set(installed.map(op => op.pkg)).size + " packages");
    assert.deepEqual(errors, []);
  });
  if (host === "TEMPLATE") {
    test("installed official extension modules match the shipped source and generated files", t => {
      const modules = JSON.parse(read(path.join(admin, ".geex/modules.json"))).modules;
      assert.ok(Object.keys(modules).length);
      for (const [name, entry] of Object.entries(modules)) {
        const template = path.join(templates, entry.template ?? name);
        const actual = path.join(admin, entry.path);
        const source = files(template);
        assert.deepEqual(files(actual), source, name);
        for (const relative of source) {
          assert.equal(read(path.join(actual, relative)), read(path.join(template, relative)), name + "/" + relative);
        }
        t.diagnostic(name + " " + source.length);
      }
    });
  } else {
    test("Platform member transfer accepts legacy host values and rejects mixed tenants", () =>
      checkTransferSelection(path.join(app, "features/identity/user/pages/user-list.page.ts")));
    test("Platform member transfer offers organizations from the selected tenant across pages", () =>
      checkTransferOrganizations(path.join(app, "features/identity/components/modals/member-transfer-modal.component.ts")));
    test("Platform role rename advances the draft even if authorization fails", () =>
      checkRoleRename(path.join(app, "features/identity/role/pages/role-edit.page.ts")));
    test("Platform organization tree options stay out of the form schema", () =>
      checkOrgOptions(path.join(app, "shared/widgets/org-tree-select.widget.ts")));
    test("Platform keeps editable changes made during user creation", () =>
      checkUserCreation(path.join(app, "features/identity/user/pages/user-edit.page.ts")));
    test("Platform supports clearing the scheduled user deactivation", () =>
      checkDeactivationDate(path.join(app, "features/identity/user/pages/user-edit.page.ts")));
    test("Platform identity keeps all account entry points on the shared conversion", () => {
      passwords(path.join(app, "features"), {
        "auth/pages/login.page.ts": 1, "auth/pages/register.page.ts": 1,
        "auth/pages/forgot-password.page.ts": 1,
        "tenant/components/tenant-edit/tenant-edit.component.ts": 1,
        "identity/user/pages/user-edit.page.ts": 2, "personal/pages/my-profile.page.ts": 2,
      });
    });
  }
}
