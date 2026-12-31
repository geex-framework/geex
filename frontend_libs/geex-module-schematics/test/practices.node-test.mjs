import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { createRequire } from "node:module";
import vm from "node:vm";
import { test } from "node:test";
import devkit from "@angular-devkit/core";
import { buildSchema, extendSchema, getOperationAST, Kind, parse, print, separateOperations, validate, valueFromASTUntyped } from "graphql";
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
    "authentication/pages/user-login-link.page.ts": 2, "identity/pages/user/edit.page.ts": 1,
    "identity/components/modals/reset-user-password-modal.component.ts": 1,
    "authentication/pages/forgot-password.page.ts": 1,
    "identity/pages/me/my-profile.page.ts": 3,
    "multi-tenant/components/tenant-edit/tenant-edit.component.ts": 1,
  });
});

function loadEditor(file, bindings, extensions = [], globals = {}) {
  const context = vm.createContext({ exports: {}, window: {}, crypto: globalThis.crypto, geex: bindings.geex, require: () => bindings, ...globals });
  for (const source of [...extensions, file]) {
    const compiled = ts.transpile(read(source), {
      target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true,
    });
    vm.runInContext(compiled, context);
  }
  return context.exports;
}

// Pages and the layout share one instance of the form extension, just like the Angular bundle.
let formChanges, mutationContext;
const mutationDraft = loadEditor(path.join(libs, "geex-angular/src/mutation-draft.ts"), {});
function editorFixture() {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  angular("@angular/compiler");
  mutationContext ??= loadEditor(path.join(libs, "geex-angular/src/http/create-result.ts"), {
    ...angular("@angular/common/http"), getOperationAST,
  });
  const { signal, computed, untracked, ViewEncapsulation } = angular("@angular/core");
  const { SFComponent } = angular("@delon/form");
  const { FormBuilder, FormControl, FormGroup, FormArray, Validators } = angular("@angular/forms");
  const { cloneDeep, isEqual, escape } = angular("lodash-es");
  const shared = {
    AppPermission: new Proxy({}, { get: (_, key) => key }),
    ...mutationDraft, ...mutationContext,
    signal, computed, untracked, cloneDeep, isEqual, escape, FormControl, FormGroup, FormArray, Validators, inject: token => token ?? {},
    viewChild: () => () => undefined, Component: () => type => type, ViewChild: () => () => {}, GeexMutation: class {},
    RoutedComponent: class {
      I18N = { Identity: { user: {}, role: {} }, ApprovalFlows: { tags: {} }, BlobStorage: {} };
      fb = { build: controls => shared.withChanges(new FormGroup(controls)) };
      tabs = { closeCurrent() {} };
      route = {};
      layout = () => undefined;
      can() { return true; }
      title = signal("");
      params = signal({});
      routeLoadFailed = signal(false);
      router = { url: "/identity/user/edit", currentNavigation: () => null, createUrlTree: () => "/approval-flows", serializeUrl: path => path };
      msgSrv = { success() {} };
    },
  };
  const library = path.join(libs, "geex-angular/src");
  shared.GeexEditConflict = loadEditor(path.join(library, "edit-conflict.ts"), shared).GeexEditConflict;
  const { confirmDiscard } = loadEditor(path.join(library, "delon/base/form-modal.ts"), shared);
  const { injectGeexCanLeave } = loadEditor(path.join(library, "delon/router/geex-tab.service.ts"), {
    ...shared, Injectable: () => type => type, confirmDiscard,
  });
  shared.injectGeexCanLeave = injectGeexCanLeave;
  formChanges ??= loadEditor(path.join(library, "extensions/form-changes.ts"), shared);
  Object.assign(shared, formChanges);
  const { EditPageLayoutComponent } = loadEditor(path.join(library, "delon/layout/edit-page-layout.component.ts"), {
    ...shared, GeexPageLayout: class {}, ViewEncapsulation, afterRenderEffect() {},
    input: Object.assign(value => signal(value), { required: () => signal(undefined) }),
    output: () => ({ emit() {} }),
  });
  const { RoutedEditComponent } = loadEditor(path.join(library, "delon/base/routed-edit.component.base.ts"), {
    ...shared, effect: run => run(() => {}),
  });
  return { ...shared, EditPageLayoutComponent, RoutedEditComponent, SFComponent, FormBuilder };
}

function listBase(fixture) {
  const base = path.join(libs, "geex-angular/src/delon/base");
  const paging = loadEditor(path.join(base, "list-page.ts"), fixture);
  const selection = loadEditor(path.join(base, "list-selection.ts"), { ...fixture, ...paging });
  return loadEditor(path.join(base, "routed-list.component.base.ts"), {
    ...fixture, ...paging, ...selection, takeUntilDestroyed() {},
    ListInvalidation: { saved: { pipe: () => ({ subscribe() {} }) } },
  }).RoutedListComponent;
}

function submitEditor(page) {
  let layout = page.layout();
  if (!layout?.submit) {
    const { EditPageLayoutComponent } = editorFixture();
    layout = new EditPageLayoutComponent();
    page.layout = () => layout;
    mutationDraft.bindMutationLayout(layout, page.mutation);
    layout.saved.emit = () => page.onSaved();
  }
  layout.form.set(page.entityForm ?? page.form);
  layout.saveAction.set(page.save);
  layout.conflict.set(page.editConflict);
  return layout.submit();
}

function changeField(control, value) {
  control.setValue(value);
  control.markAsDirty();
}

const { geexI18nPacks } = loadEditor(path.join(libs, "geex-angular/src/i18n/geex-i18n-packs.ts"), {});

test("message creation refreshes once after the successful dialog closes", async () => {
  const fixture = editorFixture();
  let dialog, refreshes = 0;
  const context = { forCreate: () => ({ httpContext: {} }) };
  const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
    ...fixture, viewChild: { required: () => () => ({}) }, NzModalState: { OPEN: 0 },
    RoutedListComponent: class { fb = new fixture.FormBuilder(); },
    geex: { messaging: { createMessage: async (_, actual) => {
      assert.equal(actual, context);
      return { id: "created" };
    } } },
  });
  const page = Object.assign(new MessagingAdminListPage(), {
    I18N: { Messaging: {} }, msgSrv: { success() {} }, refresh: async () => { refreshes++; },
    mutation: {
      openForm: options => { dialog = options; return { getState: () => 0 }; },
      async run(...args) {
        assert.equal(args.length, 2);
        const [execute, confirm] = args;
        const value = await execute(context);
        return confirm(value) ? value : undefined;
      },
    },
  });
  page.openCreate();
  changeField(dialog.form.controls.text, "Announcement");
  assert.equal(await dialog.submit(), true);
  assert.equal(refreshes, 0);
  await dialog.afterSuccess();
  assert.equal(refreshes, 1);
  page.openCreate();
  changeField(dialog.form.controls.text, "Announcement");
  assert.equal(await dialog.submit(), true);
  await dialog.afterSuccess();
  assert.equal(refreshes, 2);
});

test("message edit keeps normalized empty changes open and accepts a subsequent edit", async () => {
  const fixture = editorFixture();
  const events = [];
  const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
    ...fixture, viewChild: { required: () => () => ({}) },
    RoutedListComponent: class { fb = new fixture.FormBuilder(); },
    geex: { messaging: { editMessage: input => { events.push({ ...input }); return true; } } },
  });
  let dialog;
  const page = Object.assign(new MessagingAdminListPage(), {
    I18N: { ...geexI18nPacks["en-us"], Messaging: {} },
    mutation: { openForm: options => { dialog = options; }, run: (execute, confirm) => confirm(execute()) },
    msgSrv: { info: text => events.push(text), success: () => events.push("success") },
    refresh: () => events.push("refresh"),
  });
  page.openEdit({ id: "m", revision: "seen", title: "Message", severity: "Warn" });
  changeField(dialog.form.controls.text, " Message ");
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(events, ["No changes to save."]);
  assert.equal(dialog.form.dirty, true);
  assert.equal(dialog.form.value.text, " Message ");
  changeField(dialog.form.controls.severity, "Info");
  assert.equal(await dialog.submit(), true);
  assert.deepEqual(events.slice(1), [{ id: "m", revision: "seen", severity: "Info" }, "success"]);
  await dialog.afterSuccess();
  assert.equal(events.at(-1), "refresh");
});

for (const action of ["Edit", "Send", "Revoke"]) {
  test("Message " + action + " rechecks an incomplete rejected draft and exports the refreshed selection", async () => {
    const fixture = editorFixture();
    const base = path.join(libs, "geex-angular/src/delon/base");
    const { listSheet } = loadEditor(path.join(base, "../layout/list-export.ts"), {
      deepGet: createRequire(path.join(libs, "geex-angular/package.json"))("@delon/util").deepGet,
    });
    const old = { id: "m", title: "Old", revision: "v1", severity: "Info" };
    const fresh = { ...old, revision: "v2", title: "Latest" };
    const other = { id: "elsewhere", title: "Off-page", revision: "r" };
    let dialog, decision = "keep", writes = 0;
    const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
      ...fixture, viewChild: { required: () => () => ({}) },
      RoutedListComponent: class extends listBase(fixture) { fb = new fixture.FormBuilder(); },
      geex: { messaging: { loadMessages: async ({ id, skip }) => ({
        items: [skip ? other : fresh], totalCount: id ? 1 : 2,
      }) } },
    });
    const page = Object.assign(new MessagingAdminListPage(), {
      I18N: { ...geexI18nPacks["en-us"], Messaging: {} },
      mutation: { openForm: options => { dialog = options; }, pending: () => false,
        run: async () => { writes++; }, reviewChanges: async () => decision, confirmRefresh: async () => false },
      loading: fixture.signal(false), data: fixture.signal([old]), total: fixture.signal(2),
    });
    page.params.set({ pi: 1, ps: 1 });
    page.selection.check([other], [other]);
    page.selection.check([old], [old]);
    await page.checkDataChange();
    assert.equal(page.selection.isRejected([old]), true);
    assert.equal(page.selection.rows()[1], old);
    page["open" + action](old);
    if (action === "Edit") changeField(dialog.form.controls.text, "");
    assert.equal(dialog.form.valid, false);
    await dialog.watch.check(() => true);
    assert.equal(page.data()[0], old);
    assert.equal(dialog.review.required(), true);
    decision = "refresh";
    assert.equal(await dialog.review.refresh(), false);
    assert.equal(writes, 0);
    assert.equal(dialog.review.required(), false);
    assert.equal(page.data()[0], fresh);
    assert.equal(page.selection.isRejected([other]), true);
    assert.equal(page.selection.isRejected([old]), true);
    const sheet = listSheet(page.columns().slice(0, 1), page.selection.rows(), {});
    assert.deepEqual(structuredClone(sheet.slice(1)), [["Off-page"], ["Latest"]]);
  });
}

for (const action of ["Edit", "Send", "Revoke", "Delete"]) {
  test("Message " + action + " stops resubmitting a deleted message before its notification arrives", async () => {
    const fixture = editorFixture();
    const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), fixture);
    let dialog, writes = 0, reads = 0;
    const missing = async () => {
      writes++;
      throw { errors: [{ extensions: { code: "NotFound" } }] };
    };
    const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
      ...fixture, viewChild: { required: () => () => ({}) },
      RoutedListComponent: class extends listBase(fixture) { fb = new fixture.FormBuilder(); },
      geex: { messaging: {
        editMessage: missing, sendMessage: missing, deleteMessageDistributions: missing, deleteMessage: missing,
        loadMessages: async () => { reads++; return { items: [], totalCount: 0 }; },
      } },
    });
    const old = { id: "m", title: "Old", revision: "v1", severity: "Info" };
    const page = Object.assign(new MessagingAdminListPage(), {
      I18N: { ...geexI18nPacks["en-us"], Messaging: {} }, msgSrv: { error() {} },
      mutation: Object.assign(new GeexMutation(), {
        openForm: options => { dialog = options; }, confirmRefresh: async () => false,
      }),
    });
    page.data.set([old]);
    if (action === "Delete") {
      await page.remove(old);
      await page.remove(old);
      assert.equal(writes, 1);
      assert.equal(page.pageConflict.has(page.data()), true);
    } else {
      page["open" + action](old);
      if (action === "Edit") changeField(dialog.form.controls.text, "Mine");
      else changeField(dialog.form.controls.userIds, ["another"]);
      const draft = dialog.form.getRawValue();
      await dialog.submit();
      await dialog.submit();
      assert.equal(writes, 1);
      assert.equal(reads, 2);
      assert.deepEqual(dialog.form.getRawValue(), draft);
      assert.equal(dialog.review.required(), true);
    }
    assert.equal(page.data()[0], old);
  });
}

test("Message delivery conflict retains recipients until an explicit refresh and never sends automatically", async () => {
  const fixture = editorFixture();
  const { GeexListSelection } = loadEditor(path.join(libs, "geex-angular/src/delon/base/list-selection.ts"), fixture);
  let dialog, confirmed = false, fresh;
  const sends = [], reads = [];
  const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
    ...fixture, viewChild: { required: () => () => ({}) },
    RoutedListComponent: class { fb = new fixture.FormBuilder(); },
    geex: { messaging: {
      sendMessage: input => { sends.push(structuredClone(input)); return false; },
      loadMessages: async options => {
        reads.push(options.id);
        if (!fresh) throw Error("offline");
        return { items: [fresh], totalCount: 1 };
      },
    } },
  });
  const page = Object.assign(new MessagingAdminListPage(), {
    I18N: { ...geexI18nPacks["en-us"], Messaging: {} },
    mutation: {
      openForm: options => { dialog = options; }, run: execute => execute(),
      conflicted: true, reviewChanges: async () => confirmed ? "refresh" : "keep",
    },
    data: fixture.signal([{ id: "m", title: "Old", revision: "r1" }]),
    selection: new GeexListSelection(), total: () => 1,
    refresh: async () => false,
  });
  page.selection.check(page.data(), page.data());
  page.openSend(page.data()[0]);
  changeField(dialog.form.controls.userIds, ["u"]);
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(dialog.form.value.userIds, ["u"]);
  confirmed = true;
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(dialog.form.value.userIds, ["u"]);
  fresh = { id: "different", title: "Wrong", revision: "r2" };
  await dialog.submit();
  assert.deepEqual(dialog.form.value.userIds, ["u"]);
  fresh = { ...fresh, id: "m", title: "Corrected" };
  await dialog.submit();
  assert.deepEqual(reads, ["m", "m", "m", "m"]);
  assert.deepEqual(sends, [{ messageId: "m", revision: "r1", toUserIds: ["u"] }]);
  assert.equal(dialog.form.controls.userIds.value.length, 0);
  assert.equal(page.sending().title, "Corrected");
  assert.equal(page.data()[0].revision, "r2");
  assert.equal(page.selection.rows()[0].revision, "r2");
  confirmed = false;
  changeField(dialog.form.controls.userIds, ["b"]);
  await dialog.submit();
  assert.deepEqual(sends[1], { messageId: "m", revision: "r2", toUserIds: ["b"] });
});

function orgTreeFixture() {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const shared = editorFixture();
  const { ArrayService } = angular("@delon/util");
  const { runInInjectionContext, ViewEncapsulation } = angular("@angular/core");
  const tree = runInInjectionContext({ get: () => ({ merge: (_, defaults) => defaults }) }, () => new ArrayService());
  const { getData, toBool } = angular("@delon/form");
  return {
    ...shared, ...loadEditor(path.join(libs, "geex-extensions-identity/src/org-hierarchy.ts"), {}),
    ArrayService: tree, input: shared.signal, forwardRef: factory => factory, OrgTypeEnum: { Default: "Default" },
    getData, toBool, ViewEncapsulation, ControlUIWidget: class {},
  };
}

async function checkOrgOptions(file) {
  const shared = orgTreeFixture();
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { OrgTreeSelectWidget } = loadEditor(file, {
    ...shared, List: angular("linqts-camelcase").List, flatten: rows => rows.flat(),
    geex: { identity: { orgs: () => [] }, authentication: { user: () => ({ id: "editor" }) } },
  }, ["array", "misc"].map(name => path.join(libs, "geex-angular/src/extensions", name + ".extension.ts")));
  async function initialize(codes, { multiple = false, schema = {}, value, filter = () => true } = {}) {
    const data = codes.map(code => ({ code, name: code, orgType: "Default" }));
    const widget = new OrgTreeSelectWidget();
    // Delon runs outside the widget VM. Return its nodes in the realm with Geex array extensions.
    const WidgetArray = widget.nodes.constructor;
    const tree = { arrToTreeNode: (...args) => WidgetArray.from(shared.ArrayService.arrToTreeNode(...args)) };
    Object.assign(widget, {
      ui: { multiple, filter, options: () => data },
      schema: { type: "string", ...schema }, value,
      injector: { get: () => tree },
      setValue(value) { this.value = value; },
    });
    await widget.ngOnInit();
    assert.equal(widget.schema.enum, undefined, "Tree nodes must not constrain the serialized organization codes.");
    return widget;
  }
  for (const codes of [[], ["HQ"], ["HQ", "HQ.A.B"]]) {
    const widget = await initialize(codes, { multiple: true, schema: { default: [] } });
    assert.deepEqual(widget.schema.default, []);
    widget.reset(codes);
    assert.deepEqual(widget.value, codes);
    assert.deepEqual(Array.from(widget.nodes, node => node.key), codes.slice(0, 1));
    if (codes.length) assert.deepEqual(Array.from(widget.nodes[0].children, node => node.key), codes.slice(1));
  }
  assert.equal(Object.hasOwn((await initialize([])).schema, "default"), false);
  assert.equal(Object.hasOwn((await initialize(["HQ"], { filter: () => false })).schema, "default"), false);
  assert.deepEqual(Array.from((await initialize([], { multiple: true })).schema.default), []);
  assert.deepEqual(Array.from((await initialize(["HQ.B", "HQ"], { multiple: true })).schema.default), ["HQ", "HQ.B"]);
  assert.equal((await initialize(["HQ.B", "HQ"])).schema.default, "HQ");
  assert.equal((await initialize([], { schema: { default: "known" } })).schema.default, "known");
  const existing = await initialize(["HQ"], { value: "existing" });
  assert.equal(existing.value, "existing");
  assert.equal(Object.hasOwn(existing.schema, "default"), false);
}

test("empty and populated organization trees keep the form schema valid on reset", () =>
  checkOrgOptions(path.join(templates, "identity/widgets/org-tree/org-tree-select.widget.ts")));

function checkOrgBranch(file) {
  const rows = ["HQ.A.B", "HQ", "HQ2.A", "HQ.A.B.C", "HQ.X.Y"].map(code => ({
    code, id: code + "-id", orgType: "Default", name: code,
  }));
  const { OrgTreeSelectComponent } = loadEditor(file, {
    ...orgTreeFixture(),
    geex: { identity: { orgs: () => [...rows, { ...rows[0], code: "HQ.A", tenantCode: "foreign" }] } },
  });
  const picker = new OrgTreeSelectComponent();
  const changes = [];
  picker.registerOnChange(value => changes.push(Array.from(value)));
  picker.select(["HQ"]);
  picker.select(["HQ.A.B"]);
  picker.select([]);
  assert.deepEqual(changes, [["HQ", "HQ.A.B", "HQ.A.B.C", "HQ.X.Y"], ["HQ.A.B", "HQ.A.B.C"], []]);
  const roots = picker.nodes();
  assert.deepEqual(Array.from(roots, node => node.key), ["HQ", "HQ2.A"]);
  assert.deepEqual(roots[0].children.map(node => node.key), ["HQ.A.B", "HQ.X.Y"]);
  assert.equal(roots[0].children[0].children[0].key, "HQ.A.B.C");
}

test("organization branch selection includes visible descendants across missing levels", () =>
  checkOrgBranch(path.join(templates, "identity/widgets/org-tree/org-tree-select.component.ts")));

async function checkUserCreation(file, createOnly = false) {
  const shared = editorFixture();
  const calls = [];
  const props = new Map();
  const sf = Object.assign(Object.create(shared.SFComponent.prototype), {
    _valid: true, validator: () => true,
    rootProperty: { searchProperty: key => props.get(key) },
  });
  for (const key of ["/username", "/password", "/email"]) {
    props.set(key, { schema: {}, widget: { detectChanges() {} }, resetValue(value) { sf.value[key.slice(1)] = value; } });
  }
  let render;
  const { UserEditPage } = loadEditor(file, {
    ...shared, afterNextRender: fn => { render = fn; },
    OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } }, createUser: "createUser", editUser: "editUser", passwordDigest: () => "digest",
  });
  const page = new UserEditPage();
  page.sf = sf;
  if (createOnly) page.can = key => key === "identity_mutation_createUser";
  page.apollo = { query: ({ variables }) => {
    if (variables.id) {
      assert.equal(variables.id, "u1");
      return { firstValuePromise: async () => ({ data: { users: { items: [{ id: "u1", revision: "committed" }] } } }) };
    }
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
  page.userChanged();
  assert.equal(page.dirty, true);
  sf.value.password = "";
  page.userChanged();
  assert.equal(page.dirty, true);
  Object.assign(sf.value, { username: "operator", password: "example", roleIds: ["r1"], email: "before@example.com" });
  const avatar = page.schema.properties.avatarFileId.ui;
  for (const status of ["uploading", "error", "uploading"]) {
    const file = { uid: "pending", status };
    avatar.change?.({ type: status === "error" ? "error" : "start", file, fileList: [file] });
    result = { promise: Promise.resolve(undefined) };
    await submitEditor(page);
    assert.equal(calls.length, 0, "avatar " + status + " blocks saving even when SF is valid");
    assert.equal(page.dirty, true);
  }
  avatar.change?.({ type: "removed", file: { uid: "pending", status: "removed" }, fileList: [] });
  result = Promise.withResolvers();
  const failed = submitEditor(page);
  assert.equal(page.saving, true);
  await submitEditor(page);
  assert.equal(calls.length, 1);
  result.resolve(undefined);
  await failed;
  assert.equal(page.saving, false);
  assert.equal(sf.value.password, "example");
  assert.equal(page.dirty, true);
  result = Promise.withResolvers();
  const saved = submitEditor(page);
  assert.equal(page.canEditRecord, !createOnly);
  const closed = [];
  page.tabs = { closeCurrent: options => closed.push(options) };
  page.router.url = "/identity/role";
  result.resolve({ createUser: { id: "u1", revision: "" } });
  await saved;
  assert.equal(page.dirty, false);
  assert.equal(closed.length, 1);
  assert.equal(closed[0].source, page.route);
  assert.equal(page.id(), "u1");
  assert.equal(sf.value.password, undefined);
  assert.equal("password" in page.entityForm.value.fields, false);
  if (createOnly) {
    await submitEditor(page);
    assert.equal(calls.length, 2, "no edit-only handover read or duplicate create");
    return;
  }
  assert.equal(page.title(), "operator");
  assert.equal(page.createOrEditRequest().username, "operator");
  assert.equal(page.schema.properties.username.readOnly, true);
  assert.deepEqual([...page.schema.required], ["username"]);
  assert.equal(page.createOrEditRequest().password, undefined);
  assert.equal(page.handover().length, 0);
  assert.deepEqual(calls[2], { handover: "u1" });
  sf._item = { ...page.createOrEditRequest() };
  assert.equal(sf.value.email, "before@example.com");
  sf.value.email = "after@example.com";
  page.userChanged();
  assert.equal(page.dirty, true);
  const retry = { uid: "retry", status: "error" };
  avatar.change({ type: "error", file: retry, fileList: [retry] });
  result = { promise: Promise.resolve(undefined) };
  await submitEditor(page);
  assert.equal(calls.length, 3, "a failed replacement cannot save the previous avatar");
  retry.status = "uploading";
  avatar.change({ type: "start", file: retry, fileList: [retry] });
  await submitEditor(page);
  assert.equal(calls.length, 3);
  retry.status = "done";
  sf.value.avatarFileId = ["new-avatar"];
  avatar.change({ type: "success", file: retry, fileList: [retry] });
  result = Promise.withResolvers();
  const update = submitEditor(page);
  result.resolve({ editUser: { id: "u1" } });
  await update;
  assert.deepEqual(JSON.parse(JSON.stringify(calls[3])), { operation: "editUser", request: { id: "u1", revision: "committed", email: "after@example.com", avatarFileId: "new-avatar" } });
  assert.equal(page.dirty, false);
}

test("user creation without edit access closes the original tab without querying the new account", () =>
  checkUserCreation(path.join(templates, "identity/pages/user/edit.page.ts"), true));

test("user creation prevents duplicate requests, preserves failed input and uses the created ID on retry", () =>
  checkUserCreation(path.join(templates, "identity/pages/user/edit.page.ts")));

async function checkTransferSelection(file) {
  let enabled = true;
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { firstValueFrom, of } = angular("rxjs");
  const { UserListPage } = loadEditor(file, {
    ...editorFixture(), RoutedListComponent: class {}, MemberTransferModalComponent: {}, firstValueFrom,
    geex: { multiTenant: { enabled: () => enabled } },
  });
  for (const [codes, allowed] of [[[null, "", undefined], true], [["blue", "blue"], true],
    [[undefined, "blue"], false], [["red", "blue"], false]]) {
    const members = codes.map(tenantCode => ({ tenantCode }));
    const events = [];
    const page = Object.assign(Object.create(UserListPage.prototype), {
      I18N: { Identity: { user: { transferTenant: "wrong tenant", transferSeparate: "separate" } } }, selectedData: () => members,
      msgSrv: { warning: message => events.push(message) },
      modal: { createStatic: (_, data) => { events.push(data.members); return of(false); } },
    });
    await page.transfer();
    assert.deepEqual(events, [allowed ? members : "wrong tenant"], file + " " + JSON.stringify(codes));
    enabled = false;
    events.length = 0;
    await page.transfer();
    assert.deepEqual(events, [allowed ? members : "separate"]);
    enabled = true;
  }
}

async function checkTransferOrganizations(file) {
  const { MemberTransferModalComponent } = loadEditor(file, {
    ...editorFixture(), GEEX_I18N: { Identity: { user: {} } }, Input: () => () => {},
    ModalComponentBase: class { watchChanges() {} configureForm() {} }, orgsCache: "orgsCache",
  });
  const orgs = [{ id: "s", code: "first", tenantCode: "" }, { id: "t", code: "second", tenantCode: null },
    { code: "third" }, { code: "other", tenantCode: "blue" }];
  for (const tenantCode of [undefined, null, "", "blue"]) {
    const page = new MemberTransferModalComponent();
    const source = tenantCode ? "other" : "first";
    page.members = [{ tenantCode, orgCodes: [source] }];
    page.apollo = { query: ({ query, fetchPolicy }) => {
      assert.equal(query, "orgsCache");
      assert.equal(fetchPolicy, "no-cache");
      return { firstValuePromise: async () => ({ data: { orgsCache: orgs } }) };
    } };
    await page.ngOnInit();
    assert.deepEqual(Array.from(page.orgs, org => org.code), tenantCode ? ["other"] : ["first", "second", "third"], file);
    assert.equal(page.source, source);
    if (tenantCode) continue;
    page.members[0].id = "u";
    page.target = "second";
    const requests = [];
    page.mutation = { pending: () => false, run: async (_, { request }) => { requests.push(request); return false; } };
    page.apollo = { query: ({ variables }) => {
      requests.push(variables.request);
      return { firstValuePromise: async () => ({ data: { previewOrganizationMemberTransfer: [{ userId: "u", revision: "from-preview" }] } }) };
    } };
    await page.preview();
    page.orgs[1] = { ...page.orgs[1], id: "replacement" };
    await page.submit();
    await page.submit();
    assert.equal(requests.length, 2);
    assert.deepEqual(structuredClone(requests[0]), { userIds: ["u"], sourceOrgCode: "first", sourceOrgId: "s", targetOrgCode: "second", targetOrgId: "t" });
    assert.deepEqual(structuredClone(requests[1]), {
      members: [{ id: "u", revision: "from-preview" }], sourceOrgCode: "first", sourceOrgId: "s", targetOrgCode: "second", targetOrgId: "t",
    });
  }
}

test("member transfer accepts legacy host values and rejects mixed tenants", () =>
  checkTransferSelection(path.join(templates, "identity/pages/user/list.page.ts")));
test("member transfer offers only organizations from the selected tenant using the selector query", () =>
  checkTransferOrganizations(path.join(templates, "identity/components/modals/member-transfer-modal.component.ts")));

async function checkRoleRename(file) {
  const fixture = editorFixture();
  const { RoleEditComponent } = loadEditor(file, {
    ...fixture, AuthorizeTargetType: { Role: "role" }, updateRole: "rename", authorize: "authorize",
  }, [path.join(libs, "geex-angular/src/extensions/array.extension.ts")]);
  const page = new RoleEditComponent();
  page.params.set({ id: "r1" });
  const role = { id: "r1", revision: "seen", name: "Before", isEnabled: true, permissions: ["Read"] };
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { roles: { items: [role] } } }) }) };
  await page.onRouted(page.params());
  const operations = [], refreshed = [];
  page.lists = { originKey: "/roles", saved: { next: key => refreshed.push(key) } };
  page.beforeOnRouted();
  page.confirmPermissions = async () => ({ permissionRevision: "p1" });
  page.mutation = { run: async (op, args) => {
    operations.push({ op, args });
    if (operations.length === 2) return { updateRole: { id: "r1", name: "After", isEnabled: true } };
    if (op === "authorize") return { authorize: true };
  } };
  changeField(page.entityForm.controls.name, "After");
  changeField(page.entityForm.controls.permissions, ["Read", "Write"]);
  await submitEditor(page);
  assert.equal(page.title(), "Before");
  assert.equal(page.entity.name, "Before");
  assert.deepEqual([...page.entity.permissions], ["Read"]);
  assert.equal(page.dirty, true);
  assert.deepEqual(refreshed, []);
  await submitEditor(page);
  assert.equal(page.title(), "After");
  assert.equal(page.dirty, false);
  assert.deepEqual(operations.map(x => x.op), ["rename", "rename"]);
  assert.deepEqual(operations[1], operations[0]);
  assert.deepEqual([...operations[1].args.request.allowedPermissions], ["Read", "Write"]);
  assert.equal(operations[1].args.request.permissionRevision, "p1");
  assert.equal(operations[1].args.request.revision, "seen");
  assert.deepEqual(refreshed, ["/roles"]);
  changeField(page.entityForm.controls.permissions, []);
  await submitEditor(page);
  assert.equal(operations[2].op, "authorize");
  assert.deepEqual([...operations[2].args.request.allowedPermissions], []);
  assert.equal(page.dirty, false);
}

test("failed role save retains name and permission edits for an atomic retry", () =>
  checkRoleRename(path.join(templates, "identity/pages/role/edit.page.ts")));

test("creating a role with grants retries both in one request", async () => {
  const fixture = editorFixture();
  const { RoleEditComponent } = loadEditor(path.join(templates, "identity/pages/role/edit.page.ts"), {
    ...fixture, AuthorizeTargetType: { Role: "role" }, createRole: "create", authorize: "authorize",
  }, [path.join(libs, "geex-angular/src/extensions/array.extension.ts")]);
  const page = new RoleEditComponent();
  await page.onRouted(page.params());
  changeField(page.entityForm.controls.name, "Operator");
  changeField(page.entityForm.controls.permissions, ["Read"]);
  page.confirmPermissions = async () => ({ permissionRevision: null });
  const operations = [];
  page.mutation = { run: async (op, args) => {
    operations.push({ op, args });
    if (operations.length === 2) return { createRole: { id: "r1", code: "Operator", name: "Operator", isEnabled: true, revision: "", permissions: ["Read"] } };
  } };
  await submitEditor(page);
  assert.equal(page.entity, undefined);
  assert.equal(page.entityForm.getChanges().name, "Operator");
  assert.equal(page.dirty, true);
  await submitEditor(page);
  assert.deepEqual(operations.map(x => x.op), ["create", "create"]);
  assert.deepEqual(operations[1], operations[0]);
  assert.deepEqual([...operations[1].args.request.allowedPermissions], ["Read"]);
  assert.equal(page.entity.id, "r1");
  assert.equal(operations[1].args.request.roleCode, "Operator");
  assert.equal(page.entityForm.controls.code.value, "Operator");
  assert.equal(page.dirty, false);
});

const approvalOperations = separateOperations(parse(read(path.join(templates, "approval-flows/graphql/operations.gql"))));
const approvalReader = loadEditor(path.join(templates, "approval-flows/pages/inbox/read-approval-flow.ts"), approvalOperations);

test("Background job history opens the next page, retries errors and ignores late results after switching jobs", async () => {
  const requests = [], fixture = editorFixture();
  const file = path.join(templates, "background-job/pages/job-state-list.page");
  const { BackgroundJobListPage } = loadEditor(file + ".ts", {
    ...fixture, RoutedListComponent: class { I18N = { BackgroundJob: {}, Common: { action: {} } }; },
    geex: { backgroundJob: { loadJobHistory: options => {
      const request = Promise.withResolvers();
      requests.push({ ...options, ...request });
      return request.promise;
    } } },
  });
  const page = new BackgroundJobListPage();
  const open = page.columns().at(-1).buttons[0].click;
  const job = { id: "one", jobName: "test", executionHistories: { items: Array(10).fill({ isSuccess: true }), totalCount: 11 } };
  const initial = open(job);
  assert.equal(requests.length, 1, "Opening a history must load the current page independently of the list");
  assert.equal(requests[0].id, job.id);
  assert.equal(requests[0].skip, 0);
  assert.equal(requests[0].take, 10);
  requests[0].resolve(job.executionHistories);
  await initial;
  assert.equal(page.history().totalCount, 11);
  assert.match(read(file + ".html"), /\(nzPageIndexChange\)="loadHistory\(\$event\)"/);
  const next = page.loadHistory(2);
  assert.equal(requests[1].skip, 10);
  requests[1].reject(Error("offline"));
  await next;
  assert.equal(page.historyFailed(), true);
  const retry = page.loadHistory(page.historyPage());
  assert.equal(requests[2].skip, 10);
  requests[2].resolve({ items: [{ isSuccess: false, message: "First run failed" }], totalCount: 11 });
  await retry;
  assert.equal(page.historyFailed(), false);
  assert.equal(page.history().items[0].message, "First run failed");
  const late = page.loadHistory(1);
  page.closeHistory();
  const other = open({ id: "two", jobName: "other" });
  requests[4].resolve({ items: [], totalCount: 0 });
  await other;
  requests[3].resolve(job.executionHistories);
  await late;
  assert.equal(page.historyJob().id, "two");
  assert.equal(page.history().totalCount, 0);
  assert.equal(page.historyPage(), 1);
  assert.equal(page.historyLoading(), false);
});

function approvalEditor(dir, id, identity = { orgs: () => [], init: async () => {} }) {
  const fixture = editorFixture();
  const inbox = dir === "inbox";
  const { createApprovalFlowNodeGroup } = loadEditor(path.join(templates,
    "approval-flows/components/nodes-editor/approval-flow-nodes-editor.component.ts"), { ...fixture, Input: () => () => {} });
  const editor = path.join(templates, "approval-flows/pages", dir, "edit.page");
  const classes = loadEditor(editor + ".ts", {
    ...fixture, ...approvalReader, geex: { identity }, cleanFields: fields => fields, GEEX_I18N: { ApprovalFlows: { detail: {} } },
    ActivatedRoute: { snapshot: { paramMap: { get: () => id } } },
    approvalFlowTags: "tags", approvalFlowTemplateById: "template",
    createApprovalFlowNodeGroup: (mode, node, index) => node ? createApprovalFlowNodeGroup(mode, node, index)
      : new fixture.FormGroup({ name: new fixture.FormControl("step") }),
  });
  const page = new classes[inbox ? "InboxEditPage" : "ApprovalFlowTemplateEditPage"]();
  page.params.set({ id });
  page.I18N.ApprovalFlows.detail = {};
  page.msgSrv = { success() {}, error() {} };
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
  page.layout = () => ({ form: () => page.form, saving: () => false });
  return { page, visible, disabled: () => input("disabled") || !page.form.valid, loading: () => input("loading") };
}

for (const [scenario, dir, id] of [["new template", "edit", null], ["existing template", "edit", "t1"], ["inbox", "inbox", "a1"]]) {
  test(scenario + " keeps approval fields hidden until all queries and form setup finish", async () => {
    const { page, visible, disabled, loading } = approvalEditor(dir, id);
    const tags = Promise.withResolvers(), detail = Promise.withResolvers(), requested = Promise.withResolvers();
    page.apollo = { query: ({ query }) => ({ firstValuePromise() {
      if (query === "tags") return tags.promise;
      requested.resolve();
      return detail.promise;
    } }) };
    const opening = page.onRouted(page.params());
    assert.equal(loading(), true);
    const shownEarly = visible();
    if (shownEarly) page.form.controls.name.setValue("Early input");
    assert.equal(disabled(), true);
    assert.equal(page.form.pristine, true);
    tags.resolve({ data: { approvalFlowTags: ["staff"] } });
    let shownBeforeDetails = false;
    if (id) {
      await requested.promise;
      shownBeforeDetails = visible();
      const record = { id, revision: "v1", name: "Persisted", description: "Details", nodes: [], tags: [], formFields: [], canEdit: true, canEditForm: true };
      detail.resolve({ data: { [dir === "edit" ? "approvalFlowTemplateById" : "approvalFlowById"]: record } });
    }
    await opening;
    assert.equal(loading(), false);
    assert.equal(shownBeforeDetails, false, "Fields exposed while details were pending");
    assert.equal(shownEarly, false, "Fields exposed before form setup");
    assert.equal(visible(), true);
    assert.equal(page.form.controls.name.value, id ? "Persisted" : "");
    assert.equal(page.dirty, false);
    page.form.patchValue({ name: "Typed", description: "New input" });
    page.form.markAsDirty();
    assert.equal(disabled(), false);
    assert.equal(page.dirty, true);
  });
}

for (const dir of ["edit", "inbox"]) {
  test(dir + " keeps approval fields hidden and allows returning after a load failure", async () => {
    const { page, visible, disabled, loading } = approvalEditor(dir, "a1");
    const html = read(path.join(templates, "approval-flows/pages", dir, "edit.page.html"));
    assert.match(html, /geex-edit-load-error[^>]+\(retry\)=/);
    const closed = [];
    page.tabs = { closeCurrent: async options => closed.push(options) };
    page.apollo = { query: () => ({ firstValuePromise: async () => { throw new Error("offline"); } }) };
    await page.onRouted(page.params());
    assert.equal(loading(), false);
    assert.equal(page.form.pristine, true);
    assert.equal(visible(), false);
    assert.equal(disabled(), true);
    await page.close();
    assert.equal(closed[0].source, page.route);
    assert.equal(closed[0].fallbackUrl, dir === "edit" ? "/approval-flows" : "/approval-flows/inbox/a1");
  });
}

test("a template creation receipt belongs to its original route even when the form is reused", async () => {
  const { page } = approvalEditor("edit", null);
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowTags: [] } }) }) };
  await page.onRouted(page.params());
  page.form.patchValue({ name: "Submitted", description: "Approval" });
  const first = page.params(), result = Promise.withResolvers();
  let submitted;
  page.mutation = { run: (...args) => { submitted = args; return result.promise; } };
  const saving = page.save();
  assert.equal(submitted.length, 3);
  assert.equal(submitted[1].request.name, "Submitted");
  page.params.set({ id: null });
  await page.onRouted(page.params());
  assert.notEqual(page.params(), first);
  result.resolve({ createApprovalFlowTemplate: { id: "old", nodes: [] } });
  assert.equal(await saving, false);
  assert.equal(page.id, null);
  assert.equal(page.form.controls.name.value, "");
});

test("approval editors lock until the confirmed name is displayed", async () => {
  for (const dir of ["edit", "inbox"]) {
    const { page } = approvalEditor(dir, dir === "edit" ? null : "a1");
    const flow = { id: "a1", revision: "first", name: "Initial", description: "Approval", nodes: [], canEdit: true, canEditForm: true };
    page.apollo = { query: () => ({
      firstValuePromise: async () => ({ data: { approvalFlowTags: [], approvalFlowById: flow } }),
    }) };
    await page.onRouted(page.params());
    page.form.controls.description.setValue("Approval");
    changeField(page.form.controls.name, "Submitted");
    const result = Promise.withResolvers();
    page.mutation = { run: () => result.promise };
    const saving = submitEditor(page);
    assert.equal(page.saving, true);
    await submitEditor(page);
    result.resolve(dir === "edit" ? { createApprovalFlowTemplate: { id: "a1", nodes: [] } } : { editApprovalFlow: { id: "a1" } });
    await saving;
    assert.equal(dir === "edit" ? page.recordName : page.flow.name, "Submitted");
    assert.equal(page.saving, false);
    assert.equal(page.dirty, false);
  }
});

for (const kind of ["start", "inbox"]) {
  test("Approval " + kind + " keeps draft and attachments through rejected, failed and late conflict reads", async () => {
    const start = kind === "start";
    const file = path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts");
    const fixture = editorFixture();
    const { StartApprovalFlowComponent } = loadEditor(file, {
      ...fixture, ...approvalOperations, Injectable: () => type => type,
      GeexMutation: class { pending = () => false; },
      GEEX_I18N: geexI18nPacks["en-us"], NZ_MODAL_DATA: {}, cleanValues: values => values,
    });
    const inbox = start ? undefined : approvalEditor("inbox", "t");
    const files = [{ key: "attachment", values: ["saved-blob"] }];
    const page = start ? Object.assign(new StartApprovalFlowComponent(), {
      selectedId: "t", cdr: { markForCheck() {} }, message: { error() {}, warning() {} },
      dynamicForm: { filesReady: () => true, validate: () => true, readValues: () => files },
    }) : inbox.page;
    const writes = [], reads = [];
    let accept = false, mode = "normal";
    const original = { id: "t", name: "First", description: "Config", revision: "old", canEdit: true, canEditForm: true,
      formFields: [{ key: "attachment", type: "File" }],
      nodes: [{ id: "n", name: "Step", index: 0, auditUserId: "alice", carbonCopyUserIds: [], formFields: [] }] };
    const latest = { ...original, name: "Second", revision: "new", nodes: [{ ...original.nodes[0], id: "replacement", auditUserId: "bob" }] };
    const hold = Promise.withResolvers(), reading = Promise.withResolvers();
    const detail = value => ({ data: { [start ? "approvalFlowTemplateById" : "approvalFlowById"]: value } });
    page.apollo = { query: options => ({ firstValuePromise: async () => {
      reads.push([options.variables?.id, options.fetchPolicy, options.errorPolicy]);
      if (mode === "offline") throw Error("offline");
      if (mode === "wrong") return detail({ ...latest, id: "another" });
      if (mode === "partial") return detail({ ...latest, nodes: undefined });
      if (mode === "hold") { reading.resolve(); return hold.promise; }
      return detail(structuredClone(original));
    } }) };
    page.mutation = {
      pending: () => false, conflicted: true, confirmRefresh: async () => accept,
      run: async (_, { request }) => {
        writes.push(request);
        if (start) page.mutation.unregisteredRequestNo = request.requestNo;
      },
    };
    if (start) {
      await page.next();
      page.draft.values = files;
      page.draft.auditors[0] = "selected-by-user";
    } else await page.onRouted(page.params());
    const save = () => start ? (page.templateIssue === "unavailable" ? page.refreshDraft() : page.submit()) : page.save();
    changeField(page.form.controls.name, "Local");
    function checkDraft() {
      assert.equal(start ? page.step === 1 : inbox.visible(), true);
      assert.equal(page.form.controls.name.value, "Local");
      assert.equal(page.form.dirty, true);
      assert.equal((start ? page.selected : page.flow).revision, "old");
      if (start) {
        assert.deepEqual(page.draft.values, files);
        assert.equal(page.draft.auditors[0], "selected-by-user");
      }
      assert.equal(writes.length, 1);
    }
    await save();
    checkDraft();
    assert.equal(reads.length, 1);
    accept = true;
    for (mode of ["offline", "wrong", "partial"]) {
      await save();
      checkDraft();
    }
    mode = "hold";
    const retry = save();
    await reading.promise;
    await save();
    checkDraft();
    assert.equal(reads.length, 5);
    for (const read of reads) assert.deepEqual(read, ["t", "no-cache", "none"]);
    hold.resolve(detail(latest));
    await retry;
    assert.equal(writes.length, 1);
    assert.equal(page.form.controls.name.value, "Second");
    assert.equal((start ? page.selected : page.flow).revision, "new");
    assert.equal(page.form.pristine, true);
    if (start) {
      assert.equal(page.draft.values.length, 0);
      assert.equal(page.draft.auditors[0], "bob");
      assert.match(read(file), /mutation.refreshData/);
    } else assert.match(read(path.join(templates, "approval-flows/pages/inbox/edit.page.html")), /\[conflict\]="editConflict"/);
  });
}

test("Approval start revalidates the linked record and the template as one confirmed read", async () => {
  const fixture = editorFixture();
  const template = { id: "t", name: "Review", revision: "one", formFields: [], nodes: [
    { id: "A", name: "First", auditUserId: "anna", formFields: [] },
  ] };
  let current, accept = false;
  const writes = [];
  const context = { entityType: "ExampleEntity", entityId: "order", entityRevision: "reviewed", entityName: "Sale",
    readEntity: async () => current };
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates,
    "approval-flows/components/start-flow/start-flow.component.ts"), {
    ...fixture, ...approvalOperations, Injectable: () => type => type,
    GEEX_I18N: geexI18nPacks["en-us"], NZ_MODAL_DATA: context, cleanValues: values => values,
  });
  const page = Object.assign(new StartApprovalFlowComponent(), {
    selectedId: template.id, message: { error() {} }, cdr: { markForCheck() {} },
    dynamicForm: { filesReady: () => true, validate: () => true, readValues: () => [] },
    apollo: { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowTemplateById: structuredClone(template) } }) }) },
    mutation: { pending: () => false, conflicted: true, confirmRefresh: async () => accept,
      run: async (_, { request }) => { writes.push(request); } },
  });
  await page.next();
  changeField(page.form.controls.name, "Draft");
  await page.submit();
  assert.equal(writes[0].associatedEntityRevision, "reviewed");
  accept = true;
  current = { id: "other", revision: "v2", name: "Other" };
  await page.submit();
  assert.equal(page.form.controls.name.value, "Draft");
  current = { id: "order", revision: "v3", name: "Updated" };
  await page.submit();
  assert.equal(writes.length, 1);
  assert.equal(page.form.controls.name.value, "Review - Updated");
  accept = false;
  await page.submit();
  assert.equal(writes[1].associatedEntityRevision, "v3");
  assert.equal(writes[1].associatedEntityId, "order");
});

test("Approval start keeps drafts tied to the reviewed template and submits stable node IDs", async () => {
  const fixture = editorFixture();
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates,
    "approval-flows/components/start-flow/start-flow.component.ts"), {
    ...fixture, ...approvalOperations, Injectable: () => type => type,
    GEEX_I18N: geexI18nPacks["en-us"], NZ_MODAL_DATA: {}, cleanValues: values => values,
  });
  const template = { id: "t", name: "Initial", revision: "one", formFields: [], nodes: [
    { id: "A", name: "First", auditUserId: "anna", formFields: [] }, { id: "B", name: "Second", auditUserId: "bill", formFields: [] },
  ] };
  const requests = [];
  let discard = false;
  const page = Object.assign(new StartApprovalFlowComponent(), {
    selectedId: template.id, cdr: { markForCheck() {} }, saving: () => false,
    dynamicForm: { filesReady: () => true, validate: () => true, readValues: () => [] },
    apollo: { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowTemplateById: structuredClone(template) } }) }) },
    mutation: { confirmRefresh: async () => discard, run: async (_, { request }) => {
      requests.push(request);
      return { createApprovalFlow: { id: "f", name: request.name } };
    } },
  });
  await page.next();
  page.draft.auditors[0] = "override";
  page.back();
  await page.next();
  assert.equal(page.draft.auditors[0], "override");
  page.back();
  template.revision = "two";
  template.nodes.reverse();
  await page.next();
  assert.equal(page.step, 0);
  assert.equal(page.draft.auditors[0], "override");
  discard = true;
  await page.next();
  assert.deepEqual(Array.from(page.draft.auditors), ["bill", "anna"]);
  await page.submit();
  assert.equal(requests[0].templateRevision, "two");
  assert.deepEqual(Array.from(requests[0].nodes, n => [n.id, n.auditUserId]), [["B", "bill"], ["A", "anna"]]);
});

for (const during of ["clean", "draft", "saving", "another route"]) {
  test("Approval template reuses a notification detail while loading tags / " + during, async () => {
    const { page } = approvalEditor("edit", "t1");
    const reads = [], tags = Promise.withResolvers(), started = Promise.withResolvers();
    let hold = false, saving = false, prompts = 0;
    let item = { id: "t1", name: "First", description: "Review", tags: [], formFields: [], revision: "v1", nodes: [] };
    page.apollo = { query: ({ query, variables, fetchPolicy, errorPolicy }) => ({ firstValuePromise: async () => {
      assert.deepEqual([fetchPolicy, errorPolicy], ["no-cache", "none"]);
      reads.push(query);
      if (query === "tags") {
        if (hold) { started.resolve(); await tags.promise; }
        return { data: { approvalFlowTags: [item.name] } };
      }
      assert.equal(variables.id, "t1");
      return { data: { approvalFlowTemplateById: item } };
    } }) };
    page.mutation = { pending: () => saving, confirmRefresh: async () => ++prompts > 1 };
    await page.onRouted(page.params());
    reads.length = 0;
    await page.checkDataChange();
    assert.deepEqual(reads, ["template"]);
    reads.length = 0;
    item = { ...item, name: "Remote", revision: "v2" };
    hold = true;
    const checking = page.checkDataChange();
    await started.promise;
    if (during === "draft") changeField(page.form.controls.name, "Draft");
    if (during === "saving") saving = true;
    if (during === "another route") page.params.set({ id: "t2" });
    tags.resolve();
    await checking;
    assert.deepEqual(reads, ["template", "tags"]);
    assert.equal(page.form.controls.name.value, during === "clean" ? "Remote" : during === "draft" ? "Draft" : "First");
    assert.equal(page.tags[0], during === "clean" ? "Remote" : "First");
    assert.equal(prompts, during === "draft" ? 1 : 0);
    if (during === "draft") {
      item = { ...item, name: "Latest", revision: "v3" };
      assert.equal(await page.save(), false);
      assert.equal(page.form.controls.name.value, "Latest");
      assert.equal(page.dirty, false);
    }
  });
}

for (const failed of ["tags", "organization"]) {
  test("Approval template protects a confirmed version change through unavailable " + failed, async () => {
    const started = Promise.withResolvers(), resume = Promise.withResolvers();
    let offline, confirm = false, options = [];
    const writes = [], errors = [];
    const wait = async () => { started.resolve(); await resume.promise; throw new Error("offline"); };
    const { page } = approvalEditor("edit", "t1", {
      orgs: () => options,
      init: async () => {
        if (offline === "organization") return wait();
        options = [{ id: "org", code: "HQ" }];
      },
    });
    let item = { id: "t1", name: "First", description: "Review", tags: [], formFields: [], revision: "v1", nodes: [] };
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
      if (query === "template" && offline === "detail") throw new Error("offline");
      if (query === offline) return wait();
      return { data: { approvalFlowTemplateById: item, approvalFlowTags: [item.name] } };
    } }) };
    page.msgSrv.error = message => errors.push(message);
    page.mutation = { pending: () => false, confirmRefresh: async () => confirm,
      run: async (_, { request }) => { writes.push(request.revision); } };
    await page.onRouted(page.params());
    offline = "detail";
    await assert.rejects(page.checkDataChange(), /offline/);
    assert.equal(page.editConflict.has(page.form), false);
    offline = failed;
    item = { ...item, name: "Second", revision: "v2", orgCode: "HQ" };
    const checking = page.checkDataChange();
    await started.promise;
    changeField(page.form.controls.name, "Draft");
    await page.save();
    resume.resolve();
    await checking;
    assert.equal(errors.length, 1);
    assert.equal(page.editConflict.has(page.form), true);
    await page.save();
    assert.equal(page.form.controls.name.value, "Draft");
    assert.equal(page.tags[0], "First");
    assert.deepEqual(writes, []);
    offline = undefined;
    confirm = true;
    item = { ...item, revision: "" };
    await page.save();
    assert.equal(page.editConflict.has(page.form), true);
    assert.equal(page.form.controls.name.value, "Draft");
    assert.equal(errors.length, 2);
    item = { ...item, revision: "v3", name: "Latest" };
    await page.save();
    assert.equal(page.form.controls.name.value, "Latest");
    assert.equal(page.tags[0], "Latest");
    assert.equal(page.form.controls.organization.value.id, "org");
    assert.equal(page.editConflict.has(page.form), false);
    assert.deepEqual(writes, []);
    if (failed === "tags") {
      let active = true;
      item = { ...item, revision: "v4" };
      page.apollo.query = ({ query }) => ({ firstValuePromise: async () => {
        if (query === "tags") { active = false; throw new Error("late failure"); }
        return { data: { approvalFlowTemplateById: item } };
      } });
      await page.checkDataChange(() => active);
      assert.equal(errors.length, 2);
    }
  });
}

test("Approval template leaves a missing initial target but retains a draft when a refresh finds it missing", async () => {
  for (const initial of [true, false]) {
    const { page } = approvalEditor("edit", "t1");
    let closes = 0;
    let item = initial ? null : { id: "t1", name: "First", description: "Review", tags: [], formFields: [], revision: "v1", nodes: [] };
    page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowTags: [], approvalFlowTemplateById: item } }) }) };
    page.tabs = { closeCurrent: () => { closes++; } };
    page.mutation = { pending: () => false, confirmRefresh: async () => true, run: () => assert.fail("Wrote a missing target") };
    await page.onRouted(page.params());
    assert.equal(closes, initial ? 1 : 0);
    if (initial) continue;
    changeField(page.form.controls.name, "Draft");
    item = null;
    await page.checkDataChange();
    assert.equal(await page.save(), false);
    assert.equal(closes, 0);
    assert.equal(page.editConflict.has(page.form), true);
    assert.equal(page.form.controls.name.value, "Draft");
    assert.equal(page.dirty, true);
  }
});

test("Approval template keeps the organization shown, draft and revision through a failed conflict refresh", async () => {
  let options = [{ id: "org1", code: "HQ" }], offline = false;
  const identity = { orgs: () => options, init: async force => {
    assert.equal(force, true);
    options = [{ id: "org1", code: "WEST" }, { id: "org2", code: "HQ" }];
  } };
  const { page, visible } = approvalEditor("edit", "t1", identity);
  const template = { id: "t1", name: "First", orgCode: "HQ", description: "Review", tags: [], formFields: [], revision: "v1", nodes: [] };
  page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
    if (offline && query === "template") throw Error("offline");
    return { data: { approvalFlowTags: [], approvalFlowTemplateById: structuredClone(template) } };
  } }) };
  const requests = [];
  let confirmed = false;
  page.mutation = { conflicted: true, confirmRefresh: async () => confirmed, run: async (_, { request }) => { requests.push(request); } };
  await page.onRouted(page.params());
  changeField(page.form.controls.name, "Draft");
  Object.assign(template, { name: "Latest", orgCode: "WEST", revision: "v2" });
  options = [{ id: "org2", code: "HQ" }];
  assert.equal(await page.save(), false);
  confirmed = offline = true;
  assert.equal(await page.save(), false);
  assert.equal(visible(), true);
  assert.equal(page.form.controls.name.value, "Draft");
  assert.equal(page.dirty, true);
  offline = false;
  assert.equal(await page.save(), false);
  for (const request of requests) {
    assert.equal(request.revision, "v1");
    assert.deepEqual({ ...request.organization }, { id: "org1", code: "HQ" });
    assert.equal(request.orgCode, undefined);
  }
  assert.equal(requests.length, 1);
  assert.equal(page.form.controls.name.value, "Latest");
  assert.equal(page.dirty, false);
  assert.deepEqual({ ...page.form.controls.organization.value }, { id: "org1", code: "WEST" });
});

async function savedApprovalTemplate() {
  const { page } = approvalEditor("edit", "t1");
  const template = { id: "t1", name: "First", description: "Review", tags: [], formFields: [], revision: "v1",
    nodes: [{ id: "N", index: 0, name: "Manager", carbonCopyUserIds: [], formFields: [] }] };
  const requests = [], reads = [];
  page.tabs.closeCurrent = () => false;
  page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
    reads.push(query);
    return { data: { approvalFlowTags: [], approvalFlowTemplateById: structuredClone(template) } };
  } }) };
  page.mutation = { pending: () => false, confirmRefresh: async () => false, run: async (_, { request }) => {
    requests.push(request);
    template.name = request.name;
    return { editApprovalFlowTemplate: structuredClone(template) };
  } };
  await page.onRouted(page.params());
  template.revision = "";
  await assert.rejects(page.checkDataChange(), /revision/);
  template.revision = "v1";
  changeField(page.form.controls.name, "Second");
  await submitEditor(page);
  assert.equal(requests[0].revision, "v1");
  assert.equal(requests[0].approvalFlowNodeTemplates[0].id, "N");
  changeField(page.form.controls.name, "Third");
  reads.length = 0;
  return { page, template, requests, reads };
}

test("Approval template accepts a matching committed notification without replacing its next draft", async () => {
  const { page, template, requests, reads } = await savedApprovalTemplate();
  template.revision = "";
  await assert.rejects(page.checkDataChange(), /revision/);
  assert.equal(page.form.controls.name.value, "Third");
  reads.length = 0;
  Object.assign(template, { revision: "v2", modifiedOn: "2026-12-31T00:00:00Z" });
  await page.checkDataChange();
  await submitEditor(page);
  assert.deepEqual(requests.map(r => [r.revision, r.name]), [["v1", "Second"], ["v2", "Third"]]);
  assert.deepEqual(reads, ["template"]);
  changeField(page.form.controls.name, "Next");
  template.revision = "v3";
  template.nodes[0].name = "Changed by someone else";
  await page.checkDataChange();
  assert.equal(page.editConflict.has(page.form), true);
  assert.equal(page.form.controls.name.value, "Next");
});

test("Approval template save keeps the reviewed revision and checks a subsequent edit against its saved result", async () => {
  const { page, template, requests } = await savedApprovalTemplate();
  template.revision = "";
  assert.equal(await page.save(), false);
  assert.equal(requests.length, 1);
  assert.equal(page.form.controls.name.value, "Third");
  template.revision = "v2";
  template.nodes[0].name = "Someone else's change";
  assert.equal(await page.save(), false);
  assert.equal(page.form.controls.name.value, "Third");
  assert.equal(requests.length, 1);
  template.nodes[0].name = "Manager";
  assert.equal(await page.save(), false);
  assert.equal(requests.length, 1);
  page.mutation.confirmRefresh = async () => true;
  assert.equal(await page.save(), false);
  assert.equal(requests.length, 1);
  changeField(page.form.controls.name, "New draft");
  assert.equal(await page.save(), true);
  assert.equal(requests[1].revision, "v2");
  Object.assign(template, { id: "legacy", revision: "" });
  page.params.set({ id: template.id });
  await page.onRouted(page.params());
  changeField(page.form.controls.name, "First revision");
  await submitEditor(page);
  assert.deepEqual([requests[2].id, requests[2].revision], ["legacy", ""]);
});

test("Approval editor checks the original revision, then verifies its last write before another edit", async () => {
  const { page } = approvalEditor("inbox", "a1");
  const flow = {
    id: "a1", name: "Initial", description: "Approval", revision: "v1", canEdit: true, canEditForm: true,
    nodes: [{ id: "n", index: 0, name: "Step", auditUserId: "alice", carbonCopyUserIds: [] }],
  };
  const requests = [], errors = [];
  page.msgSrv.error = error => errors.push(error);
  page.apollo = { query: options => ({ firstValuePromise: async () => {
    assert.equal(options.errorPolicy, "none");
    assert.equal(options.fetchPolicy, "no-cache");
    return { data: { approvalFlowById: structuredClone(flow) } };
  } }) };
  page.mutation = { confirmRefresh: async () => { errors.push("conflict"); return false; }, run: async (_, { request }) => {
    requests.push(request);
    return { editApprovalFlow: { id: "a1" } };
  } };
  await page.onRouted(page.params());
  changeField(page.form.controls.name, "Saved");
  assert.equal(await page.save(), true);
  assert.equal(requests[0].revision, "v1");
  flow.name = "Saved";
  flow.revision = "v2";
  changeField(page.form.controls.name, "Keep this draft");
  flow.nodes[0].carbonCopyUserIds = ["bob"];
  flow.revision = "v3";
  assert.equal(await page.save(), false);
  assert.deepEqual(errors, ["conflict"]);
  assert.equal(requests.length, 1);
  assert.equal(page.form.controls.name.value, "Keep this draft");
  flow.nodes[0].carbonCopyUserIds = [];
  flow.revision = "v4";
  assert.equal(await page.save(), false);
  assert.equal(requests.length, 1, "the rejected draft still needs a confirmed refresh");
  page.mutation.confirmRefresh = async () => true;
  assert.equal(await page.save(), false);
  assert.equal(page.form.controls.name.value, "Saved");
  changeField(page.form.controls.name, "Reviewed again");
  assert.equal(await page.save(), true);
  assert.equal(requests[1].revision, "v4");
});

test("Approval editor keeps legacy revisions explicit and preserves the draft on conflict", async () => {
  const { page } = approvalEditor("inbox", "a1");
  const flow = {
    id: "a1", revision: "", name: "Old", description: "Approval", canEdit: true, canEditForm: true,
    nodes: [{ id: "n", index: 0, name: "Step", auditUserId: "alice", carbonCopyUserIds: [] }],
  };
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowById: structuredClone(flow) } }) }) };
  await page.onRouted(page.params());
  flow.revision = "another-writer";
  changeField(page.form.controls.name, "Draft");
  const revisions = [];
  page.mutation = { run: async (_, { request }) => { revisions.push(request.revision); } };
  await submitEditor(page);
  assert.deepEqual(revisions, [""]);
  assert.equal(page.flow.name, "Old");
  assert.equal(page.form.controls.name.value, "Draft");
  assert.equal(page.dirty, true);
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
    const { from, firstValueFrom, of } = angular("rxjs");
    const { NzUploadComponent } = angular("ng-zorro-antd/upload");
    const { runInInjectionContext } = angular("@angular/core");
    const bindings = {
      signal, DestroyRef, deepGet, from, firstValueFrom, toBool: (value, fallback) => value ?? fallback, get: angular("lodash-es").get,
      Component: () => type => type, Input: () => () => {}, ContentChild: () => () => {}, forwardRef: fn => fn,
      ControlUIWidget: class {},
      GeexMutation: class {
        async run(execute, confirmed) {
          try {
            const data = await execute();
            return confirmed(data) ? data : undefined;
          } catch {
            return undefined;
          }
        }
      },
      BlobStorageType: { Db: "Db" },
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
    const injector = { get: () => ({ detectChanges() {}, onDestroy() { return () => {}; } }) };
    const nz = runInInjectionContext(injector, () => new NzUploadComponent());
    nz.uploadComp = { abort() {} };
    nz.nzRemove = upload.handleRemove;
    nz.nzChange.subscribe(args => upload.change(args));
    nz.nzFileListChange.subscribe(list => { upload.fileList = list; });
    return {
      emitted, errors, lookups, destroy,
      fileMode(paths = {}) {
        if (widget) upload.formProperty = { updateValueAndValidity() {} };
        Object.assign(widget ? upload.ui : upload, { valueEmitType: "file", ...paths });
        if (widget) upload.ngOnInit();
      },
      ids: () => Array.from(upload.fileList, file => file.id ?? file.uid),
      uids: () => Array.from(upload.fileList, file => file.uid),
      urls: () => Array.from(upload.fileList, file => file.url),
      reset: value => widget ? upload.reset(value) : upload.writeValue(value),
      async load(index, ...ids) {
        const items = ids.map(id => ({ id, fileName: id + ".png", url: "/" + id, fileSize: 1 }));
        lookups[index].resolve({ blobObjects: { items } });
        await flush();
      },
      async remove(id, confirm, remote) {
        const template = read(widget ? widgetFile : path.join(componentDir, "geex-upload.component.html"));
        assert.match(template, /\[nzRemove\]="handleRemove"/);
        if (remote) bindings.geex.blobStorage.delete = remote;
        const deleteRemoteFile = remote && of(true);
        if (widget) {
          Object.assign(upload.ui, { remove: confirm, deleteRemoteFile });
          upload.ngOnInit();
        } else {
          Object.assign(upload, { nzRemove: confirm, deleteRemoteFile });
        }
        nz.nzFileList = upload.fileList;
        const file = upload.fileList.find(item => item.id === id || item.uid === id);
        assert.ok(file);
        nz.onRemove(file);
        await flush();
        return file.status;
      },
      start(id, response = { id, url: "/" + id }, name = id + ".png") {
        const file = { uid: "local-" + id, name };
        nz.nzFileList = upload.fileList;
        nz.onStart(file);
        return () => {
          nz.nzFileList = upload.fileList;
          nz.onSuccess(response, file);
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
    test(label + " keeps one reference per Blob across duplicate history, lookup and upload", async () => {
      const control = fixture(widget, true);
      control.reset(["old", "old"]);
      assert.deepEqual(Array.from(control.lookups[0].ids), ["old"]);
      const initial = control.uids();
      assert.equal(initial.length, 1);
      assert.notEqual(initial[0], "old");
      control.start("again", { id: "old" })();
      assert.deepEqual(control.emitted.at(-1), ["old"]);
      await control.load(0, "old");
      assert.deepEqual(control.uids(), initial);
      assert.deepEqual(control.urls(), ["/old"]);
      const deleted = [];
      await control.remove(initial[0], undefined, async ({ ids }) => {
        deleted.push(...ids);
        return { deleteBlobObject: true };
      });
      assert.deepEqual(deleted, ["old"]);
      assert.deepEqual(control.emitted.at(-1), []);
    });

    test(label + " deduplicates reverse completions while accepting namesakes with different Blob IDs", async () => {
      const control = fixture(widget, true);
      const first = control.start("a", { id: "same" }, "report.txt");
      const second = control.start("b", { id: "same" }, "report.txt");
      const third = control.start("c", { id: "other" }, "report.txt");
      second();
      first();
      third();
      assert.deepEqual(control.emitted.at(-1), ["same", "other"]);
      assert.deepEqual(control.uids(), ["local-b", "local-c"]);
      await control.remove("local-c");
      assert.deepEqual(control.emitted.at(-1), ["same"]);
    });

    test(label + " treats a file ID as distinct from its UI key in file mode", async () => {
      const control = fixture(widget, true);
      control.fileMode();
      const saved = { id: "one", fileName: "same.txt" };
      control.reset([saved, saved]);
      const initial = control.uids();
      assert.equal(initial.length, 1);
      control.start("new", saved)();
      control.start("other", { ...saved, id: "two" })();
      assert.deepEqual(control.emitted.at(-1), [saved, { ...saved, id: "two" }]);
      await control.remove(initial[0]);
      assert.deepEqual(control.ids(), ["two"]);
    });

    test(label + " removes only the chosen projection and never remotely deletes a filename", async () => {
      const control = fixture(widget, true);
      control.fileMode({ resReName: "fileName" });
      control.reset(["same.txt", "same.txt"]);
      const [a, b] = control.uids();
      assert.ok(a && b && a !== b);
      const remote = [];
      await control.remove(b, undefined, async request => {
        remote.push(request);
        return { deleteBlobObject: true };
      });
      assert.deepEqual(remote, []);
      assert.deepEqual(control.uids(), [a, b]);
      await control.remove(b);
      assert.deepEqual(control.uids(), [a]);
      assert.deepEqual(control.emitted.at(-1), ["same.txt"]);
    });

    test(label + " retains saved responses across rehydration, a removal veto and append", async () => {
      const control = fixture(widget, true);
      control.fileMode();
      control.start("first")();
      const saved = JSON.parse(JSON.stringify(control.emitted.at(-1)));
      control.reset(saved);
      await control.remove("first", () => false);
      control.start("second")();
      assert.deepEqual(control.ids(), ["first", "second"]);
      assert.deepEqual(control.emitted.at(-1), [...saved, { id: "second", url: "/second" }]);
    });

    test(label + " restores a scalar response subtree with a configured identifier", () => {
      const control = fixture(widget);
      control.fileMode({ resReName: "data", idReName: "data.key", urlReName: "data.href" });
      control.reset({ key: "stored", fileName: "a.txt", href: "/a" });
      assert.deepEqual(control.ids(), ["stored"]);
    });

    test(label + " preserves custom response and URL paths across upload and reset", () => {
      const control = fixture(widget, true);
      control.fileMode({ resReName: "result.file", idReName: "result.file.key", urlReName: "result.file.download" });
      const file = { key: "stored", fileName: "a.txt", download: "/a" };
      control.start("new", { result: { file }, message: "uploaded" })();
      const saved = JSON.parse(JSON.stringify(control.emitted.at(-1)));
      assert.deepEqual(saved, [file]);
      assert.deepEqual(control.urls(), ["/a"]);
      control.reset(saved);
      assert.deepEqual(control.ids(), ["stored"]);
      assert.deepEqual(control.urls(), ["/a"]);
    });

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
      await control.remove("removed");
      assert.deepEqual(control.emitted.at(-1), ["kept", "one"]);
      await control.load(0, "removed", "kept");
      finishSecond();
      assert.deepEqual(control.ids(), ["kept", "one", "two"]);
      assert.deepEqual(control.emitted.at(-1), ["kept", "one", "two"]);
    });

    for (const [name, confirm, remote] of [
      ["synchronous veto", () => false],
      ["asynchronous veto", () => angular("rxjs").of(false)],
      ["remote failure", undefined, async () => { throw new Error("offline"); }],
      ["unconfirmed deletion", undefined, async () => ({ deleteBlobObject: false })],
    ]) {
      test(label + " retains completed files across " + name, async () => {
        const control = fixture(widget, true);
        control.reset(["old"]);
        await control.load(0, "old");
        assert.equal(await control.remove("old", confirm, remote), "done");
        assert.deepEqual(control.emitted, []);
        control.start("next")();
        assert.deepEqual(control.emitted, [["old", "next"]]);
      });
    }

    for (const [name, confirm, remote] of [
      ["default removal"],
      ["synchronous approval", () => true],
      ["asynchronous approval", () => angular("rxjs").of(true, true)],
      ["confirmed deletion", undefined, async () => ({ deleteBlobObject: true })],
    ]) {
      test(label + " commits exactly once on " + name, async () => {
        const control = fixture(widget, true);
        control.reset(["old"]);
        await control.load(0, "old");
        await control.remove("old", confirm, remote);
        assert.deepEqual(control.ids(), []);
        assert.deepEqual(control.emitted, [[]]);
        control.start("next")();
        assert.deepEqual(control.emitted, [[], ["next"]]);
      });
    }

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
  const result = Promise.withResolvers();
  const context = { forCreate: () => ({ httpContext: {} }) };
  let uploads = 0;
  const { BlobStorageEditPage } = loadEditor(path.join(templates, "blob-storage/pages/edit/edit.page.ts"), {
    ...editorFixture(), BlobStorageType: { FileSystem: "local" }, GEEX_I18N: { BlobStorage: {} },
    geex: { blobStorage: { create: (_, actual) => {
      assert.equal(actual, context);
      uploads++;
      return result.promise;
    } } },
  });
  const page = new BlobStorageEditPage();
  page.message = { success() {} };
  page.mutation = { run: async (...args) => {
    assert.equal(args.length, 2);
    const [execute, confirm] = args;
    const value = await execute(context);
    return confirm(value) ? value : undefined;
  } };
  const choose = file => page.selectFile({ target: { files: { item: () => file } } });
  choose(new File(["first"], "first.txt"));
  const saving = submitEditor(page);
  assert.equal(page.saving, true);
  await submitEditor(page);
  result.resolve({ createBlobObject: { id: "file1" } });
  await saving;
  assert.equal(page.dirty, false);
  await submitEditor(page);
  assert.equal(uploads, 1);
  choose(new File(["other"], "other.txt"));
  assert.equal(page.dirty, true);
  await submitEditor(page);
  assert.equal(page.dirty, false);
  assert.equal(uploads, 2);
});

async function checkUserOptionalFields(file) {
  const fixture = editorFixture();
  const { UserEditPage } = loadEditor(file, {
    ...fixture, OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } },
  });
  const page = new UserEditPage();
  const fields = new fixture.FormControl({});
  page.entityForm = new fixture.FormGroup({ fields });
  const readFields = value => {
    page.sf = { value };
    page.userChanged();
    return fields.value;
  };
  const properties = {};
  for (const name of ["deactivationDate", "phoneNumber", "email"]) {
    const { ui, ...schema } = page.schema.properties[name];
    properties[name] = structuredClone(schema);
  }
  const { ui } = page.schema.properties.deactivationDate;
  assert.equal(ui.widget, "date");
  assert.equal(ui.format, "yyyy-MM-dd");
  const phone = "13900000000";
  const registry = new devkit.json.schema.CoreSchemaRegistry([{ name: "mobile", formatter: value => value === phone }]);
  const validate = await registry.compile({
    type: "object", properties,
  });
  for (const [key, valid, invalid] of [
    ["deactivationDate", "2026-12-16", "2026-02-30"],
    ["phoneNumber", phone, "not-a-phone"],
    ["email", "user@example.com", "not-an-email"],
  ]) {
    for (const [input, expected] of [[valid, valid], ["", null]]) {
      const form = { isEnable: true, [key]: input };
      assert.equal((await validate(form)).success, true, file + " " + key + "=" + input);
      assert.equal(readFields(form)[key], expected);
    }
    assert.equal((await validate({ [key]: invalid })).success, false, key);
  }
  const omitted = readFields({});
  assert.equal(omitted.phoneNumber, undefined);
  assert.equal(omitted.email, undefined);
}

test("user editor validates optional contacts and dates and sends explicit clearing", () =>
  checkUserOptionalFields(path.join(templates, "identity/pages/user/edit.page.ts")));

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

test("flow categories reject resubmission until confirmed readback replaces a stale draft", async () => {
  const { ApprovalTagsPage } = loadEditor(path.join(templates, "approval-flows/pages/tags/tags.page.ts"), editorFixture());
  const page = new ApprovalTagsPage();
  page.msgSrv.warning = () => {};
  let attempts = 0, refreshes = 0, offline = false;
  let tags = ["A"], revision = "v1";
  page.apollo = { query: () => ({ firstValuePromise: async () => {
    if (offline) throw Error("offline");
    return { data: { settings: { items: [{ value: tags, writeTarget: { revision } }] } } };
  } }) };
  await page.onRouted();
  changeField(page.form.controls.tags, ["B"]);
  page.mutation = { conflicted: true, run: async () => { attempts++; }, confirmRefresh: async () => ++refreshes > 1 };
  await submitEditor(page);
  assert.equal(refreshes, 1);
  assert.equal(page.dirty, true);
  await page.save();
  assert.equal(attempts, 1);
  offline = true;
  await page.refreshConflict();
  assert.deepEqual([...page.form.controls.tags.value], ["B"]);
  assert.equal(page.dirty, true);
  tags = ["C"];
  revision = "v2";
  offline = false;
  await page.refreshConflict();
  assert.deepEqual([...page.form.controls.tags.value], ["C"]);
  assert.equal(page.dirty, false);
  changeField(page.form.controls.tags, ["D"]);
  page.mutation.run = async (_, input) => { assert.equal(input.revision, "v2"); attempts++; };
  await page.save();
  assert.equal(attempts, 2);
});

test("flow categories use the guarded form and reject duplicate or unconfirmed values", async () => {
  const { ApprovalTagsPage } = loadEditor(path.join(templates, "approval-flows/pages/tags/tags.page.ts"), editorFixture());
  const page = new ApprovalTagsPage();
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { settings: { items: [{ value: ["A"], writeTarget: { revision: "v1" } }] } } }) }) };
  await page.onRouted();
  assert.equal(page.form.pristine, true);
  let warnings = 0;
  page.msgSrv.warning = () => warnings++;
  changeField(page.form.controls.tags, ["A", " A "]);
  await submitEditor(page);
  assert.equal(warnings, 1);
  assert.equal(page.dirty, true);
  changeField(page.form.controls.tags, ["A", " B "]);
  let confirmed = false;
  page.mutation = { run: async (_, { tags }, ok) => ok({ saveApprovalFlowTags: confirmed ? tags : [] }) };
  await submitEditor(page);
  assert.equal(page.dirty, true);
  confirmed = true;
  await submitEditor(page);
  assert.deepEqual([...page.form.controls.tags.value], ["A", "B"]);
  assert.equal(page.dirty, false);
  const routes = read(path.join(templates, "approval-flows/pages/approval-flows-pages.routes.ts"));
  assert.match(routes, /component:\s*ApprovalTagsPage,\s*canDeactivate:\s*\[canLeaveGeexEdit\]/);
});

test("authentication routes expose registration and sign in without placeholder screens", () => {
  const routes = read(path.join(templates, "authentication/pages/authentication.routes.ts"));
  const registration = read(path.join(templates, "authentication/pages/register.page.html"));
  assert.match(registration, /routerLink="\/authentication\/login"\s+queryParamsHandling="preserve"/);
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
  const guard = () => false;
  const { settingsPagesRoutes } = loadEditor(path.join(root, "pages/settings-pages.routes.ts"), {
    AppPermission: { settings_mutation_editSetting: "edit" }, multiTenantEnabledCanMatch: guard,
  });
  for (const route of settingsPagesRoutes) {
    assert.equal(!!route.canMatch?.includes(guard), route.path.startsWith("tenant/"), route.path);
    if (route.path.endsWith("edit/:name")) assert.equal(route.data.guard, "edit");
  }
  assert.equal(settingsPagesRoutes.filter(r => r.path.startsWith("tenant/")).length, 2);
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
  for (const name of ["tenants", "tenantImpact", "tenantPermissionOptions", "createTenant", "editTenant", "setTenantAvailability"]) {
    assert.equal(owners.get(name), "geex-extensions-multi-tenant");
  }
  const availability = print(documents.find(d => d.name === "setTenantAvailability").document);
  assert.match(availability, /\$isEnabled: Boolean!/);
  assert.match(availability, /\$version: String!/);
  assert.match(availability, /request: \{code: \$code, isEnabled: \$isEnabled, version: \$version\}/);
});

if (process.env.GEEX_SINGLE_TENANT_SCHEMA) {
  test("a host without tenant types accepts the startup query and installed authentication, identity and settings documents", () => {
    const schema = buildSchema(read(process.env.GEEX_SINGLE_TENANT_SCHEMA));
    assert.equal(schema.getType("ITenantFilterInput"), undefined);
    assert.equal(schema.getQueryType().getFields().tenants, undefined);
    assert.equal(String(schema.getQueryType().getFields().enabledModules.type), "[String!]!");
    const pageInfo = "fragment PageInfo on CollectionSegmentInfo { hasPreviousPage hasNextPage }";
    for (const module of ["authentication", "identity", "settings", "multi-tenant"]) {
      const root = path.join(templates, module);
      for (const file of files(root).filter(file => file.endsWith(".gql"))) {
        const source = read(path.join(root, file));
        for (const [name, doc] of Object.entries(separateOperations(parse(source + "\n" + pageInfo)))) {
          assert.deepEqual(validate(schema, doc).map(e => e.message), [], name);
        }
      }
    }
  });
}

function checkPasswordCaptcha(root, host, link = false) {
  const name = link ? "user-login-link" : "login";
  const captcha = path.join(libs, "geex-extensions-captcha/src");
  const rx = createRequire(path.join(captcha, "../package.json"))("rxjs");
  const operation = separateOperations(parse(read(path.join(root, "graphql/operations.gql")))).passwordLoginCaptchaRequired;
  for (const policy of [false, true, "failed"]) {
    test(host + " " + name + " password captcha policy " + policy, async () => {
      const fixture = editorFixture();
      const scheduler = new rx.VirtualTimeScheduler();
      const response = new rx.Subject(), retryPolicy = new rx.Subject();
      const queries = [], issued = [], logins = [];
      const bindings = {
        ...fixture, ...rx, FormBuilder: new fixture.FormBuilder(), ViewEncapsulation: {}, OAuthErrorEvent: class {},
        DestroyRef: { onDestroy() {} }, takeUntilDestroyed: () => rx.identity, timer: due => rx.timer(due, scheduler),
        environment: { auth: {} }, LoginProviderEnum: { Geex: "Geex" },
        GEEX_I18N: { Authentication: { linkAccount: { localLoginFailed: "retry" } } },
        ActivatedRoute: { snapshot: { queryParamMap: new URLSearchParams("userLoginLinkToken=ticket") } },
        OAuthService: { hasValidAccessToken: () => false }, GeexAuthLogin: { start() {} },
        Apollo: { query: options => { queries.push(options); return queries.length === 1 ? response : retryPolicy; } }, passwordLoginCaptchaRequired: operation,
        passwordDigest: value => value, rison: { decode_query_param: value => value },
        geex: {
          ui: {}, authentication: { user: () => null },
          authenticationWechat: { linkLogin: async () => ({ token: "session" }), establishSession() {} },
          captcha: { generateCaptcha: async request => { issued.push(request.userIdentifier); return { key: "k", imageBase64: "img" }; } },
        },
      };
      Object.assign(bindings, loadEditor(path.join(captcha, "captcha.types.ts"), bindings));
      Object.assign(bindings, loadEditor(path.join(captcha, "captcha-challenge.ts"), bindings));
      const pages = loadEditor(path.join(root, "pages", name + ".page.ts"), bindings);
      const page = link ? new pages.UserLoginLinkPage() : new pages.UserLoginComponent();
      page.mutation.run = async (_, { request }) => {
        logins.push(request);
        if (logins.length === 1 && policy !== "failed") return;
        return { authenticate: { token: "local" } };
      };
      const submit = () => link ? page.linkExisting() : page.submit();
      const form = link ? page.linkForm : page.form;
      await page.ngOnInit();
      assert.ok(operation);
      assert.equal(queries.length, 1);
      assert.equal(queries[0].query, operation);
      assert.equal(queries[0].fetchPolicy, "no-cache");
      assert.equal(queries[0].errorPolicy, "none");
      form.patchValue({ userName: " alice ", password: "pass" });
      if (policy !== false) scheduler.flush();
      await submit();
      assert.deepEqual(issued, [], "no challenge before the tenant policy arrives");
      assert.equal(logins.length, 0);
      if (policy === "failed") response.error(new Error("network"));
      else response.next({ data: { passwordLoginCaptchaRequired: policy } });
      response.complete();
      await Promise.resolve();
      scheduler.flush();
      await Promise.resolve();
      if (policy === false) {
        form.controls.userName.setValue("bob");
        scheduler.flush();
        assert.deepEqual(issued, [], "no challenge when the tenant has disabled it");
      } else {
        assert.deepEqual(issued, ["alice"]);
        await submit();
        assert.equal(logins.length, 0, "no login without the code");
        form.controls.captcha.setValue("1234");
      }
      await submit();
      assert.deepEqual(structuredClone(logins), [policy === false
        ? { userIdentifier: "bob", password: "pass" }
        : { userIdentifier: "alice", password: "pass", captchaKey: "k", captchaCode: "1234" }]);
      if (policy === "failed") {
        assert.equal(queries.length, 1, "no further policy query after success");
        return;
      }
      if (link) assert.equal(page.error, "retry");
      assert.equal(queries.length, 2, "failed authentication refreshes the tenant policy");
      assert.equal(page.imageCaptcha.required(), undefined);
      assert.equal(page.imageCaptcha.key(), undefined);
      await submit();
      assert.equal(logins.length, 1);
      retryPolicy.next({ data: { passwordLoginCaptchaRequired: !policy } });
      retryPolicy.complete();
      scheduler.flush();
      await Promise.resolve();
      if (!policy) {
        assert.deepEqual(issued, ["bob"]);
        await submit();
        assert.equal(logins.length, 1);
        form.controls.captcha.setValue("5678");
      }
      await submit();
      assert.deepEqual(structuredClone(logins[1]), policy
        ? { userIdentifier: "alice", password: "pass" }
        : { userIdentifier: "bob", password: "pass", captchaKey: "k", captchaCode: "5678" });
      assert.equal(queries.length, 2, "successful authentication does not issue a challenge");
    });
  }
}

checkPasswordCaptcha(path.join(templates, "authentication"), "Schematics");
checkPasswordCaptcha(path.join(templates, "authentication"), "Schematics", true);

function checkReviewedDeletes(host, root, platform = false) {
  const { map } = createRequire(path.join(libs, "geex-angular/package.json"))("rxjs");
  const lists = [
    ["UserListPage", platform ? "identity/user/pages/user-list.page.ts" : "identity/pages/user/list.page.ts"],
    ["RoleListComponent", platform ? "identity/role/pages/role-list.page.ts" : "identity/pages/role/list.page.ts"],
  ];
  if (!platform) lists.push(["ApprovalFlowTemplateListPage", "approval-flows/pages/list/list.page.ts"]);
  for (const [name, file] of lists) {
    test(host + " " + name + " confirms a cross-page delete once and preserves selection on cancel", async () => {
      const fixture = editorFixture();
      const Page = loadEditor(path.join(root, file), {
        ...fixture, map, RoutedListComponent: class extends listBase(fixture) { fb = new fixture.FormBuilder(); },
        viewChild: Object.assign(() => () => undefined, { required: () => () => ({}) }),
      })[name];
      const list = new Page();
      const labels = { confirmBatchDelete: "Delete selected?" };
      list.I18N = { Identity: { user: labels, role: labels }, ApprovalFlows: labels, Geex: geexI18nPacks["en-us"].Geex };
      list.loading = fixture.signal(false);
      const titles = [];
      list.mutation = { pending: () => false, confirmAction: async title => { titles.push(title); return false; } };
      for (const id of ["first", "second"]) {
        list.data.set([{ id, revision: "seen" }]);
        list.onAllChecked(true);
      }
      assert.equal(await list.batchDelete(), false);
      assert.deepEqual(titles, ["Delete selected? (2 selected across pages)"]);
      assert.deepEqual(Array.from(list.selectedData(), row => row.id), ["first", "second"]);
    });
  }
}

checkReviewedDeletes("Schematics", templates);

if (process.env.GEEX_FRAMEWORK_SCHEMA) {
  test("the extension host accepts SDK and admin template operations", t => {
    const schema = buildSchema(read(process.env.GEEX_FRAMEWORK_SCHEMA));
    const errors = [];
    function check(owner, name, document) {
      for (const error of validate(schema, document)) errors.push(`${owner} / ${name} / ${error.message}`);
    }
    assert.ok(documents.length);
    for (const { pkg, name, document } of documents) check(pkg, name, document);
    const { tenantPermissions } = loadEditor(path.join(libs, "geex-extensions-multi-tenant/src/tenant-management.ts"), {
      gql: ([source]) => parse(source),
    });
    const permissions = schema.getType("AppPermission");
    for (const permission of Object.values(tenantPermissions)) assert.ok(permissions.getValue(permission), permission);

    // The consuming application supplies this fragment through shared/graphql/fragments.gql.
    const pageInfo = "fragment PageInfo on CollectionSegmentInfo { hasPreviousPage hasNextPage }";
    let templateCount = 0;
    for (const file of files(templates).filter(file => file.endsWith(".gql"))) {
      const source = read(path.join(templates, file));
      for (const [name, document] of Object.entries(separateOperations(parse(source + "\n" + pageInfo)))) {
        check(file, name, document);
        templateCount++;
      }
    }
    assert.ok(templateCount);
    t.diagnostic(`${documents.length} SDK operations and ${templateCount} template operations`);
    assert.deepEqual(errors, []);
  });
}

function checkEditorReturns(host, root) {
  const platform = host === "PLATFORM";
  const pages = [
    [platform ? "identity/user/pages/user-edit.page.ts" : "identity/pages/user/edit.page.ts",
      "UserEditPage", "identity_mutation_createUser", "identity_query_users"],
    [platform ? "identity/role/pages/role-edit.page.ts" : "identity/pages/role/edit.page.ts",
      "RoleEditComponent", "identity_mutation_createRole", "identity_query_roles"],
  ];
  if (platform) pages.push(["todo/pages/edit/edit.page.ts", "TodoItemEditPage", "todo_mutation_createTodoItem", "todo_query_todoItem"]);
  if (host === "TEMPLATE") pages.push(
    ["examples/pages/edit/edit.page.ts", "ExampleEntityEditPage", "examples_mutation_createExampleEntity", "examples_query_exampleEntity"],
    ["geex-mod-geex/pages/edit/edit.page.ts", "GeexEntityGeexEditPage", "geexModGeex_mutation_createGeexEntityGeex", "geexModGeex_query_geexEntityGeex"],
  );
  for (const [file, name, create, query] of pages) {
    test(host + " " + name + " checks list access on return from a direct create", async () => {
      const Editor = loadEditor(path.join(root, file), {
        ...editorFixture(), OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } },
      })[name];
      const page = new Editor();
      const { ACLService } = createRequire(path.join(libs, "geex-angular/package.json"))("@delon/acl");
      const acl = Object.assign(Object.create(ACLService.prototype), { options: {}, roles: [create], abilities: [] });
      page.can = permission => acl.can(permission);
      page.router.createUrlTree = ([step], { relativeTo }) => {
        assert.equal(step, "../");
        assert.equal(relativeTo, page.route);
        return "/list";
      };
      const destinations = [];
      page.tabs.closeCurrent = async ({ fallbackUrl }) => { destinations.push(fallbackUrl); return false; };
      await page.onSaved();
      acl.roles = [query];
      await page.close();
      assert.deepEqual(destinations, ["/", "/list"]);
    });
  }
}

checkEditorReturns("Schematics", templates);
for (const host of ["TEMPLATE", "PLATFORM"]) {
  const root = process.env["GEEX_" + host + "_ROOT"];
  const schemaFile = process.env["GEEX_" + host + "_SCHEMA"];
  if (!root && !schemaFile) continue;
  assert.ok(root && schemaFile, "Set both root and schema for " + host);
  const admin = path.join(root, "client/admin/ClientApp");
  const app = path.join(admin, "src/app");
  checkEditorReturns(host, path.join(app, host === "TEMPLATE" ? "modules" : "features"));
  checkReviewedDeletes(host, path.join(app, host === "TEMPLATE" ? "modules" : "features"), host === "PLATFORM");
  checkTenantTargets(host, path.join(app, host === "TEMPLATE" ? "modules/multi-tenant" : "features/tenant"));
  checkPasswordCaptcha(path.join(app, host === "TEMPLATE" ? "modules/authentication" : "features/auth"), host);
  if (host === "TEMPLATE") {
    checkHandoverLabels("Installed template", relative => path.join(app, "modules", relative));
    test("Template organization tree preserves empty and existing selections", () =>
      checkOrgOptions(path.join(app, "modules/identity/widgets/org-tree/org-tree-select.widget.ts")));
    checkPasswordCaptcha(path.join(app, "modules/authentication"), host, true);
    test("Template user creation blocks unfinished avatar uploads and supports retry", () =>
      checkUserCreation(path.join(app, "modules/identity/pages/user/edit.page.ts")));
  }
  uploadCases(host, path.join(app, host === "TEMPLATE" ? "modules/blob-storage" : "shared"), host === "PLATFORM");
  if (host === "PLATFORM") {
    test("Todo treats the restored picker date as unchanged and keeps an explicit clear", async () => {
      const { TodoItemEditPage } = loadEditor(path.join(app, "features/todo/pages/edit/edit.page.ts"), {
        ...editorFixture(), editTodoItem: "edit",
      });
      const page = new TodoItemEditPage();
      const original = { id: "1", name: "Call", revision: "seen", dueDate: "2026-12-31T00:00:00+08:00" };
      page.I18N = { Geex: geexI18nPacks["en-us"].Geex };
      page.msgSrv = { info() {} };
      const writes = [];
      page.mutation = { run: async (_, { request }) => { writes.push(JSON.parse(JSON.stringify(request))); } };
      page.showRecord(original);
      const form = page.entityForm;
      changeField(form.controls.dueDate, new Date("2027-01-01T00:00:00+08:00"));
      assert.ok(form.getChanges(page.editReview.project).dueDate);
      changeField(form.controls.dueDate, new Date(original.dueDate));
      assert.equal(await page.save(form), false);
      assert.deepEqual(writes, []);
      changeField(form.controls.name, "Meeting");
      await page.save(form);
      changeField(form.controls.name, original.name);
      changeField(form.controls.dueDate, null);
      await page.save(form);
      assert.deepEqual(writes, [
        { id: "1", revision: "seen", name: "Meeting" },
        { id: "1", revision: "seen", dueDate: null },
      ]);
    });
  }
  for (const [folder, entity, label] of host === "TEMPLATE"
    ? [["modules/examples", "ExampleEntity", "Examples"], ["modules/geex-mod-geex", "GeexEntityGeex", "GeexModGeex"]]
    : [["features/todo", "TodoItem", "Todo"]]) {
    test(host + " reviewed list " + entity + " submits the selected versions and retries only the read", async () => {
      const fixture = editorFixture();
      const operation = "delete" + entity;
      const Page = loadEditor(path.join(app, folder, "pages/list/list.page.ts"), {
        ...fixture, RoutedListComponent: class extends listBase(fixture) {
          mutation = { pending: () => false };
          fb = new fixture.FormBuilder();
        },
        [operation]: operation, todoPriority: () => undefined, exampleEntity: "orders",
        batchUpdateTodoItem: "batch", DestroyRef: { onDestroy() {} },
        viewChild: Object.assign(() => () => undefined, { required: () => () => ({}) }),
      })[entity + "ListPage"];
      const list = Object.assign(new Page(), { loading: fixture.signal(false), msgSrv: { warning() {}, success() {} } });
      if (entity === "ExampleEntity") {
        list.params.set({ pi: 1, ps: 10 });
        list.data.set([{ id: "1", canCollect: false }]);
        list.apollo = { query: options => ({ firstValuePromise: async () => {
          assert.equal(options.fetchPolicy, "no-cache");
          return { data: { exampleEntity: { items: [{ id: "1", canCollect: true }], totalCount: 1 } } };
        } }) };
        if (list.changeTypes.includes("Payment")) await list.checkDataChange();
        assert.equal(list.data()[0].canCollect, true);
      }
      list.I18N = { [label]: { list: { confirmDelete: "Delete?", batchSetPriority: "Set priority", batchPrioritySuccess: "Saved {0}" } },
        Geex: geexI18nPacks["en-us"].Geex, Common: { message: { delete: "Deleted" } } };
      const selected = [{ id: "1", revision: "seen", priority: 0 }, { id: "2", revision: "old", priority: 0 }];
      list.data.set([selected[0]]);
      list.params.set({ pi: 1, ps: 1 });
      list.selection.check(selected, selected);
      list.selection.show(list.data());
      const titles = [], writes = [];
      if (entity !== "ExampleEntity") {
        list.mutation.confirmAction = async title => { titles.push(title); return false; };
        assert.equal(await list.delete(), false);
        assert.deepEqual(titles, ["Delete the selected records? (2 selected across pages)"]);
        titles.length = 0;
      }
      let accept = false;
      list.mutation = {
        pending: () => false, confirmAction: (title, act) => { titles.push(title); return act(); },
        confirmRefresh: async () => accept, conflicted: true,
        run: async (doc, vars) => { writes.push(JSON.parse(JSON.stringify({ doc, vars }))); },
      };
      list.loadPage = async () => ({ items: [{ ...selected[0], revision: "latest", priority: 2 }], totalCount: 1 });
      const submit = () => entity === "TodoItem" ? list.updatePriority(1) : list.delete(selected[0]);
      await submit();
      await submit();
      accept = true;
      await submit();
      const targets = selected.map(({ id, revision }) => ({ id, revision }));
      assert.deepEqual(titles, entity === "TodoItem" ? ["Set priority 1 (2 selected across pages)"]
        : entity === "ExampleEntity" ? [] : ["Delete?"]);
      assert.deepEqual(writes, [entity === "TodoItem"
        ? { doc: "batch", vars: { request: { targets, priority: 1 } } }
        : { doc: operation, vars: { targets: targets.slice(0, 1) } }]);
      assert.equal(list.data()[0].revision, "latest");
      assert.equal(list.selectedData().length, 0);
    });

    test(host + " reviewed editor " + entity + " retains the stale input until a matching read", async () => {
      const fixture = editorFixture();
      const query = entity[0].toLowerCase() + entity.slice(1) + "ById";
      const operation = "edit" + entity;
      const Page = loadEditor(path.join(app, folder, "pages/edit/edit.page.ts"), {
        ...fixture, [query]: query, [operation]: operation,
      })[entity + "EditPage"];
      const page = new Page();
      const params = { id: "1" };
      page.params.set(params);
      page.I18N = { [label]: { edit: {}, list: {} }, Geex: { editDraft: {}, http: { status: {} } } };
      page.msgSrv = { info() {}, error() {}, success() {} };
      let read = { id: "1", revision: "seen", name: "Order", amount: 10, priority: 0, canEdit: true };
      let reads = 0;
      const writes = [];
      let accept = false;
      page.apollo = { query: options => ({ firstValuePromise: async () => {
        reads++;
        assert.equal(options.fetchPolicy, "no-cache");
        assert.equal(options.errorPolicy, "none");
        assert.equal(options.variables.id, "1");
        return { data: { [query]: read } };
      } }) };
      page.mutation = {
        reviewChanges: async () => accept ? "refresh" : "keep", conflicted: true,
        run: async (doc, { request }) => {
          assert.equal(doc, operation);
          writes.push(request);
          if (!page.mutation.conflicted && !page.mutation.notFound) return { [operation]: { ...read, ...request } };
        },
      };
      await page.onRouted(params);
      const form = page.entityForm;
      changeField(form.controls.name, "Draft");
      assert.equal(await page.save(form), false);
      assert.deepEqual(JSON.parse(JSON.stringify(writes)), [{ id: "1", revision: "seen", name: "Draft" }]);
      assert.equal(await page.save(form), false);
      accept = true;
      read = { ...read, id: "other", name: "Incorrect" };
      assert.equal(await page.save(form), false);
      assert.equal(form.value.name, "Draft");
      assert.equal(form.dirty, true);
      read = { ...read, id: "1", name: "Corrected", revision: "second", amount: 12, priority: 2 };
      assert.equal(await page.save(form), false);
      assert.equal(writes.length, 1);
      assert.equal(page.entityForm.value.name, "Corrected");
      assert.equal(page.entityForm.dirty, false);
      page.mutation.conflicted = false;
      changeField(page.entityForm.controls.name, "Rechecked");
      assert.equal(await page.save(page.entityForm), true);
      assert.equal(writes[1].revision, "second");
      read = { ...read, name: "Rechecked", revision: "committed" };
      changeField(page.entityForm.controls.name, "Next");
      assert.equal(await page.save(page.entityForm), true);
      assert.equal(writes[2].revision, "committed");
      const before = reads;
      read = { ...read, name: "Changed elsewhere", revision: "third" };
      changeField(page.entityForm.controls.name, "Local change");
      assert.equal(await page.save(page.entityForm), false);
      assert.equal(reads - before, 1);
      assert.equal(writes.length, 3);
      assert.equal(page.entityForm.value.name, "Changed elsewhere");

      const nextForm = page.entityForm;
      changeField(nextForm.controls.name, "Draft");
      page.mutation.notFound = true;
      page.close = () => assert.fail("lost the editor");
      const beforeDelete = reads;
      read = null;
      assert.equal(await page.save(nextForm), false);
      assert.equal(await page.save(nextForm), false);
      assert.equal(reads - beforeDelete, 2);
      assert.equal(writes.length, 4);
      assert.equal(writes[3].revision, "third");
      assert.equal(page.entityForm.value.name, "Draft");
      assert.equal(page.entityForm.dirty, true);
      assert.equal(page.params(), params);
    });
  }
  test(host + " keeps the code editor model textual while Delon validates a reset", () => {
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    angular("@angular/compiler");
    const { ControlWidget } = angular("@delon/form");
    const widget = path.join(app, host === "TEMPLATE" ? "shared/ui" : "shared", "widgets/code-editor.widget.ts");
    const { SFCodeEditorWidget } = loadEditor(widget, { ControlWidget, Component: () => type => type });
    const editor = Object.assign(Object.create(SFCodeEditorWidget.prototype), {
      formProperty: { value: "" },
      setValue(value) { this.formProperty.value = value; },
    });
    for (const [value, text] of [
      [[], "[]"], [{ enabled: true }, '{\n  "enabled": true\n}'], [false, "false"], [0, "0"],
      ["false", "false"], ["a\nb", "a\nb"], ["", ""], [null, ""],
    ]) {
      editor.formProperty.value = value;
      assert.equal(editor.value, text);
      editor.reset(value);
      assert.equal(editor.formProperty.value, text);
      assert.equal(editor.value, text);
    }
  });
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
    checkExamplePayments(app);
    test("Template language changes preserve deep link, registration target, filters and later navigation", async () => {
      const user = { current: undefined };
      const { HeaderI18nComponent } = loadEditor(path.join(app, "modules/core/layout/widgets/header-i18n.component.ts"), {
        ...editorFixture(), Input: () => () => {}, SettingScopeEnumeration: { User: "User" },
        SettingDefinition: { LocalizationLanguage: "LocalizationLanguage" }, geex: { authentication: { user: () => user.current } },
      });
      const header = new HeaderI18nComponent();
      const saved = Promise.withResolvers();
      const target = encodeURIComponent("/identity/user?code=a&state=b#business");
      const urls = ["/authentication/login?redirect_uri=" + target, "/authentication/register?redirect_uri=" + target, "/identity/user?pi=2&filter=alice#list"];
      let address;
      header.settings = { layout: {}, setLayout() {} };
      header.i18n = { use() {}, currentLang: "zh-cn" };
      header.router = { navigate() { address = address.split(/[?#]/)[0]; } };
      for (const url of urls) {
        address = url;
        await header.change("en-us");
        assert.equal(address, url);
      }
      user.current = { id: "me" };
      header.apollo = { query: () => ({ firstValuePromise: async () => ({
        data: { settings: { items: [{ name: "LocalizationLanguage" }] } },
      }) }) };
      header.mutation = { run: () => saved.promise };
      const pending = header.change("en-us");
      const after = address = "/org?branch=2#members";
      saved.resolve(true);
      await pending;
      assert.equal(address, after);
    });
    test("Template language setting uses the personal revision and does not save after a failed read", async () => {
      const { HeaderI18nComponent } = loadEditor(path.join(app, "modules/core/layout/widgets/header-i18n.component.ts"), {
        ...editorFixture(), Input: () => () => {}, SettingScopeEnumeration: { User: "User" },
        SettingDefinition: { LocalizationLanguage: "LocalizationLanguage" }, geex: { authentication: { user: () => ({ id: "me" }) } },
      });
      const header = new HeaderI18nComponent();
      const requests = [];
      header.I18N = { Common: { layout: { languageSaveFailed: "retry" } } };
      header.settings = { layout: {}, setLayout() {} };
      header.i18n = { use() {}, currentLang: "zh-cn" };
      header.router = { navigate() {} };
      const errors = [];
      header.message = { error: text => errors.push(text) };
      header.mutation = { run: async (_, { request }) => { requests.push(request); return { editSetting: { value: request.value } }; } };
      let writeTarget = null;
      header.apollo = { query: ({ variables }) => ({ firstValuePromise: async () => {
        assert.equal(variables.request.scope, "User");
        assert.equal(variables.request.settingDefinitions[0], "LocalizationLanguage");
        return { data: { settings: { items: [{ name: "LocalizationLanguage", writeTarget }] } } };
      } }) };
      await header.change("en-us");
      writeTarget = { scope: "User", scopedKey: "me", revision: "v2" };
      await header.change("en-us");
      header.apollo.query = () => ({ firstValuePromise: async () => ({ data: null }) });
      await header.change("en-us");
      assert.deepEqual(requests.map(r => [r.scopedKey, r.revision]), [["me", ""], ["me", "v2"]]);
      assert.deepEqual(errors, ["retry"]);
    });
    test("installed official extension modules match the shipped source and generated files", t => {
      const modules = JSON.parse(read(path.join(admin, ".geex/modules.json"))).modules;
      assert.ok(Object.keys(modules).length);
      for (const [name, entry] of Object.entries(modules)) {
        const template = path.join(templates, entry.template ?? name);
        const actual = path.join(admin, entry.path);
        const source = files(template);
        // The host's Vitest integration tests live beside the managed components, outside tsconfig.app.
        const installed = files(actual).filter(file => !file.endsWith(".spec.ts") || source.includes(file));
        assert.deepEqual(installed, source, name);
        for (const relative of source) {
          assert.equal(read(path.join(actual, relative)), read(path.join(template, relative)), name + "/" + relative);
        }
        t.diagnostic(name + " " + source.length);
      }
    });
  } else {
    checkAdminPages(path.join(app, "features"), true);
    test("Platform member transfer accepts legacy host values and rejects mixed tenants", () =>
      checkTransferSelection(path.join(app, "features/identity/user/pages/user-list.page.ts")));
    test("Platform member transfer offers only organizations from the selected tenant using the selector query", () =>
      checkTransferOrganizations(path.join(app, "features/identity/components/modals/member-transfer-modal.component.ts")));
    test("Platform retains role and permission edits together for retry", () =>
      checkRoleRename(path.join(app, "features/identity/role/pages/role-edit.page.ts")));
    test("Platform organization tree options stay out of the form schema", () =>
      checkOrgOptions(path.join(app, "shared/widgets/org-tree-select.widget.ts")));
    test("Platform organization branch selection includes visible descendants across missing levels", () =>
      checkOrgBranch(path.join(app, "shared/components/org-tree-select.component.ts")));
    test("Platform blocks duplicate user creation, retains rejected input and reuses the created ID", () =>
      checkUserCreation(path.join(app, "features/identity/user/pages/user-edit.page.ts")));
    test("Platform validates optional contacts and dates and sends explicit clearing", () =>
      checkUserOptionalFields(path.join(app, "features/identity/user/pages/user-edit.page.ts")));
    test("Platform identity keeps all account entry points on the shared conversion", () => {
      passwords(path.join(app, "features"), {
        "auth/pages/login.page.ts": 1, "auth/pages/register.page.ts": 1,
        "auth/pages/forgot-password.page.ts": 1,
        "tenant/components/tenant-edit/tenant-edit.component.ts": 1,
        "identity/user/pages/user-edit.page.ts": 1,
        "identity/components/modals/reset-user-password-modal.component.ts": 1, "personal/pages/my-profile.page.ts": 2,
      });
    });
  }
}

function checkHandoverLabels(prefix, file) {
  test(prefix + " translates the same handover item and preserves custom labels", () => {
    const html = read(file("identity/pages/user/edit.page.html", "identity/user/pages/user-edit.page.html"));
    const label = new vm.Script(html.match(/<nz-tag[^>]*>\s*{{([^{}]*item\.label[^{}]*)}}/)[1]);
    const { GeexI18nService } = loadEditor(path.join(libs, "geex-angular/src/i18n/geex-i18n.service.ts"), {
      Injectable: () => type => type, merge: Object.assign, default: { init: lang => lang }, currentDictionary: { set() {} },
    });
    const service = { kiwiLangs: {} };
    const item = { label: "pendingApprovals", count: 2 };
    for (const [lang, expected] of [["zh-CN", "待审批节点"], ["en-US", "Pending approvals"]]) {
      const pack = loadEditor(file("identity/i18n/" + lang + ".ts", "../core/i18n/" + lang + "/identity.ts"), {}).default;
      GeexI18nService.prototype.merge.call(service, { [lang]: { Identity: pack } });
      const I18N = service.kiwiLangs[lang];
      assert.equal(label.runInNewContext({ I18N, item }), expected);
      assert.equal(label.runInNewContext({ I18N, item: { label: "Open returns" } }), "Open returns");
    }
  });
}

function checkDuplicateLocale(prefix, file) {
  test(prefix + " translates a duplicate email in the mounted Delon field when the language changes", async () => {
    const fixture = editorFixture();
    const { StringProperty, SFComponent } = createRequire(path.join(libs, "geex-angular/package.json"))("@delon/form");
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...fixture, OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } },
    });
    const page = new UserEditPage();
    const lang = fixture.signal("en-US");
    page.I18N = { get Identity() {
      return loadEditor(file("identity/i18n/" + lang() + ".ts", "../core/i18n/" + lang() + "/identity.ts"), {}).default;
    } };
    const schema = page.schema.properties.email;
    const email = new StringProperty({}, { createValidatorFn: () => () => [] }, schema,
      { ...schema.ui, liveValidate: true }, "", null, "/email", { errors: {} });
    email.widget = { l: { error: {} }, showError: true, detectChanges() {} };
    const value = { username: "kept", email: "test@example.org" };
    email.setValue(value.email);
    const sf = page.sf = { rootProperty: email, value, getProperty: key => key === "/email" ? email : undefined,
      platform: { isBrowser: true }, cdr: { detectChanges() {} } };
    const { GeexI18nService } = loadEditor(path.join(libs, "geex-angular/src/i18n/geex-i18n.service.ts"), {
      Injectable: () => type => type, default: { init: key => key }, registerLocaleData() {},
      currentDictionary: { set: key => lang.set(key === "zh-cn" ? "zh-CN" : "en-US") },
    });
    const locale = {
      nzI18nService: { setLocale() {}, setDateLocale() {} },
      delonLocaleService: { setLocale: () => SFComponent.prototype.validator.call(sf, { emitError: false, onlyRoot: false }) },
    };
    const { GeexFieldTextDirective } = loadEditor(path.join(libs, "geex-angular/src/delon/base/field-text.directive.ts"), {
      ...fixture, Directive: () => type => type, input: { required: () => page.fieldText }, SFComponent: sf,
    });
    const labels = new GeexFieldTextDirective();
    labels.ngDoCheck();
    page.entityForm = {};
    page.mutation = { conflict: { reason: "DuplicateValue", field: "email", message: "服务端提示" } };
    await page.rejected(page.entityForm, value);
    assert.equal(email.errors[0].message, "This email address is already in use.");
    GeexI18nService.prototype.updateLangData.call(locale, "zh-cn");
    labels.ngDoCheck();
    assert.equal(email.errors[0]?.message, "该邮箱已被使用.");
    assert.equal(sf.value, value);
    assert.equal(sf.value.username, "kept");
    email.setValue("changed@example.org");
    await page.rejected(page.entityForm, value);
    assert.equal(email.errors.length, 0, "a late response cannot reject a corrected address");
    GeexI18nService.prototype.updateLangData.call(locale, "en-us");
    labels.ngDoCheck();
    assert.equal(email.errors.length, 0);
    email.setValue(value.email);
    assert.equal(email.errors.length, 0);
  });
}

checkDuplicateLocale("Built-in", relative => path.join(templates, relative));

function tenantBindings(root) {
  const bindings = { ...editorFixture(), firstValueFrom: x => x, tenants: "tenants" };
  return { ...bindings, ...loadEditor(path.join(root, "components/tenant-target.ts"), bindings) };
}

function checkTenantTargets(prefix, root) {
  test(prefix + " tenant list refreshes on removal without reporting a successful edit or availability change", async () => {
    const { TenantListComponent } = loadEditor(path.join(root, "pages/tenant-list.page.ts"), {
      ...editorFixture(), firstValueFrom: value => value, RoutedListComponent: class {},
      TenantEditComponent: class {}, TenantAvailabilityComponent: class {},
    });
    const target = { code: "east", id: "t", name: "East", isEnabled: true };
    for (const edit of [true, false]) {
      for (const result of ["removed", true, false]) {
        const events = [];
        const page = Object.assign(Object.create(TenantListComponent.prototype), {
          I18N: { MultiTenant: { targetRemoved: "removed" }, Common: { message: { operationSuccess: "saved" } } },
          modal: { create: (_, params) => { assert.equal(params.tenant, target); return result; } },
          msgSrv: { warning: text => events.push(text), success: text => events.push(text) },
          refresh: async () => events.push("read"),
        });
        if (edit) await page.edit(target);
        else await page.setAvailability(target, false);
        const expected = result === "removed" ? ["removed", "read"] : edit ? ["read"] : ["saved", "read"];
        assert.deepEqual(events, result ? expected : []);
      }
    }
  });

  for (const action of ["rename", "permissions", "enable", "disable"]) {
    test(prefix + " tenant " + action + " rechecks notFound before any subsequent write", async () => {
      const availability = action === "enable" || action === "disable";
      const original = { id: "t", code: "east", name: "East" };
      const form = {
        ...tenantBindings(root), AppPermission: { Read: "Read", Edit: "Edit" },
        setTenantAvailability: "set", editTenant: "edit", tenantPermissionOptions: "options", tenantImpact: "impact",
        GEEX_I18N: { MultiTenant: { edit: {} }, Common: { action: {} } },
        ModalComponentBase: class {
          configureForm(form) { this.form = form; }
          watchChanges(_, busy, check) { this.watch = check; }
          success() { this.nzModalRef.close(true); }
        },
      };
      const component = availability ? "tenant-availability" : "tenant-edit";
      const types = loadEditor(path.join(root, "components", component, component + ".component.ts"), form);
      const Page = availability ? types.TenantAvailabilityComponent : types.TenantEditComponent;
      const list = items => ({ data: { tenants: { totalCount: items.length, items } } });
      for (const outcome of ["missing", "replaced", "retry"]) {
        const page = new Page(), writes = [], reads = [], closes = [];
        page.tenant = original;
        page.isEnabled = action === "enable";
        page.nzModalRef = { close: reason => closes.push(reason) };
        page.mutation = { pending: () => false, notFound: true, run: async (_, vars) => {
          writes.push(vars);
          return writes.length === 2 ? {} : undefined;
        } };
        let answer = () => {
          if (outcome === "retry") throw new Error("offline");
          return list(outcome === "missing" ? [] : [{ ...original, id: "other" }]);
        };
        let loads = 0;
        page.apollo = { query: async options => {
          if (options.query === "tenants") {
            reads.push(options);
            return answer();
          }
          loads++;
          return { data: {
            tenantPermissionOptions: { tenantName: "East", tenantRevision: "r1", version: "p1",
              availablePermissions: ["Read", "Edit"], allowedPermissions: ["Read"], roles: [] },
            tenantImpact: { ...original, isEnabled: !page.isEnabled, version: "v1" },
          } };
        } };
        page.ngOnInit();
        await new Promise(resolve => setImmediate(resolve));
        if (action === "rename") page.name.setValue("Mine");
        if (action === "permissions") page.selected = ["Read", "Edit"];
        assert.equal(page.form.disabled(), false);
        await page.submit();
        assert.equal(writes.length, 1);
        assert.equal(reads.length, 1);
        assert.equal(reads[0].fetchPolicy, "no-cache");
        assert.equal(reads[0].errorPolicy, "none");
        assert.equal(reads[0].variables.filter.code.eq, "east");
        if (outcome !== "retry") {
          assert.deepEqual(closes, ["removed"]);
          await page.submit();
          assert.equal(writes.length, 1);
          continue;
        }
        await page.watch(() => true);
        assert.equal(loads, 1);
        for (const partial of [{ ...list([]), error: new Error("partial") }, { data: null },
          { data: { tenants: { totalCount: 1, items: [] } } }, list([{ code: "east" }]), list([{ ...original, code: "west" }])]) {
          answer = () => partial;
          await page.submit();
          assert.equal(page.form.disabled(), true);
          assert.equal(writes.length, 1);
          assert.deepEqual(closes, []);
        }
        if (availability) assert.equal(page.impact().version, "v1");
        else {
          assert.equal(page.name.value, action === "rename" ? "Mine" : "East");
          assert.deepEqual([...page.selected], action === "permissions" ? ["Read", "Edit"] : ["Read"]);
          assert.equal(page.options().version, "p1");
        }
        const verification = Promise.withResolvers();
        answer = () => verification.promise;
        const checking = page.submit();
        await page.submit();
        assert.equal(reads.length, 7);
        assert.equal(page.form.saving(), true);
        verification.resolve(list([original]));
        await checking;
        assert.equal(writes.length, 1);
        assert.equal(page.form.disabled(), false);
        assert.deepEqual(closes, []);
        await page.submit();
        assert.equal(writes.length, 2);
        assert.deepEqual(writes[1], writes[0]);
        assert.deepEqual(closes, [true]);
      }
    });
  }
}

checkTenantTargets("Schematics", path.join(templates, "multi-tenant"));

function checkAdminPages(root, platform = false) {
  const file = (module, app = module) => path.join(root, platform ? app : module);
  const profile = file("identity/pages/me/my-profile.page.ts", "personal/pages/my-profile.page.ts");
  const prefix = platform ? "Platform" : "Template";

  test(prefix + " leaves tenant recovery only after an explicit selection succeeds", async () => {
    const { signal } = createRequire(path.join(libs, "geex-angular/package.json"))("@angular/core");
    const calls = [];
    const geex = { multiTenant: {
      selection: () => ({ code: "north", status: "active" }),
      switchTenant: async code => code === "closed" ? "disabled" : "applied",
    } };
    const startup = { tenantRecovery: { finish: () => calls.push("finish") } };
    const { TenantSwitcherComponent } = loadEditor(file(
      "multi-tenant/components/tenant-switcher/tenant-switcher.component.ts", "tenant/components/tenant-switcher/tenant-switcher.component.ts",
    ), {
      signal, Geex: geex, GeexStartupService: startup, GEEX_I18N: { MultiTenant: { switcher: {} }, Common: { action: {} } },
      Component: () => type => type, inject: token => token,
      ModalComponentBase: class { configureForm(options) { this.submit = options.save; } },
    }, [], { location: { reload: () => calls.push("reload") } });
    const picker = new TenantSwitcherComponent();
    assert.equal(picker.tenantCode, "north");
    picker.tenantCode = "closed";
    await picker.submit();
    assert.equal(picker.issue(), "disabled");
    assert.equal(picker.tenantCode, "closed");
    assert.deepEqual(calls, []);
    picker.tenantCode = "";
    await picker.submit();
    assert.deepEqual(calls, ["finish", "reload"]);
  });

  test(prefix + " can cancel and reopen tenant selection without a result", async () => {
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    const { defer, EMPTY, firstValueFrom } = angular("rxjs");
    const ModalHelper = Symbol("ModalHelper");
    const { TenantSwitcherComponent } = loadEditor(file(
      "multi-tenant/components/tenant-switcher/tenant-switcher.component.ts", "tenant/components/tenant-switcher/tenant-switcher.component.ts",
    ), {
      Component: () => type => type, ModalComponentBase: class { static formOptions = {}; },
    });
    let opened = 0;
    const dialogs = {
      create(component, _, options) {
        assert.equal(component, TenantSwitcherComponent);
        assert.equal(options, TenantSwitcherComponent.formOptions);
        const result = defer(() => { opened++; return EMPTY; });
        return Object.assign(result, { firstValuePromise: () => firstValueFrom(result) });
      },
    };
    const bindings = {
      Component: () => type => type, ModalHelper, TenantSwitcherComponent,
      inject: token => token === ModalHelper ? dialogs : {},
    };
    const { TenantSelectionComponent } = loadEditor(file(
      "authentication/shared/tenant-selection.component.ts", "auth/shared/tenant-selection.component.ts",
    ), bindings);
    const { TenantRecoveryPage } = loadEditor(file(
      "authentication/pages/tenant-recovery.page.ts", "auth/pages/tenant-recovery.page.ts",
    ), bindings);
    for (const entry of [new TenantSelectionComponent(), new TenantRecoveryPage()]) {
      await entry.change();
      await entry.change();
    }
    assert.equal(opened, 4);
  });

  test(prefix + " reuses the same setting by name across obsolete query strings and fragments", () => {
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    const fixture = editorFixture();
    const { DefaultUrlSerializer, UrlTree } = angular("@angular/router");
    const { GeexTabPolicy } = loadEditor(path.join(libs, "geex-angular/src/delon/router/geex-tab-policy.ts"), {
      DefaultUrlSerializer, UrlTree, Injectable: () => type => type,
      InjectionToken: class { constructor(_, options) { this.value = options.factory(); } },
      inject: token => token?.value ?? { getPathByUrl: () => [] },
    });
    const routes = loadEditor(file("settings/pages/settings-pages.routes.ts", "settings/settings.routes.ts"),
      { ...fixture, SFCodeEditorWidget: {} });
    const routeConfig = (routes.settingsPagesRoutes ?? routes.settingsRoutes).find(route => route.path === "edit/:name");
    const policy = new GeexTabPolicy();
    assert.equal(policy.key("/settings/edit/foo?old=1#x", { routeConfig }), "/settings/edit/foo");
    assert.equal(policy.key("/settings/edit/bar?old=2#y", { routeConfig }), "/settings/edit/bar");
  });

  test(prefix + " reuses path-only record editors by ID", () => {
    const editors = [];
    for (const relative of files(root).filter(f => f.endsWith(".routes.ts"))) {
      walk(path.join(root, relative), node => {
        if (!ts.isObjectLiteralExpression(node)) return;
        const field = (object, key) => object?.properties?.find(p => p.name?.text === key)?.initializer;
        const route = field(node, "path")?.text?.split("/");
        if (!route?.includes(":id") || !route.includes("edit")) return;
        const tab = field(field(node, "data"), "tab");
        editors.push(field(node, "component")?.text);
        assert.equal(field(tab, "reuse")?.text, "path", relative + " " + route.join("/"));
      });
    }
    assert.ok(editors.includes("UserEditPage") && editors.includes("RoleEditComponent"));
    if (!platform) assert.ok(editors.includes("InboxEditPage") && editors.includes("ApprovalFlowTemplateEditPage"));
  });

  for (const kind of ["users", "settings"]) {
    test(prefix + " " + kind + " follows the language without changing the form or the saved revision", () => {
      const fixture = editorFixture();
      const user = kind === "users";
      const text = fixture.signal("zh");
      const source = user ? file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts")
        : file("settings/pages/setting-edit.page.ts");
      const editor = loadEditor(source, {
        ...fixture, geex: { identity: { orgs: () => [] } }, OrgTypeEnum: {}, SettingDefinition: {},
        RoutedEditComponent: class extends fixture.RoutedEditComponent {
          I18N = {
            get Identity() { return { user: { schemaUsername: text(), schemaUsernamePlaceholder: text() + "...",
              emailInvalid: text() + " email", phoneInvalid: text() + " phone", dateInvalid: text() + " date" } }; },
            get Settings() { return { columnName: text(), columnValue: text() + "!" }; },
          };
        },
      });
      const page = user ? new editor.UserEditPage() : new editor.SettingEditComponent();
      const control = new fixture.FormControl("initial");
      const form = page.entityForm = new fixture.FormGroup({ value: control });
      page.entity = { revision: "v1" };
      changeField(control, "draft");
      const schema = page.schema;
      assert.match(read(source.replace(/\.ts$/, ".html")), /\[geexFieldText\]="fieldText\(\)"/);
      for (const lang of ["zh", "en", "zh"]) {
        text.set(lang);
        const labels = page.fieldText();
        assert.equal(user ? labels.username.title : labels.name.title, lang);
        assert.equal(user ? labels.username.placeholder : labels.value.title, lang + (user ? "..." : "!"));
        if (user) {
          for (const [key, name] of [["email", "email"], ["phoneNumber", "phone"], ["deactivationDate", "date"]]) {
            const field = schema.properties[key];
            for (const keyword of ["const", "format", "anyOf"]) assert.equal(field.ui.errors[keyword](), lang + " " + name);
          }
        }
        assert.equal(page.schema, schema);
        assert.equal(page.entityForm, form);
        assert.equal(control.value, "draft");
        assert.equal(form.dirty, true);
        assert.equal(page.entity.revision, "v1");
      }
    });
    test(prefix + " " + kind + " rejects partial details and closes only for a successful empty result", async () => {
      const fixture = editorFixture();
      const user = kind === "users";
      const source = user ? file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts")
        : file("settings/pages/setting-edit.page.ts");
      const editor = loadEditor(source, {
        ...fixture, geex: { identity: { orgs: () => [] } }, OrgTypeEnum: {}, SettingDefinition: {}, afterNextRender() {},
        RoutedEditComponent: class extends fixture.RoutedEditComponent {
          I18N = { ...this.I18N, Settings: { settingDefinition: { get: () => "key" } } };
        },
      });
      const page = user ? new editor.UserEditPage() : new editor.SettingEditComponent();
      const params = user ? { id: "u1" } : { name: "key" };
      page.params.set(params);
      let closed = 0;
      page.close = () => closed++;
      const failure = new Error("Missing field");
      const result = { data: { [kind]: { items: [] } }, error: failure };
      let policy;
      page.apollo = { query: options => {
        policy = options.errorPolicy;
        return { firstValuePromise: async () => result };
      } };
      for (const items of [[], [{ id: "u1", name: "key" }]]) {
        result.data[kind].items = items;
        await assert.rejects(page.onRouted(params), error => error === failure);
        assert.equal(policy, "none");
        assert.equal(page.entityForm, undefined);
        assert.equal(closed, 0);
      }
      delete result.error;
      result.data[kind].items = null;
      await assert.rejects(page.onRouted(params));
      assert.equal(closed, 0);
      result.data[kind].items = [];
      await page.onRouted(params);
      assert.equal(closed, 1);
    });
  }

  const settingsFixture = async (scope, tenant, value = "A", target = [scope, tenant, "v1"],
    valueFormat = value == null || typeof value === "string" ? "Text" : "Json") => {
    const fixture = editorFixture();
    const writeTarget = target && {
      scope: target[0], scopedKey: target[1], revision: target[2], __typename: "SettingWriteTarget",
    };
    const detail = { name: "key", value, valueFormat, scope, isSet: true, writeTarget, restoreRevision: null };
    const calls = [];
    const geex = {
      authentication: { user: () => ({ id: "me" }) }, multiTenant: { enabled: () => true, current: () => tenant && { code: tenant } },
      settings: { init: async () => {} },
    };
    const { SettingEditComponent } = loadEditor(file("settings/pages/setting-edit.page.ts"), {
      ...fixture, geex, SettingDefinition: {},
      RoutedEditComponent: class extends fixture.RoutedEditComponent {
        I18N = { ...geexI18nPacks["en-us"], Settings: { settingDefinition: { get: () => "key" } } };
        msgSrv = { info() {}, error() {}, success() {} };
      },
      editSetting: "edit", restoreTenantSettingInheritance: "restore",
    });
    const page = new SettingEditComponent();
    const invalidated = [];
    page.lists = { originKey: "/settings", saved: { next: key => invalidated.push(key) } };
    page.params.set({ name: detail.name });
    page.beforeOnRouted(page.params());
    page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { settings: { items: [{ ...detail }] } } }) }) };
    const binding = read(file("settings/pages/setting-edit.page.html")).match(/\[formData\]="(\w+)"/)[1];
    page.sf = { value: { value }, validator: () => true, reset() { this.value = { value: page[binding].value }; } };
    page.mutation = { run: async (operation, input) => {
      calls.push({ operation, input });
      return operation === "edit" ? { editSetting: { name: detail.name, value: input.request.value } } : { restoreTenantSettingInheritance: true };
    } };
    await page.onRouted(page.params());
    return { page, detail, calls, invalidated, geex };
  };

  test(prefix + " settings recheck the committed override before another write without consuming an empty edit", async () => {
    const { page, detail, calls } = await settingsFixture("Global", "blue", "A", ["Tenant", "blue", ""]);
    const form = page.entityForm;
    let reads = 0;
    const api = page.apollo;
    page.apollo = { query: options => {
      reads++;
      assert.equal(options.fetchPolicy, "no-cache");
      return api.query(options);
    } };
    page.sf.value.value = "B";
    assert.equal(await page.save(form), true);
    assert.equal(await page.save(form), false);
    assert.equal(reads, 0);
    detail.scope = "Tenant";
    detail.value = "B";
    detail.writeTarget = { ...detail.writeTarget, revision: "v2" };
    page.sf.value.value = "C";
    assert.equal(await page.save(form), true);
    assert.equal(reads, 1);
    assert.deepEqual(calls.map(x => x.input.request.revision), ["", "v2"]);
    detail.value = "Other";
    detail.writeTarget = { ...detail.writeTarget, revision: "v4" };
    page.mutation.confirmRefresh = async () => false;
    page.sf.value.value = "D";
    changeField(form.controls.value, "D");
    assert.equal(await page.save(form), false);
    assert.equal(page.refreshRequired(), true);
    assert.equal(form.value.value, "D");
    assert.equal(calls.length, 2);
  });

  test(prefix + " settings keep the second draft on a read failure and accept a matching committed notification", async () => {
    const { page, detail, calls } = await settingsFixture("Tenant", "blue");
    page.changeBusy = () => false;
    page.sf.value.value = "B";
    assert.equal(await page.save(page.entityForm), true);
    const api = page.apollo;
    page.apollo = { query: () => { throw Error("offline"); } };
    changeField(page.entityForm.controls.value, "C");
    page.sf.value.value = "C";
    assert.equal(await page.save(page.entityForm), false);
    assert.equal(calls.length, 1);
    page.apollo = api;
    detail.value = "B";
    detail.writeTarget = { ...detail.writeTarget, revision: "v2" };
    await page.checkDataChange(() => true);
    assert.equal(page.entityForm.value.value, "C");
    assert.equal(await page.save(page.entityForm), true);
    assert.equal(calls[1].input.request.revision, "v2");
  });

  test(prefix + " settings restore uses the committed tenant revision after saving on the same page", async () => {
    const { page, detail, calls } = await settingsFixture("Tenant", "blue");
    page.entity.restoreRevision = "v1";
    page.sf.value.value = "B";
    assert.equal(await page.save(page.entityForm), true);
    detail.value = "B";
    detail.restoreRevision = "v2";
    detail.writeTarget = { ...detail.writeTarget, revision: "v2" };
    await page.restoreInheritance();
    assert.equal(calls[1].input.revision, "v2");
  });

  test(prefix + " settings reject changed write layers even if the inherited value equals the saved value", async () => {
    for (const [scope, key, revision] of [["Tenant", "blue", ""], ["User", "me", "v2"], ["Tenant", "other", "v2"]]) {
      const { page, detail, calls } = await settingsFixture("Tenant", "blue");
      page.sf.value.value = "B";
      assert.equal(await page.save(page.entityForm), true);
      detail.value = "B";
      detail.writeTarget = { scope, scopedKey: key, revision };
      page.mutation.confirmRefresh = async () => false;
      page.sf.value.value = "C";
      assert.equal(await page.save(page.entityForm), false);
      assert.equal(calls.length, 1);
    }
  });

  test(prefix + " observes same-scope settings once and preserves first overrides across inheritance changes", async () => {
    const { page, detail } = await settingsFixture("Tenant", "blue");
    page.changeBusy = () => false;
    let prompts = 0;
    page.mutation.confirmRefresh = async () => { prompts++; return false; };
    detail.value = "latest";
    detail.writeTarget = { ...detail.writeTarget, revision: "v2" };
    await page.checkDataChange(() => true);
    assert.equal(page.entity.value, "latest");
    changeField(page.entityForm.controls.value, "draft");
    detail.writeTarget = { ...detail.writeTarget, revision: "v3" };
    await page.checkDataChange(() => true);
    await page.checkDataChange(() => true);
    assert.equal(prompts, 1);
    assert.equal(page.refreshRequired(), true);
    assert.equal(page.entityForm.controls.value.value, "draft");
    const inherited = await settingsFixture("Global", "blue", "original", ["Tenant", "blue", ""]);
    inherited.page.changeBusy = () => false;
    changeField(inherited.page.entityForm.controls.value, "local");
    inherited.page.sf.value.value = "local";
    inherited.detail.value = "new global";
    await inherited.page.checkDataChange(() => true);
    assert.equal(inherited.page.refreshRequired(), false);
    assert.equal(await inherited.page.save(inherited.page.entityForm), true);
    assert.equal(inherited.calls[0].input.request.scope, "Tenant");
    assert.equal(inherited.calls[0].input.request.revision, "");
    assert.equal(inherited.calls[0].input.request.value, "local");
  });

  test(prefix + " keeps the setting draft after conflict until a fresh read replaces the editor", async () => {
    const { page, detail } = await settingsFixture("Tenant", "blue");
    const draft = page.entityForm;
    changeField(draft.controls.value, "B");
    page.sf.value.value = "B";
    let attempts = 0, refreshes = 0;
    page.mutation = {
      conflicted: true, run: async () => { attempts++; },
      confirmRefresh: async () => ++refreshes > 1,
    };
    assert.equal(await page.save(draft), false);
    assert.equal(page.refreshRequired(), true);
    assert.equal(page.entityForm, draft);
    const apollo = page.apollo;
    page.apollo = { query: () => { throw Error("offline"); } };
    assert.equal(await page.save(draft), false);
    assert.equal(page.readbackFailed(), true);
    assert.equal(draft.value.value, "B");
    detail.value = "C";
    page.apollo = apollo;
    await page.refreshConflict();
    assert.equal(page.entityForm.value.value, "C");
    assert.equal(page.refreshRequired(), false);
    assert.equal(await page.save(draft), false);
    assert.equal(attempts, 1);
  });

  test(prefix + " settings preserve JSON strings through reset, unchanged edits and inherited saves", async () => {
    for (const initial of ["false", "42", "null", "", "ordinary", 'a"b\\c', '{"key":1}']) {
      const { page, calls } = await settingsFixture("Global", null, initial, undefined, "Json");
      page.resetValue();
      assert.equal(page.entity.value, initial);
      assert.equal(page.sf.value.value, JSON.stringify(initial));
      assert.equal(page.entityForm.controls.value.value, JSON.stringify(initial));
      assert.equal(await page.save(page.entityForm), false);
      assert.equal(calls.length, 0);
      page.sf.value.value = JSON.stringify(initial + "!");
      assert.equal(await page.save(page.entityForm), true);
      page.resetValue();
      assert.equal(page.sf.value.value, JSON.stringify(initial + "!"));
      assert.equal(calls[0].input.request.value, initial + "!");
    }
    const { page, calls } = await settingsFixture("Global", "blue", "false", ["Tenant", "blue", ""], "Json");
    page.resetValue();
    assert.equal(await page.save(page.entityForm), true);
    assert.equal(calls[0].input.request.value, "false");
  });

  test(prefix + " settings use the same value type for editor diagnostics and saving", async () => {
    for (const [value, language] of [
      ["产品名称", "plaintext"], ["false", "plaintext"], ["", "plaintext"], [null, "plaintext"],
      [false, "json"], [0, "json"], [[], "json"], [{ nested: true }, "json"],
    ]) {
      const { page } = await settingsFixture("Global", null, value);
      assert.equal(page.schema.properties.value.ui.language, language);
    }
  });

  test(prefix + " settings use the declared format on first save and preview legacy menus against the original version", async () => {
    const menu = '[{"text":"Orders","link":"/orders","group":false}]';
    for (const initial of [null, [], menu]) {
      const { page, calls } = await settingsFixture("Global", null, initial, undefined, "JsonArray");
      const errors = [];
      page.msgSrv.error = () => errors.push("invalid");
      assert.equal(page.schema.properties.value.ui.language, "json");
      for (const input of ['[', '{}', '"[]"']) {
        page.sf.value.value = input;
        page.schema.properties.value.ui.change(input);
        assert.equal(await page.save(page.entityForm), false);
        assert.equal(page.entityForm.controls.value.value, input);
      }
      assert.equal(errors.length, 3);
      assert.equal(calls.length, 0);
      if (initial === menu) {
        page.sf.value.value = "[]";
        assert.equal(await page.save(page.entityForm), false);
        assert.equal(page.conversionPreview(), "[]");
        page.schema.properties.value.ui.change(menu);
        assert.equal(page.conversionPreview(), null);
        page.sf.value.value = menu;
        assert.equal(await page.save(page.entityForm), false);
        assert.deepEqual(JSON.parse(page.conversionPreview()), JSON.parse(menu));
        assert.equal(calls.length, 0);
      }
      page.sf.value.value = menu;
      assert.equal(await page.save(page.entityForm), true);
      assert.equal(JSON.stringify(calls[0].input.request.value), menu);
      assert.equal(calls[0].input.request.revision, "v1");
    }
    const { page, calls } = await settingsFixture("Global", null, null);
    page.sf.value.value = "[1,2]";
    assert.equal(await page.save(page.entityForm), true);
    assert.equal(calls[0].input.request.value, "[1,2]");
  });

  test(prefix + " settings submit the exact server-selected layer and revision, without query metadata", async () => {
    for (const [scope, tenant, target] of [
      ["User", "blue", ["User", "me", "v1"]],
      ["Global", null, ["Global", null, "v2"]],
      ["Global", "blue", ["Tenant", "blue", ""]],
      ["Global", "blue", null],
    ]) {
      const { page, calls } = await settingsFixture(scope, tenant, "A", target);
      page.sf.value.value = "updated";
      await submitEditor(page);
      const request = calls[0]?.input.request;
      assert.deepEqual(request ? [request.scope, request.scopedKey, request.revision] : null, target);
      if (request) assert.deepEqual(Object.keys(request).sort(), ["name", "revision", "scope", "scopedKey", "value"]);
    }
  });

  test(prefix + " tenant list opens the authorized settings route only from the host", () => {
    const fixture = editorFixture();
    let host = true, menu = true, route;
    const { TenantListComponent } = loadEditor(file("multi-tenant/pages/tenant-list.page.ts", "tenant/pages/tenant-list.page.ts"), {
      ...fixture, RoutedListComponent: class {},
      tenantPermissions: { edit: "multiTenant_mutation_editTenant" },
      geex: { multiTenant: { selection: () => ({ status: host ? "host" : "active" }) } },
      inject: () => ({ getPathByUrl: () => menu ? [{ link: "/settings" }] : [] }),
    });
    const page = Object.assign(new TenantListComponent(), {
      I18N: { MultiTenant: { list: { manageSettings: "Manage" } }, Common: { list: {}, action: {} } },
      AppPermission: fixture.AppPermission, tabs: { open: target => route = target },
    });
    const action = page.columns().flatMap(column => column.buttons ?? []).find(item => item.text === "Manage");
    assert.equal(action?.acl, "settings_mutation_editSetting");
    assert.equal(action.iif({ code: "blue" }), true);
    action.click({ code: "blue" });
    assert.deepEqual(Array.from(route), ["/settings/tenant", "blue"]);
    host = false;
    assert.equal(action.iif({ code: "blue" }), false);
    host = true;
    menu = false;
    assert.equal(action.iif({ code: "blue" }), false);
  });

  test(prefix + " tenant management uses the route target for paging, edit, conflict read and restore", async () => {
    const fixture = editorFixture();
    const requests = [];
    const { SettingListComponent } = loadEditor(file("settings/pages/setting-list.page.ts"), {
      ...fixture, RoutedListComponent: class {},
    });
    const list = new SettingListComponent();
    list.apollo = { query: ({ variables }) => {
      requests.push(variables.request);
      return { firstValuePromise: async () => ({ data: { settings: { items: [], totalCount: 0 } } }) };
    } };
    await list.loadPage({ pi: 2, ps: 5, name: "key", tenantCode: "blue" });
    assert.deepEqual(structuredClone(requests[0]), { filterByName: "key", tenantCode: "blue" });
    assert.equal(list.routeParamsMappings.tenantCode.position, "pathParams");

    const { page, detail, calls, geex } = await settingsFixture("Tenant", null, "A", ["Tenant", "blue", "v1"]);
    const params = { name: "key", tenantCode: "blue" };
    page.params.set(params);
    detail.restoreRevision = "v1";
    page.apollo = { query: ({ variables }) => {
      requests.push(variables.request);
      return { firstValuePromise: async () => ({ data: { settings: { items: [{ ...detail }] } } }) };
    } };
    let reloaded = 0;
    geex.settings.init = async () => { reloaded++; };
    await page.onRouted(params);
    assert.match(page.title(), /blue/);
    assert.equal(page.fallbackUrl, "/settings/tenant/blue");
    page.changeBusy = () => false;
    await page.checkDataChange(() => true);
    page.sf.value.value = "B";
    await submitEditor(page);
    assert.equal(calls[0].input.request.scopedKey, "blue");
    assert.equal(calls[0].input.request.revision, "v1");
    detail.writeTarget = { scope: "Tenant", scopedKey: "blue", revision: "v2" };
    detail.restoreRevision = "v2";
    await page.onRouted(params);
    await page.restoreInheritance();
    assert.deepEqual(structuredClone(calls[1]), { operation: "restore", input: { name: "key", tenantCode: "blue", revision: "v2" } });
    assert.ok(requests.length >= 5);
    assert.ok(requests.every(item => item.tenantCode === "blue"));
    assert.equal(reloaded, 0);
    assert.equal(geex.multiTenant.current(), null);
    detail.writeTarget = { scope: "Tenant", scopedKey: "red", revision: "v3" };
    await assert.rejects(() => page.onRouted(params), /target/i);
  });

  test(prefix + " settings restore confirms a changed tenant override before any retry", async () => {
    const { page, detail } = await settingsFixture("Tenant", "blue");
    page.entity.restoreRevision = "v1";
    let writes = 0, confirms = 0;
    page.mutation = { conflicted: true, run: async () => { writes++; }, confirmRefresh: async () => ++confirms > 1 };
    await page.restoreInheritance();
    assert.equal(confirms, 1);
    await page.restoreInheritance();
    assert.equal(writes, 1);
    detail.restoreRevision = "v2";
    detail.value = "Other";
    await page.refreshConflict();
    assert.equal(page.entity.value, "Other");
    assert.equal(page.entity.restoreRevision, "v2");
  });

  test(prefix + " settings restore only when confirmed overrides exist and the form is pristine", async () => {
    const { page, detail, calls, invalidated } = await settingsFixture("Tenant", "blue");
    await page.restoreInheritance();
    assert.equal(calls.length, 0);
    page.entity.restoreRevision = "v1";
    page.schema.properties.value.ui.change("pending");
    await page.restoreInheritance();
    assert.equal(calls.length, 0);
    page.resetValue();
    Object.assign(detail, { value: "inherited", scope: "Global", restoreRevision: null });
    await page.restoreInheritance();
    assert.equal(calls[0].operation, "restore");
    assert.equal(calls[0].input.tenantCode, "blue");
    assert.equal(calls[0].input.revision, "v1");
    assert.equal(page.entity.restoreRevision, null);
    assert.equal(page.entityForm.value.value, "inherited");
    assert.deepEqual(invalidated, ["/settings"]);
  });

  test(prefix + " settings keep the existing form when inheritance restoration is unconfirmed", async () => {
    const { page, invalidated } = await settingsFixture("Tenant", "blue");
    page.entity.restoreRevision = "v1";
    const form = page.entityForm;
    page.mutation.run = async () => undefined;
    await page.restoreInheritance();
    assert.equal(page.entityForm, form);
    assert.equal(page.entity.restoreRevision, "v1");
    assert.equal(page.target.scope, "Tenant");
    assert.equal(page.restoring(), false);
    assert.deepEqual(invalidated, []);
  });

  test(prefix + " settings invalidate a restored override and retry only the failed detail read", async () => {
    const { page, detail, calls, invalidated, geex } = await settingsFixture("Tenant", "blue");
    page.entity.restoreRevision = "v1";
    const stale = page.entityForm;
    const cache = Promise.withResolvers();
    const refreshing = Promise.withResolvers();
    geex.settings.init = () => { refreshing.resolve(); return cache.promise; };
    const originalQuery = page.apollo.query;
    const read = Promise.withResolvers();
    let reads = 0;
    page.apollo.query = () => ({ firstValuePromise: async () => {
      if (++reads === 1) throw new Error("Offline");
      return read.promise;
    } });
    const restored = page.restoreInheritance();
    await refreshing.promise;
    assert.equal(page.entity, undefined);
    assert.equal(page.target, undefined);
    assert.equal(page.entityForm, undefined);
    assert.deepEqual(invalidated, ["/settings"]);
    cache.resolve();
    await restored;
    assert.equal(page.readbackFailed(), true);
    assert.equal(await page.save(stale), false);
    await page.restoreInheritance();
    const retry = page.retryReadback();
    await page.retryReadback();
    assert.equal(reads, 2);
    read.resolve({ data: { settings: { items: null } } });
    await retry;
    assert.equal(page.readbackFailed(), true);
    assert.equal(page.entityForm, undefined);
    Object.assign(detail, { scope: "Global", value: "inherited", restoreRevision: null });
    page.apollo.query = originalQuery;
    await page.retryReadback();
    assert.equal(page.readbackFailed(), false);
    assert.equal(page.entityForm.value.value, "inherited");
    assert.equal(page.entityForm.pristine, true);
    assert.equal(page.entity.restoreRevision, null);
    assert.equal(await page.save(stale), false);
    assert.deepEqual(calls.map(call => call.operation), ["restore"]);
    assert.deepEqual(invalidated, ["/settings"]);
  });

  test(prefix + " settings ignore a late readback failure after switching records", async () => {
    const { page, detail, invalidated } = await settingsFixture("Tenant", "blue");
    page.entity.restoreRevision = "v1";
    const originalQuery = page.apollo.query;
    const loading = Promise.withResolvers();
    const stale = Promise.withResolvers();
    page.apollo.query = () => ({ firstValuePromise: () => { loading.resolve(); return stale.promise; } });
    const restored = page.restoreInheritance();
    await loading.promise;
    page.apollo.query = originalQuery;
    Object.assign(detail, { name: "other", value: "next" });
    page.params.set({ name: detail.name });
    await page.onRouted(page.params());
    stale.reject(new Error("Offline"));
    await restored;
    assert.equal(page.readbackFailed(), false);
    assert.equal(page.entity.name, "other");
    assert.equal(page.entityForm.value.value, "next");
    assert.deepEqual(invalidated, ["/settings"]);
  });

  test(prefix + " settings reset the visible editor and the form to the latest successful save", async () => {
    const { page } = await settingsFixture("Global", null);
    page.schema.properties.value.ui.change("B");
    page.sf.value.value = "B";
    const saving = submitEditor(page);
    assert.equal(page.saving, true);
    await saving;
    assert.equal(page.dirty, false);
    page.schema.properties.value.ui.change("C");
    page.sf.value.value = "C";
    assert.equal(page.dirty, true);
    page.resetValue();
    assert.equal(page.sf.value.value, "B");
    assert.equal(page.entityForm.controls.value.value, "B");
    assert.equal(page.dirty, false);
  });

  test(prefix + " lets a password administrator reset a listed account without editing the profile", async () => {
    const fixture = editorFixture();
    const events = [];
    const can = key => ["identity_query_users", "identity_mutation_resetUserPassword"].includes(key);
    const { ResetUserPasswordModalComponent } = loadEditor(file("identity/components/modals/reset-user-password-modal.component.ts"), {
      ...fixture, ModalComponentBase: class { success() { events.push("closed"); } }, Input: () => () => {},
      ACLService: { can }, GEEX_I18N: { Identity: { user: { resetSuccess: "reset" } } },
      NzMessageService: { success: text => events.push(text) }, passwordDigest: () => "digest",
    });
    const { UserListPage } = loadEditor(file("identity/pages/user/list.page.ts", "identity/user/pages/user-list.page.ts"), {
      ...fixture, ResetUserPasswordModalComponent, computed: fn => fn,
      RoutedListComponent: class {
        sortDirection() { return undefined; }
        I18N = { Common: { list: {}, action: {} }, Identity: { user: {}, permission: {} } };
        modal = { createStatic: (type, args) => ({ subscribe: () => { events.push(Object.assign(new type(), args)); } }) };
      },
    });
    const actions = new UserListPage().columns().find(column => column.buttons).buttons.filter(action => can(action.acl));
    const reset = actions.find(button => button.acl === "identity_mutation_resetUserPassword");
    reset.click({ id: "u1", username: "operator" });
    const modal = events.shift();
    assert.equal(modal.username, "operator");
    modal.password = "input";
    modal.mutation = { run: async (_, { request }, check) => {
      assert.deepEqual({ ...request }, { userId: "u1", password: "digest" });
      return check({ resetUserPassword: { id: "u1" } });
    } };
    await modal.submit();
    assert.equal(modal.password, "");
    assert.deepEqual(events, ["reset", "closed"]);
  });

  test(prefix + " profile keeps organizations nested across a gap in the membership path", () => {
    const shared = orgTreeFixture();
    class Organizations extends Array {
      distinctBy(key) { return [...new Map(this.map(row => [key(row), row])).values()]; }
    }
    const orgs = new Organizations({ code: "HQ.A.B", name: "Branch", allParentOrgs: [{ code: "HQ", name: "Office" }] });
    const { MyProfilePage } = loadEditor(profile, {
      ...shared, geex: { authentication: { user: () => ({ orgs }) } }, environment: { auth: {} },
      toSignal: shared.signal, RoutedComponent: class { route = { fragment: { subscribe() {} } }; },
    });
    const nodes = new MyProfilePage().nodes$();
    assert.deepEqual(Array.from(nodes, node => node.key), ["HQ"]);
    assert.deepEqual(Array.from(nodes[0].children, node => node.key), ["HQ.A.B"]);
  });

  test(prefix + " refuses to clear the password dialog while a submission is pending", () => {
    const { MyProfilePage } = loadEditor(profile, editorFixture());
    const page = Object.assign(Object.create(MyProfilePage.prototype), {
      data: { originPassword: "old", newPassword: "input" }, confirmPassword: "input", isVisible: true,
      mutation: { pending: () => true },
    });
    page.handleCancel();
    assert.equal(page.isVisible, true);
    assert.equal(page.data.newPassword, "input");
    page.mutation.pending = () => false;
    page.handleCancel();
    assert.equal(page.isVisible, false);
    assert.equal(page.data.newPassword, undefined);
  });

  test(prefix + " acknowledges exactly the users submitted for organization assignment", async () => {
    const { AddUserModalComponent } = loadEditor(file("identity/components/modals/add-user-modal.component.ts"), {
      ...editorFixture(), ModalComponentBase: class {}, Input: () => () => {},
    });
    const result = Promise.withResolvers();
    const selected = [{ id: "alice", orgCodes: ["a"] }];
    const modal = Object.assign(Object.create(AddUserModalComponent.prototype), {
      organization: { id: "selected", code: "b" }, acl: { can: () => true }, selectedData: selected,
      success: ids => { modal.confirmed = [...ids]; }, mutation: { run: async (_, vars, ok) => {
        assert.deepEqual(JSON.parse(JSON.stringify(vars.request)), {
          organization: { id: "selected", code: "b" }, userIds: ["alice"], add: true,
        });
        const data = await result.promise;
        return ok(data) ? data : undefined;
      } },
    });
    const save = modal.save();
    modal.selectedData = [{ id: "bob", orgCodes: [] }];
    result.resolve({ changeOrganizationMembers: true });
    await save;
    assert.deepEqual(modal.confirmed, ["alice"]);
  });

  test(prefix + " keeps the token visible through a pending rotation and reports clipboard errors", async () => {
    const shared = editorFixture();
    const events = [];
    const navigator = { clipboard: { writeText: () => { throw new Error("denied"); } } };
    const { MyProfilePage } = loadEditor(profile, shared, [], { navigator });
    const rotation = Promise.withResolvers();
    let pending = false;
    const page = Object.assign(Object.create(MyProfilePage.prototype), {
      isTokenModalVisible$: shared.signal(false), generatedToken$: shared.signal(""), tokenExpireDays$: shared.signal(7),
      I18N: { Identity: { profile: { tokenGenerateSuccess: "created", tokenCopied: "copied", tokenCopyFailed: "denied" } } },
      msgSrv: { success: text => events.push(text), error: text => events.push(text) },
      validTokenLifetime: () => true, loadSecurity: async () => {},
      mutation: { pending: () => pending, run: async () => {
        pending = true;
        try { return await rotation.promise; } finally { pending = false; }
      } },
    });
    page.showTokenModal();
    const save = page.handleGenerateToken();
    page.handleTokenModalCancel();
    rotation.resolve({ generatePersonalAccessToken: { token: "sample" } });
    await save;
    assert.equal(page.isTokenModalVisible$(), true);
    assert.equal(page.generatedToken$(), "sample");
    await page.copyToken();
    assert.deepEqual(events, ["created", "denied"]);
    const copy = Promise.withResolvers();
    navigator.clipboard.writeText = text => { assert.equal(text, "sample"); return copy.promise; };
    const copying = page.copyToken();
    assert.deepEqual(events, ["created", "denied"]);
    copy.resolve();
    await copying;
    assert.deepEqual(events, ["created", "denied", "copied"]);
    page.handleTokenModalCancel();
    assert.equal(page.isTokenModalVisible$(), false);
    assert.equal(page.generatedToken$(), "");
  });

  test(prefix + " guards direct list, create and edit routes with the operation permission", () => {
    const aclCanActivate = () => {}, canLeaveGeexEdit = () => {};
    const AppPermission = new Proxy({}, { get: (_, key) => key });
    const bindings = { AppPermission, aclCanActivate, canLeaveGeexEdit,
      tenantPermissions: { query: "multiTenant_query_tenants" }, multiTenantEnabledCanMatch: () => true };
    const identity = file("identity/pages", "identity");
    const entries = [
      [path.join(identity, "org/org.routes.ts"), "orgRoutes", "identity_query_orgs"],
      [file("multi-tenant/pages/multi-tenant-list.routes.ts", "tenant/tenant.routes.ts"), platform ? "tenantRoutes" : "multiTenantListRoutes", "multiTenant_query_tenants"],
      [path.join(identity, "user/user.routes.ts"), "userRoutes", "identity_query_users", "identity_mutation_createUser", "identity_mutation_editUser"],
      [path.join(identity, "role/role.routes.ts"), "roleRoutes", "identity_query_roles", "identity_mutation_createRole", "identity_mutation_editRole"],
    ];
    if (platform) entries.push([file("todo/todo.routes.ts"), "todoRoutes", "todo_query_todoItem", "todo_mutation_createTodoItem", "todo_mutation_editTodoItem"]);
    else entries.push([file("audit-logs/pages/audit-logs-pages.routes.ts"), "auditLogsPagesRoutes", "AuditLogs_query_auditLogs"],
      [file("background-job/pages/background-job-pages.routes.ts"), "backgroundJobPagesRoutes", "BackgroundJob_query_jobState"]);
    for (const [source, key, list, create, edit] of entries) {
      const routes = loadEditor(source, bindings)[key];
      for (const [route, permission] of [["", list], ["edit", create], ["edit/:id", edit]]) {
        if (!permission) continue;
        const entry = routes.find(r => r.path === route);
        assert.ok(entry?.canActivate?.includes(aclCanActivate), source + "/" + route);
        if (permission === "multiTenant_query_tenants") assert.ok(entry.canMatch.includes(bindings.multiTenantEnabledCanMatch));
        if (route === "edit/:id" && key === "roleRoutes") {
          assert.equal(entry.data.guard, list);
          assert.equal(entry.canActivate.length, 2);
        } else if (route === "edit/:id") {
          assert.equal(entry.data.guard.mode, "allOf");
          assert.deepEqual([...entry.data.guard.role], [list, permission]);
        } else assert.equal(entry.data.guard, permission);
        assert.equal(entry.data.guard_url, "/exception/403");
        if (route) assert.ok(entry.canDeactivate.includes(canLeaveGeexEdit));
      }
    }
  });


  test(prefix + " requires query access and the matching edit or role grant permission", () => {
    const fixture = editorFixture();
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    const { ACLService } = angular("@delon/acl");
    for (const [name, operation] of [["user", "User"], ["role", "Role"]]) {
      const module = file("identity/pages/" + name, "identity/" + name);
      const acl = Object.assign(Object.create(ACLService.prototype), { options: {}, roles: [], abilities: [] });
      const routes = loadEditor(path.join(module, name + ".routes.ts"), {
        ...fixture, ACLService, inject: token => token === ACLService ? acl : { parseUrl: () => false },
      })[name + "Routes"];
      const can = target => {
        const route = routes.find(route => route.path === target);
        return acl.can(route.data.guard) && route.canActivate.slice(1).every(guard => guard() === true);
      };
      const read = "identity_query_" + name + "s", edit = "identity_mutation_edit" + operation;
      acl.roles = [read];
      assert.equal(can(""), true);
      assert.equal(can("edit/:id"), false);
      acl.roles = [edit];
      assert.equal(can("edit/:id"), false);
      acl.roles = [read, edit];
      assert.equal(can("edit/:id"), true);
      acl.roles = [read, "authorization_mutation_authorize"];
      assert.equal(can("edit/:id"), name === "role");
      acl.roles = ["identity_mutation_create" + operation];
      assert.equal(can("edit"), true);
      assert.equal(can("edit/:id"), false);
    }
  });

  test(prefix + " blocks footer and Enter while the organization change is checked", async () => {
    const fixture = editorFixture();
    const rx = createRequire(path.join(libs, "geex-angular/package.json"))("rxjs");
    const base = path.join(libs, "geex-angular/src/delon/base");
    const element = { inert: false };
    let config, watch;
    const modal = {
      afterClose: new rx.Subject(), getElement: () => element, getState: () => 1,
      updateConfig: options => config = options, triggerOk: () => config.nzOnOk(),
    };
    const bindings = {
      ...fixture, ...rx, GEEX_I18N: { ...geexI18nPacks["en-us"], Common: { list: { name: "Name" } }, Identity: { org: {} } },
      NzModalState: { OPEN: 1 }, Injector: { get: key => key }, NzModalRef: modal, NzModalService: { openModals: [modal] },
      GeexDataChanges: { watch: (_, options) => watch = options }, afterNextRender: fn => fn(), Input: () => () => {},
      updateOrg: "update", orgs: "orgs",
    };
    Object.assign(bindings, loadEditor(path.join(base, "form-modal.ts"), bindings));
    Object.assign(bindings, loadEditor(path.join(base, "modal.component.base.ts"), bindings));
    const { OrgEditModalComponent } = loadEditor(file("identity/components/modals/org-edit-modal.component.ts"), bindings);
    const task = Promise.withResolvers(), sent = [], org = { id: "1", name: "A", code: "B", revision: "v1" };
    const editor = Object.assign(new OrgEditModalComponent(), {
      org, apollo: { query: () => ({ firstValuePromise: () => task.promise }) },
      mutation: { pending: () => false, run: async (_, args) => { sent.push(args); } },
    });
    editor.ngOnInit();
    editor.org.name = "Changed";
    const check = watch.check(() => true);
    await modal.triggerOk();
    assert.equal(sent.length, 0);
    assert.equal(config.nzFooter[1].disabled(), true);
    task.resolve({ data: { orgs: { totalCount: 1, items: [org] } } });
    await check;
    assert.equal(config.nzFooter[1].disabled(), false);
    await modal.triggerOk();
    assert.equal(sent.length, 1);
  });

  test(prefix + " reloads the exact organization before permitting another rename", async () => {
    const { OrgEditModalComponent } = loadEditor(file("identity/components/modals/org-edit-modal.component.ts"), {
      ...editorFixture(), Input: () => () => {}, updateOrg: "update", orgs: "orgs",
      GEEX_I18N: { ...geexI18nPacks["en-us"], Common: { list: { name: "Name" } }, Identity: { org: {} } },
      ModalComponentBase: class { watchChanges() {} configureForm(options) { this.options = options; } },
    });
    let accept = false, fresh;
    const writes = [];
    const original = { id: "org", code: "A", name: "Old", revision: "v1" };
    const page = Object.assign(new OrgEditModalComponent(), {
      org: original, apollo: { query: options => ({ firstValuePromise: async () => {
        assert.equal(options.variables.filter.id.eq, original.id);
        assert.equal(options.fetchPolicy, "no-cache");
        if (!fresh) throw Error("offline");
        return { data: { orgs: { totalCount: 1, items: [fresh] } } };
      } }) },
      mutation: { pending: () => false, conflicted: true, reviewChanges: async () => accept ? "refresh" : "keep",
        run: async (_, { request }) => { writes.push({ ...request }); } },
    });
    page.ngOnInit();
    page.org.name = "Mine";
    await page.submit();
    accept = true;
    await page.submit();
    assert.equal(page.org.name, "Mine");
    assert.deepEqual(writes, [{ id: "org", revision: "v1", name: "Mine" }]);
    fresh = { ...original, revision: "v2", name: "Other" };
    page.org.name = "";
    assert.equal(page.options.disabled(), false);
    await page.options.save();
    assert.equal(page.org.name, "Other");
    assert.equal(page.dirty, false);
    assert.equal(writes.length, 1);
    page.org.name = "Revised";
    accept = false;
    await page.submit();
    assert.deepEqual(writes[1], { id: "org", revision: "v2", name: "Revised" });
  });

  test(prefix + " stops resubmitting a deleted organization before its notification arrives", async () => {
    const fixture = editorFixture();
    let reads = 0, writes = 0;
    const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), {
      ...fixture, firstValueFrom: value => value,
      Apollo: { mutate: async () => {
        writes++;
        throw { errors: [{ extensions: { code: "NotFound" } }] };
      } },
    });
    const { OrgEditModalComponent } = loadEditor(file("identity/components/modals/org-edit-modal.component.ts"), {
      ...fixture, GeexMutation, Input: () => () => {}, updateOrg: parse("mutation Update { updateOrg { id } }"), orgs: "orgs",
      GEEX_I18N: { ...geexI18nPacks["en-us"], Identity: { org: {} } }, NzMessageService: { error() {} },
      ModalComponentBase: class { watchChanges() {} configureForm(options) { this.options = options; } },
      Apollo: { query: ({ variables }) => ({ firstValuePromise: async () => {
        reads++;
        assert.equal(variables.filter.id.eq, "org");
        return { data: { orgs: { totalCount: 0, items: [] } } };
      } }) },
    });
    const page = new OrgEditModalComponent();
    page.org = { id: "org", code: "A", name: "Old", revision: "v1" };
    page.ngOnInit();
    page.org.name = "Mine";
    await page.options.save();
    await page.options.save();
    assert.equal(writes, 1);
    assert.equal(reads, 2);
    assert.equal(page.org.name, "Mine");
    assert.equal(page.org.revision, "v1");
    assert.equal(page.dirty, true);
  });

  test(prefix + " keeps an unchanged organization open until a rename succeeds", async () => {
    const events = [];
    const { OrgEditModalComponent } = loadEditor(file("identity/components/modals/org-edit-modal.component.ts"), {
      ...editorFixture(), Input: () => () => {}, updateOrg: "updateOrg",
      GEEX_I18N: { ...geexI18nPacks["en-us"], Identity: { org: {} } },
      NzMessageService: { info: message => events.push(message) },
      ModalComponentBase: class { watchChanges() {}
        configureForm(options) { this.options = options; }
        success(value) { events.push(value); }
      },
    });
    const page = Object.assign(new OrgEditModalComponent(), {
      org: { id: "o", revision: "row", code: "A", name: "Branch" },
      notify: { success: () => events.push("success"), error: () => events.push("error") },
      mutation: { pending: () => false, run(action, { request }, confirm) {
        events.push({ ...request });
        const data = { [action]: { id: "o", code: "A", name: request.name } };
        return confirm(data) ? data : undefined;
      } },
    });
    page.ngOnInit();
    await page.options.save();
    assert.deepEqual(events, ["No changes to save."]);
    page.org.name = "New";
    await page.options.save();
    assert.deepEqual(events.slice(1), [{ id: "o", revision: "row", name: "New" }, { id: "o", code: "A", name: "New" }, "success"]);
  });

  test(prefix + " creates a child organization from its full code without a parent input", async () => {
    const requests = [];
    const fixture = editorFixture();
    const { OrgEditModalComponent } = loadEditor(file("identity/components/modals/org-edit-modal.component.ts"), {
      ...fixture, ModalComponentBase: class { watchChanges() {} configureForm() {} success() {} },
      GEEX_I18N: { Identity: { org: {} } }, Input: () => () => {},
      geex: { identity: { init: async () => {} } }, createOrg: "create", updateOrg: "update",
    });
    const save = async org => {
      const page = Object.assign(new OrgEditModalComponent(), {
        org, notify: { success() {}, error() {} },
        mutation: { pending: () => false, run(action, { request }) { requests.push([action, { ...request }]); return true; } },
      });
      page.ngOnInit();
      if (org.id) page.org.name = "New";
      await page.submit();
    };
    await save({ code: "A.B", name: "Branch", parentCode: "wrong" });
    assert.deepEqual(requests, [["create", { code: "A.B", name: "Branch" }]]);
    for (const code of ["", " ", ".B", "A.", "A..B", "A. .B"]) await save({ code, name: "Invalid" });
    assert.equal(requests.length, 1);
    await save({ id: "o", revision: "row", code: "A.B", name: "Branch", parentOrgCode: "A" });
    assert.deepEqual(requests[1], ["update", { id: "o", revision: "row", name: "New" }]);
  });

  function organizationList(fixture, events) {
    const { OrgListComponent } = loadEditor(file("identity/pages/org/list.page.ts", "identity/org/pages/org-list.page.ts"), {
      ...fixture, orgDeletionScope: "scope", deleteOrg: "deleteOrg", firstValueFrom: async value => value,
      isGeexConflict: loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), fixture).isGeexConflict,
      RoutedListComponent: class extends listBase(fixture) {
        I18N = { ...geexI18nPacks["en-us"], Common: { action: { delete: "Delete" } }, ...fixture.GEEX_I18N };
        router = { url: "/identity/org" };
        params = fixture.signal({});
        constructor() {
          super();
          const clear = this.selection.clear.bind(this.selection);
          this.selection.clear = () => { clear(); events.push("clear"); };
          this.selection.summary = labels => labels.crossSelection.replace("{count}", "2");
        }
        loading = fixture.signal(false);
        setPage() { this.data.set([]); events.push("list"); }
        msgSrv = { success: () => events.push("saved"), error: () => events.push("error") };
        apollo = { query: () => ({ firstValuePromise: async () => ({ data: { orgDeletionScope: ["o", "child"] } }) }) };
        nzModalSrv = { confirm: config => ({ afterClose: config.nzOnOk() }) };
        mutation = { pending: () => false, run: async (op, variables, ok) => {
          events.push(op);
          return ok({ deleteOrg: true });
        } };
        refresh() { events.push("list"); }
      },
    });
    return Object.assign(new OrgListComponent(), { loadPage: async () => ({ items: [], totalCount: 0 }) });
  }

  test(prefix + " confirms all descendants once, keeps the selection on cancellation or rejection and retries with a fresh scope", async () => {
    const events = [];
    const page = organizationList({ ...editorFixture(), geex: { identity: { refreshAfterOrgSave: () => events.push("cache") } } }, events);
    const selected = [{ id: "o", name: "<Root>", revision: "root-v" }, { id: "child", revision: "child-v" }];
    page.selectedData = () => selected;
    const dictionary = lang => ({
      ...page.I18N, ...geexI18nPacks[lang.toLowerCase()],
      Identity: loadEditor(file("identity/i18n/" + lang + ".ts", "../core/i18n/" + lang + "/identity.ts"), {}).default,
    });
    page.I18N = dictionary("zh-CN");
    let expectedIds = ["o", "child", "hidden"];
    let accept = false, confirmed = false;
    const titles = [], calls = [];
    page.apollo.query = ({ query, variables, fetchPolicy, errorPolicy }) => {
      assert.deepEqual([query, fetchPolicy, errorPolicy], ["scope", "no-cache", "none"]);
      assert.deepEqual([...variables.ids], titles.length ? ["o", "child"] : ["o"]);
      return { firstValuePromise: async () => ({ data: { orgDeletionScope: expectedIds } }) };
    };
    page.nzModalSrv.confirm = config => {
      titles.push(config.nzTitle);
      return { afterClose: accept ? config.nzOnOk() : config.nzOnCancel() };
    };
    page.mutation.run = async (op, variables, ok) => {
      calls.push([op, Array.from(variables.targets, row => [row.id, row.revision]), [...variables.expectedIds]]);
      return ok({ deleteOrg: confirmed });
    };
    assert.equal(await page.batchDelete(selected[0]), false);
    assert.match(titles[0], /&lt;Root&gt;.*全部下级.*3 个组织/);
    assert.deepEqual(calls, []);
    page.I18N = dictionary("en-US");
    accept = true;
    assert.equal(await page.batchDelete(), false);
    assert.match(titles[1], /2 selected across pages.*descendants.*3/);
    assert.deepEqual(calls, [["deleteOrg", [["o", "root-v"], ["child", "child-v"]], ["o", "child", "hidden"]]]);
    assert.deepEqual(events, []);
    expectedIds = ["o", "child", "replacement"];
    confirmed = true;
    assert.equal(await page.batchDelete(), true);
    assert.deepEqual(calls[1], ["deleteOrg", [["o", "root-v"], ["child", "child-v"]], expectedIds]);
    assert.deepEqual(events, ["clear", "saved", "list", "cache"]);
  });

  test(prefix + " refreshes a conflicting deletion scope only after confirmation", async () => {
    const events = [];
    const page = organizationList({ ...editorFixture(), geex: { identity: { refreshAfterOrgSave: () => events.push("cache") } } }, events);
    page.I18N.Identity = { org: { confirmDelete: "Delete {name}" } };
    let accepted = false;
    Object.assign(page.mutation, { conflicted: true, run: async () => undefined, confirmRefresh: async () => accepted });
    const item = { id: "o", name: "old", revision: "v1" };
    assert.equal(await page.batchDelete(item), false);
    assert.deepEqual(events, []);
    accepted = true;
    assert.equal(await page.batchDelete(item), false);
    assert.deepEqual(events, ["clear", "list", "cache"]);
    page.nzModalSrv.confirm = () => ({ afterClose: Promise.resolve() });
    assert.equal(await page.batchDelete(item), false);
    assert.equal(events.length, 3, "closing a later dialog must not reuse a previous conflict");
    page.apollo.query = () => ({ firstValuePromise: async () => { throw { status: 409 }; } });
    assert.equal(await page.batchDelete(item), false);
    assert.deepEqual(events.slice(3), ["clear", "list", "cache"]);
  });

  for (const [state, expected] of [["same", "dialog"], ["changed", "list"], ["rejected", "review"]]) {
    test(prefix + " checks notification results before showing the deletion preview / " + state, async () => {
      const events = [];
      const page = organizationList(editorFixture(), events);
      page.I18N.Identity = { org: { confirmDelete: "Delete {name}", confirmBatchDelete: "Delete {selection}" } };
      const row = { id: "o", name: "Root", revision: "v1" };
      page.data.set([row]);
      page.total.set(1);
      if (state === "rejected") page.selection.check(page.data(), [row]);
      page.mutation.confirmRefresh = async () => { events.push("review"); return false; };
      const read = Promise.withResolvers(), scope = Promise.withResolvers();
      page.loadPage = () => read.promise;
      page.apollo.query = () => ({ firstValuePromise: () => scope.promise });
      page.nzModalSrv.confirm = config => { events.push("dialog"); return { afterClose: config.nzOnCancel() }; };
      const notification = page.checkDataChange();
      const preview = page.batchDelete(state === "rejected" ? undefined : row);
      read.resolve({ items: [{ ...row, revision: state === "same" ? "v1" : "v2" }], totalCount: 1 });
      await notification;
      scope.resolve({ data: { orgDeletionScope: ["o"] } });
      assert.equal(await preview, false);
      assert.deepEqual(events, [expected]);
    });
  }

  test(prefix + " rejects incomplete or stale deletion previews without opening a dialog", async () => {
    const events = [];
    const page = organizationList(editorFixture(), events);
    page.selectedData = page.params;
    page.params.set([{ id: "o", revision: "v1" }]);
    page.nzModalSrv.confirm = () => assert.fail("Unexpected confirmation");
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { orgDeletionScope: ["another"] } }) });
    assert.equal(await page.batchDelete(), false);
    const preview = Promise.withResolvers();
    page.apollo.query = () => ({ firstValuePromise: () => preview.promise });
    const request = page.batchDelete();
    assert.equal(await page.batchDelete(), false);
    page.params.set([{ id: "another" }]);
    preview.resolve({ data: { orgDeletionScope: ["o"] } });
    assert.equal(await request, false);
    assert.equal(page.confirmingDeletion(), false);
    assert.deepEqual(events, ["error"]);
  });

  for (const mode of ["create", "edit", "delete"]) {
    test(prefix + " keeps a confirmed organization " + mode + " when cache refresh fails and retries only the cache", async () => {
      const events = [];
      let stale = true;
      const geex = { identity: { refreshAfterOrgSave: async saved => {
        if (saved) events.push({ ...saved });
        events.push("cache");
        if (stale) throw new Error("usersCache failed");
      } } };
      const labels = { confirmDelete: "Delete {name}", createSuccess: "created", editSuccess: "edited", createFailed: "failed", editFailed: "failed" };
      const fixture = { ...editorFixture(), geex, GEEX_I18N: { Identity: { org: labels } } };
      const source = file("identity/components/modals/org-edit-modal.component.ts");
      const { OrgEditModalComponent } = loadEditor(source, {
        ...fixture, Input: () => () => {}, createOrg: "createOrg", updateOrg: "updateOrg",
        ModalComponentBase: class { watchChanges() {}
          configureForm(options) { this.options = options; }
          success(value) { this.result = value; }
        },
      });
      const list = organizationList({ ...fixture, OrgEditModalComponent }, events);
      const open = async (type, { org }) => {
        const modal = Object.assign(new type(), {
          org, notify: { success: message => events.push(message), error: message => events.push(message) },
          mutation: { pending: () => false, run: async (op, _, confirm) => {
            events.push(op);
            const data = { [op]: { id: "o", code: "A", name: "Updated" } };
            return confirm(data) ? data : undefined;
          } },
        });
        modal.ngOnInit();
        Object.assign(modal.org, { code: "A", name: "Updated" });
        await modal.options.save();
        return modal.result;
      };
      list.modal = list.modalSrv = { createStatic: open };
      const row = { id: "o", revision: "row", code: "A", name: "Original" };
      if (mode === "delete") assert.equal(await list.batchDelete(row), true);
      else if (mode === "edit") await list.edit(row);
      else await list.add();
      const saved = mode === "delete" ? ["deleteOrg", "clear", "saved", "list"] : mode === "edit" ? ["updateOrg", "edited", "clear", "list"] : ["createOrg", "created", "list"];
      if (mode !== "delete") saved.push({ id: "o", code: "A", name: "Updated" });
      assert.deepEqual(events, [...saved, "cache"]);
      assert.equal(list.cacheFailed(), true);
      stale = false;
      await list.refreshCache();
      assert.deepEqual(events, [...saved, "cache", "cache"]);
      assert.equal(list.cacheFailed(), false);
      assert.match(read(source), /\(ngSubmit\)="nzModalRef.triggerOk\(\)"/);
    });
  }

  const tenantRoot = file("multi-tenant", "tenant");
  const tenantEditor = async (unavailable = false) => {
    const fixture = tenantBindings(tenantRoot);
    const { TenantEditComponent } = loadEditor(file("multi-tenant/components/tenant-edit/tenant-edit.component.ts", "tenant/components/tenant-edit/tenant-edit.component.ts"), {
      ...fixture, AppPermission: { Read: "Read", Edit: "Edit" }, editTenant: "edit", tenantPermissionOptions: "options",
      GEEX_I18N: { MultiTenant: { edit: {} }, Geex: {} }, firstValueFrom: value => value,
      ModalComponentBase: class { configureForm() {} watchChanges(_, busy, check) { this.watch = check; } success() { this.closed = true; } },
    });
    const page = new TenantEditComponent();
    page.tenant = { id: "t", code: "east", name: "Old" };
    const options = {
      tenantName: "Renamed", tenantRevision: "r1", availablePermissions: ["Read", "Edit"], allowedPermissions: ["Read"],
      version: "v1", requiresConfirmation: false, roles: [],
    };
    const calls = [];
    let accept = false, response = { data: { tenantPermissionOptions: options } };
    page.apollo = { query: () => unavailable && !accept ? Promise.reject(new Error("offline")) : Promise.resolve(response) };
    page.mutation = {
      pending: () => false, conflicted: true, confirmRefresh: async () => accept,
      run: async (_, { request }) => { calls.push(request); },
    };
    page.ngOnInit();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(page.options()?.version, unavailable ? undefined : "v1");
    return { page, options, calls, reload: value => { accept = true; response = value; } };
  };

  test(prefix + " whitespace does not restore a superseded name after a failed first read", async () => {
    const { page, options, reload, calls } = await tenantEditor(true);
    page.name.setValue(" Old ");
    page.name.markAsDirty();
    page.mutation.reviewChanges = () => assert.fail("No rename to review");
    reload({ data: { tenantPermissionOptions: { ...options, tenantName: "Peer", tenantRevision: "r2" } } });
    await page.loadPermissions();
    assert.equal(page.name.value, "Peer");
    assert.equal(page.invalid, true);
    assert.equal(calls.length, 0);
  });

  test(prefix + " retrying the first tenant read keeps the draft and reviews a conflicting rename", async () => {
    for (const latest of ["Old", "Peer"]) {
      const { page, options, reload, calls } = await tenantEditor(true);
      page.name.setValue("Mine");
      page.name.markAsDirty();
      let prompts = 0;
      page.mutation.reviewChanges = async ([row]) => {
        prompts++;
        assert.deepEqual([row.baseline, row.latest, row.draft], ["Old", latest, "Mine"]);
        return "keep";
      };
      reload({ data: { tenantPermissionOptions: { ...options, tenantName: latest } } });
      await page.loadPermissions();
      assert.equal(page.name.value, "Mine");
      assert.equal(page.name.dirty, true);
      assert.equal(prompts, latest === "Old" ? 0 : 1);
      assert.equal(page.options()?.tenantRevision, latest === "Old" ? "r1" : undefined);
      assert.equal(calls.length, 0);
    }
  });

  test(prefix + " a tenant rename needs one explicit review and the newly reviewed revision", async () => {
    const { page, options, calls, reload } = await tenantEditor();
    page.name.setValue("Mine");
    let prompts = 0;
    page.mutation.reviewChanges = async ([row], allow) => {
      assert.equal(row.baseline, "Renamed");
      assert.equal(row.latest, "Peer");
      assert.equal(allow, true);
      return ++prompts === 1 ? "keep" : "overwrite";
    };
    reload({ data: { tenantPermissionOptions: { ...options, tenantName: "Peer", tenantRevision: "r2", version: "v2" } } });
    await page.watch(() => true);
    await page.watch(() => true);
    assert.equal(prompts, 1);
    assert.equal(page.name.value, "Mine");
    assert.equal(page.options().tenantRevision, "r1");
    await page.submit();
    assert.equal(calls.length, 0);
    assert.equal(page.options().tenantRevision, "r2");
    page.mutation.conflicted = false;
    await page.submit();
    assert.equal(calls[0].revision, "r2");
    assert.equal(calls[0].name, "Mine");
    assert.equal(calls[0].permissionLimit, undefined);
  });

  test(prefix + " tenant availability uses the impact shown and never retries a stale decision", async () => {
    const { TenantAvailabilityComponent } = loadEditor(file("multi-tenant/components/tenant-availability/tenant-availability.component.ts", "tenant/components/tenant-availability/tenant-availability.component.ts"), {
      ...tenantBindings(tenantRoot), ModalComponentBase: class {}, setTenantAvailability: "set",
    });
    const page = new TenantAvailabilityComponent();
    const writes = [];
    page.tenant = { code: "east", name: "East" };
    page.isEnabled = false;
    let version = "one", accept = false;
    page.I18N = {
      Common: { action: { disable: "Disable" } },
      MultiTenant: { impact: { disableTitle: "Disable {name}" } },
    };
    page.apollo = { query: async () => ({ data: { tenantImpact: {
      code: "east", name: version === "one" ? "A & B" : "New", isEnabled: true, version,
    } } }) };
    page.mutation = { pending: () => false, run: async (_, vars) => { writes.push(vars.version); },
      conflicted: true, confirmRefresh: async () => accept };
    await page.loadImpact();
    version = "two";
    await page.submit();
    await page.submit();
    assert.deepEqual(writes, ["one"]);
    assert.equal(page.impact().name, "A & B");
    assert.equal(page.previewTitle, "Disable A & B");
    accept = true;
    await page.submit();
    assert.deepEqual(writes, ["one"]);
    await page.submit();
    assert.deepEqual(writes, ["one", "two"]);
    assert.equal(page.impact().name, "New");
    assert.equal(page.previewTitle, "Disable New");
  });

  test(prefix + " editing tenant permissions after a rename never resubmits the list name", async () => {
    const { page, calls } = await tenantEditor();
    page.selected = ["Read", "Edit"];
    await page.submit();
    assert.equal(calls[0].name, undefined);
    assert.equal(calls[0].permissionLimit.version, "v1");
    assert.equal(page.name.value, "Renamed");
  });

  test(prefix + " a tenant conflict keeps the draft until refresh succeeds", async () => {
    const { page, options, calls, reload } = await tenantEditor();
    page.name.setValue("Draft");
    page.selected = ["Read", "Edit"];
    await page.submit();
    assert.equal(page.name.value, "Draft");
    assert.equal(calls[0].name, "Draft");
    reload({ error: new Error("offline"), data: { tenantPermissionOptions: { ...options, tenantName: "Partial" } } });
    await page.submit();
    assert.equal(page.name.value, "Draft");
    assert.deepEqual([...page.selected], ["Read", "Edit"]);
    assert.equal(page.options().version, "v1");
    reload({ data: { tenantPermissionOptions: { ...options, tenantName: "North", version: "v2" } } });
    await page.submit();
    assert.equal(page.name.value, "North");
    assert.equal(page.invalid, true);
    assert.equal(page.options().version, "v2");
    assert.deepEqual([...page.selected], ["Read"]);
    assert.equal(calls.length, 1);
  });

  test(prefix + " a role permission conflict keeps the draft until refresh succeeds", async () => {
    const { page, calls } = await roleEditor({ id: "r", name: "Operators", permissions: ["Read"] });
    const draft = page.entityForm;
    draft.controls.permissions.setValue(["Edit"]);
    let refresh = false;
    page.I18N.Geex = { editLoadFailed: "failed" };
    page.msgSrv = { error() {} };
    page.I18N.Common = { list: { name: "Name" } };
    Object.assign(page.mutation, { conflicted: true, reviewChanges: async (_, allow) => { assert.equal(allow, false); return refresh ? "refresh" : "keep"; } });
    await page.save(draft);
    assert.equal(page.entityForm, draft);
    refresh = true;
    page.apollo = { query: () => ({ firstValuePromise: async () => { throw new Error("offline"); } }) };
    await page.save(draft);
    assert.equal(page.entityForm, draft);
    assert.deepEqual([...draft.value.permissions], ["Edit"]);
    page.apollo = { query: () => ({ firstValuePromise: async () => ({
      data: { roles: { items: [{ id: "r", name: "New", revision: "fresh", permissions: ["Query"] }] } },
    }), data: { roleAssignablePermissions: ["Edit", "Query"] } }) };
    await page.save(draft);
    assert.notEqual(page.entityForm, draft);
    assert.deepEqual([...page.entityForm.value.permissions], ["Query"]);
    assert.equal(page.entityForm.value.name, "New");
    assert.equal(calls.length, 1);
  });

  const roleEditor = async (entity, available = ["Read"]) => {
    if (entity) entity = { ...entity, revision: "prior" };
    const fixture = editorFixture();
    const { RoleEditComponent } = loadEditor(file("identity/pages/role/edit.page.ts", "identity/role/pages/role-edit.page.ts"), {
      ...fixture, firstValueFrom: value => value, AuthorizeTargetType: { Role: "role" }, createRole: "create", updateRole: "update", authorize: "authorize",
    }, [path.join(libs, "geex-angular/src/extensions/array.extension.ts")]);
    const page = new RoleEditComponent();
    page.params.set({ id: entity?.id });
    page.apollo = { query: ({ variables }) => "roleId" in variables
      ? { data: { roleAssignablePermissions: available } }
      : { firstValuePromise: async () => ({ data: { roles: { items: [entity] } } }) } };
    await page.onRouted(page.params());
    const calls = [];
    let allowGrant = false;
    page.confirmPermissions = async () => ({ permissionRevision: "confirmed" });
    page.mutation = { run: async (name, { request }, success) => {
      calls.push([name, { ...request, ...(request.allowedPermissions ? { allowedPermissions: [...request.allowedPermissions] } : {}) }]);
      if (request.allowedPermissions && !allowGrant) return;
      const result = name === "create" ? { createRole: { id: "r", code: request.roleCode, name: request.roleName, isEnabled: true,
        revision: "", permissions: available.filter(key => request.allowedPermissions?.includes(key)) } }
        : name === "update" ? { updateRole: { ...entity, ...request } } : { authorize: allowGrant };
      return success(result) ? result : undefined;
    } };
    return { page, calls, accept: () => { allowGrant = true; } };
  };

  test(prefix + " checks the role revision before loading the grant list on notification", async () => {
    const role = { id: "r", name: "Operators", permissions: ["Read"] };
    const { page } = await roleEditor(role);
    const initial = page.entityForm;
    const reads = [];
    let revision = "prior";
    page.mutation.pending = () => false;
    page.apollo.query = ({ variables }) => {
      if (variables.roleId) {
        reads.push("grants");
        return { data: { roleAssignablePermissions: ["Read", "Edit"] } };
      }
      reads.push("detail");
      return { firstValuePromise: async () => ({ data: { roles: { items: [{ ...role, revision }] } } }) };
    };
    await page.checkDataChange();
    assert.deepEqual(reads, ["detail"]);
    assert.equal(page.entityForm, initial);
    revision = "new";
    await page.checkDataChange();
    assert.deepEqual(reads, ["detail", "detail", "grants"]);
    assert.equal(page.entity.revision, "new");
    assert.deepEqual([...page.availablePermissions()], ["Read", "Edit"]);
    page.can = key => key !== "authorization_mutation_authorize";
    revision = "without-grants";
    await page.checkDataChange();
    assert.deepEqual(reads, ["detail", "detail", "grants", "detail"]);
    assert.equal(page.entityForm.controls.permissions.disabled, true);
    assert.equal(page.availablePermissions(), undefined);
  });

  test(prefix + " accepts a matching committed role notification without replacing its next draft", async () => {
    const role = { id: "r", name: "Operators", permissions: ["Read"] };
    const { page, calls } = await roleEditor(role);
    page.tabs.closeCurrent = () => false;
    page.I18N.Common = { list: { name: "Name" } };
    page.mutation.pending = () => false;
    page.mutation.reviewChanges = async () => "keep";
    const reads = [];
    let latest = { ...role, revision: "" };
    page.apollo.query = ({ variables }) => {
      reads.push(variables.roleId ? "grants" : "detail");
      return variables.roleId ? { data: { roleAssignablePermissions: ["Read"] } }
        : { firstValuePromise: async () => ({ data: { roles: { items: [latest] } } }) };
    };
    await assert.rejects(page.checkDataChange(), /revision/);
    changeField(page.entityForm.controls.name, "Saved");
    await submitEditor(page);
    latest = { ...latest, name: "Saved" };
    await assert.rejects(page.checkDataChange(), /revision/);
    assert.equal(page.entity.revision, "prior");
    reads.length = 0;
    latest = { ...latest, revision: "v2" };
    changeField(page.entityForm.controls.name, "Draft");
    await page.checkDataChange();
    await submitEditor(page);
    assert.deepEqual(calls.map(([, r]) => [r.revision, r.name]), [["prior", "Saved"], ["v2", "Draft"]]);
    assert.deepEqual(reads, ["detail"]);
  });

  for (const scenario of ["notification", "next save", "creation", "different grants"]) {
    test(prefix + " compares committed role permissions independently of catalog order on " + scenario, async () => {
      const grants = Object.freeze(["approvalFlows_query_flowConfig", "AuditLogs_query_auditLogs"]);
      const role = { id: "r", name: "Operators", code: "Operators", isEnabled: true, permissions: [] };
      const creating = scenario === "creation";
      const { page, calls, accept } = await roleEditor(creating ? undefined : role, grants);
      page.tabs.closeCurrent = () => false;
      page.I18N.Common = { list: { name: "Name" } };
      page.mutation.pending = () => false;
      page.mutation.reviewChanges = async () => "keep";
      if (creating) changeField(page.entityForm.controls.name, role.name);
      changeField(page.entityForm.controls.permissions, [...grants].sort());
      accept();
      await submitEditor(page);
      assert.deepEqual(calls[0][1].allowedPermissions, [...grants].sort());
      const latest = { ...role, revision: "v2", permissions: scenario === "different grants" ? grants.slice(1) : grants };
      page.apollo.query = ({ variables }) => variables.roleId ? { data: { roleAssignablePermissions: grants } }
        : { firstValuePromise: async () => ({ data: { roles: { items: [latest] } } }) };
      changeField(page.entityForm.controls.name, "New name");
      if (scenario !== "next save") await page.checkDataChange();
      await submitEditor(page);
      if (scenario === "different grants") {
        assert.equal(page.editConflict.has(page.entityForm), true);
        assert.equal(page.entityForm.controls.name.value, "New name");
        assert.equal(calls.length, 1);
      } else {
        assert.deepEqual(calls[1], ["update", { id: "r", revision: "v2", name: "New name" }]);
      }
    });
  }

  test(prefix + " keeps initial role directory failures distinct from a confirmed revision change", async () => {
    const role = { id: "r", name: "Operators", permissions: ["Read"], revision: "v1" };
    const { page } = await roleEditor(role);
    page.apollo.query = ({ variables }) => variables.roleId ? { error: new Error("grants unavailable") }
      : { firstValuePromise: async () => ({ data: { roles: { items: [role] } } }) };
    await page.onRouted(page.params());
    assert.equal(page.entity.revision, "v1");
    assert.equal(page.loadFailed(), true);
    assert.equal(page.editConflict.has(page.entityForm), false);
    page.apollo.query = () => ({ firstValuePromise: async () => { throw new Error("detail unavailable"); } });
    await assert.rejects(page.checkDataChange(), /detail unavailable/);
    assert.equal(page.editConflict.has(page.entityForm), false);
  });

  for (const outcome of ["ready", "offline", "another role"]) {
    test(prefix + " protects a changed role while waiting for grants / " + outcome, async () => {
      const role = { id: "r", name: "Operators", permissions: ["Read"] };
      const { page, calls } = await roleEditor(role);
      const draft = page.entityForm, started = Promise.withResolvers(), grants = Promise.withResolvers();
      const reads = [], reviews = [], errors = [];
      let latest = { ...role, revision: "v2", name: "Peer" };
      page.I18N.Geex = geexI18nPacks["en-us"].Geex;
      page.I18N.Common = { list: { name: "Name" } };
      page.msgSrv.error = text => errors.push(text);
      page.mutation.pending = () => false;
      page.mutation.reviewChanges = async ([row], allow) => {
        assert.equal(allow, true);
        reviews.push(row.latest);
        return row.latest === "Peer" ? "keep" : "overwrite";
      };
      page.apollo.query = ({ variables }) => {
        if (variables.roleId) {
          reads.push("grants");
          if (latest.revision === "v2") { started.resolve(); return grants.promise; }
          return { data: { roleAssignablePermissions: ["Read", "Edit"] } };
        }
        reads.push("detail");
        return { firstValuePromise: async () => ({ data: { roles: { items: [latest] } } }) };
      };
      changeField(draft.controls.name, "Draft");
      const checking = page.checkDataChange();
      await started.promise;
      await submitEditor(page);
      const locked = page.saving;
      if (outcome === "another role") {
        latest = { ...role, id: "other", revision: "", name: "Other" };
        page.params.set({ id: latest.id });
        await page.onRouted(page.params());
      }
      if (outcome === "offline") grants.reject(new Error("offline"));
      else grants.resolve({ data: { roleAssignablePermissions: ["Read", "Old"] } });
      await checking;
      assert.deepEqual(calls, []);
      assert.equal(locked, true);
      assert.deepEqual(reviews, outcome === "ready" ? ["Peer"] : []);
      if (outcome === "another role") {
        assert.equal(page.entity.name, "Other");
        assert.equal(page.entity.revision, "");
        assert.deepEqual([...page.availablePermissions()], ["Read", "Edit"]);
        assert.equal(page.editConflict.has(page.entityForm), false);
        return;
      }
      assert.deepEqual(reads, ["detail", "grants"]);
      assert.equal(errors.length, outcome === "offline" ? 1 : 0);
      assert.equal(page.editConflict.has(draft), true);
      assert.equal(page.entity.revision, "prior");
      assert.equal(draft.controls.name.value, "Draft");
      assert.deepEqual([...page.availablePermissions()], ["Read"]);
      latest = { ...role, revision: "", name: "Incomplete" };
      await submitEditor(page);
      assert.equal(page.editConflict.has(draft), true);
      assert.equal(page.entity.revision, "prior");
      latest = { ...role, revision: "v3", name: "Latest" };
      await submitEditor(page);
      assert.deepEqual(reads, ["detail", "grants", "detail", "detail", "grants"]);
      assert.equal(reviews.at(-1), "Latest");
      assert.equal(page.entity.revision, "v3");
      assert.deepEqual([...page.availablePermissions()], ["Read", "Edit"]);
      assert.equal(page.entityForm.controls.name.value, "Draft");
      assert.deepEqual(calls, []);
      await submitEditor(page);
      assert.deepEqual(calls, [["update", { id: "r", revision: "v3", name: "Draft" }]]);
    });
  }

  for (const trigger of ["notification", "save"]) {
    test(prefix + " uses one role detail and one grant list for conflict review on " + trigger, async () => {
      const role = { id: "r", name: "Operators", permissions: ["Read"] };
      const { page, calls } = await roleEditor(role);
      if (trigger === "save") {
        changeField(page.entityForm.controls.name, "Saved");
        await submitEditor(page);
      }
      const form = page.entityForm;
      changeField(form.controls.name, "Draft");
      let details = 0, grants = 0, reviews = 0;
      page.I18N.Common = { list: { name: "Name" } };
      page.apollo.query = ({ variables }) => {
        if (variables.roleId) {
          grants++;
          return { data: { roleAssignablePermissions: ["Read", "Edit"] } };
        }
        details++;
        return { firstValuePromise: async () => ({
          data: { roles: { items: [{ ...role, name: "Peer", revision: "r" + details }] } },
        }) };
      };
      page.mutation.pending = () => false;
      page.mutation.reviewChanges = async ([row]) => {
        assert.equal(row.latest, "Peer");
        return ++reviews === 1 ? "keep" : "refresh";
      };
      if (trigger === "save") await page.save(form);
      else await page.checkDataChange();
      assert.deepEqual([details, grants, reviews], [1, 1, 1]);
      assert.equal(form.controls.name.value, "Draft");
      await page.save(form);
      assert.deepEqual([details, grants, reviews], [2, 2, 2]);
      assert.equal(page.entity.revision, "r2");
      assert.deepEqual([...page.availablePermissions()], ["Read", "Edit"]);
      assert.equal(calls.length, trigger === "save" ? 1 : 0);
    });
  }

  for (const reverted of [false, true]) {
    test(prefix + " keeps the role editor open for " + (reverted ? "reverted" : "untouched") + " changes", async () => {
      const { page, calls } = await roleEditor({ id: "r", name: "Operators", permissions: ["Read"] });
      const events = [];
      page.msgSrv = { info: text => events.push(text), success: () => events.push("success") };
      page.confirmPermissions = async () => { events.push("preview"); return true; };
      page.lists = { originKey: "/roles", saved: { next: () => events.push("refresh") } };
      page.beforeOnRouted();
      page.tabs.closeCurrent = () => events.push("close");
      const form = page.entityForm;
      if (reverted) {
        changeField(form.controls.name, "Temp");
        changeField(form.controls.name, "Operators");
        changeField(form.controls.permissions, []);
        changeField(form.controls.permissions, ["Read"]);
      }
      const { I18N, currentDictionary } = loadEditor(path.join(libs, "geex-angular/src/i18n/geex-i18n-dictionary.ts"),
        { geexI18nPacks, signal: editorFixture().signal });
      const identity = page.I18N.Identity;
      page.I18N = I18N;
      currentDictionary.set({ ...geexI18nPacks["zh-cn"], Identity: identity });
      await submitEditor(page);
      assert.deepEqual(calls, []);
      assert.deepEqual(events, ["没有需要保存的更改."]);
      assert.equal(page.entityForm, form);
      assert.equal(page.dirty, reverted);
      assert.equal(page.saving, false);
      currentDictionary.set({ ...geexI18nPacks["en-us"], Identity: identity });
      assert.equal(await page.save(form), false);
      assert.deepEqual(events, ["没有需要保存的更改.", "No changes to save."]);
      changeField(form.controls.name, "New");
      await submitEditor(page);
      assert.deepEqual(calls, [["update", { id: "r", revision: "prior", name: "New" }]]);
      assert.deepEqual(events.slice(2), ["success", "refresh", "close"]);
    });
  }

  test(prefix + " protects built-in role names while allowing separate grants", async () => {
    const { page, calls, accept } = await roleEditor({ id: "r", name: "System", isStatic: true, permissions: ["Read"] });
    page.can = key => key === "authorization_mutation_authorize";
    changeField(page.entityForm.controls.name, "Renamed");
    changeField(page.entityForm.controls.permissions, ["Write"]);
    accept();
    await submitEditor(page);
    assert.equal(calls.length, 0);
    changeField(page.entityForm.controls.name, "System");
    await submitEditor(page);
    assert.equal(calls.length, 1);
    assert.equal(calls[0][1].target, "r");
    assert.equal(calls[0][1].permissionRevision, "confirmed");
    assert.deepEqual([...calls[0][1].allowedPermissions], ["Write"]);
  });

  test(prefix + " keeps role availability out of create and rename forms", async () => {
    assert.doesNotMatch(read(file("identity/pages/role/edit.page.html", "identity/role/pages/role-edit.page.html")), /role-enabled|nz-switch/);
    for (const isEnabled of [true, false]) {
      const role = { id: "r", name: "Operators", isEnabled, isDefault: true, permissions: ["Read"], users: [{ id: "m" }] };
      const { page, calls } = await roleEditor(role);
      page.can = key => key === "identity_mutation_editRole";
      assert.equal("isEnabled" in page.entityForm.value, false);
      changeField(page.entityForm.controls.name, "New");
      await submitEditor(page);
      assert.deepEqual(calls, [["update", { id: "r", revision: "prior", name: "New" }]]);
      assert.equal(page.dirty, false);
      assert.deepEqual([...page.entityForm.controls.permissions.value], ["Read"]);
      assert.deepEqual(role.users, [{ id: "m" }]);
    }
    const { page, calls } = await roleEditor();
    changeField(page.entityForm.controls.name, "New");
    await submitEditor(page);
    assert.deepEqual(calls, [["create", { roleName: "New", roleCode: "New" }]]);
  });

  test(prefix + " creates a separate role code and keeps it on rename", async () => {
    const created = await roleEditor();
    changeField(created.page.entityForm.controls.name, "Buyer");
    changeField(created.page.entityForm.controls.code, " purchasing ");
    await submitEditor(created.page);
    assert.deepEqual(created.calls, [["create", { roleName: "Buyer", roleCode: "purchasing" }]]);
    const { page, calls } = await roleEditor({ id: "r", name: "Buyer", code: "purchasing", permissions: [] });
    assert.equal(page.entityForm.controls.code.value, "purchasing");
    changeField(page.entityForm.controls.name, "Lead");
    await submitEditor(page);
    assert.deepEqual(calls, [["update", { id: "r", revision: "prior", name: "Lead" }]]);
  });

  test(prefix + " prevents a failed authorization from activating the old permissions", async () => {
    const role = { id: "r", name: "Operators", isEnabled: false, permissions: ["Read"] };
    const { page, calls, accept } = await roleEditor(role);
    assert.equal("isEnabled" in page, false);
    changeField(page.entityForm.controls.permissions, ["Write"]);
    await submitEditor(page);
    assert.deepEqual(calls.map(([operation]) => operation), ["authorize"]);
    assert.deepEqual([...page.entity.permissions], ["Read"]);
    assert.equal(page.dirty, true);
    accept();
    await submitEditor(page);
    assert.deepEqual(calls.map(([operation]) => operation), ["authorize", "authorize"]);
    assert.deepEqual([...calls[1][1].allowedPermissions], ["Write"]);
    assert.equal(page.dirty, false);
    assert.equal(role.isEnabled, false);
  });

  test(prefix + " retries the same role changes after a failed combined save", async () => {
    const { page, calls, accept } = await roleEditor({ id: "r", name: "Operators", isEnabled: false, permissions: ["Read"] });
    changeField(page.entityForm.controls.name, "New");
    changeField(page.entityForm.controls.permissions, ["Write"]);
    await submitEditor(page);
    assert.equal(page.entity.name, "Operators");
    assert.deepEqual([...page.entity.permissions], ["Read"]);
    assert.equal(page.dirty, true);
    accept();
    await submitEditor(page);
    assert.deepEqual(calls[0], ["update", { id: "r", revision: "prior", name: "New", allowedPermissions: ["Write"], permissionRevision: "confirmed" }]);
    assert.deepEqual(calls, [calls[0], calls[0]]);
    assert.equal(page.dirty, false);
  });

  const roleList = () => {
    const fixture = editorFixture();
    const formBuilder = new fixture.FormBuilder();
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    const { map, firstValueFrom } = angular("rxjs");
    const { ACLService } = angular("@delon/acl");
    const acl = Object.assign(Object.create(ACLService.prototype), { options: {}, roles: ["identity_mutation_editRole"], abilities: [] });
    const { RoleListComponent } = loadEditor(file("identity/pages/role/list.page.ts", "identity/role/pages/role-list.page.ts"), {
      ...fixture, map, firstValueFrom, computed: fn => fn, roleLists: "roles", setRoleDefault: "default", updateRole: "update", deleteRole: "delete",
      copyRole: "copy", roleCopyPreview: "preview", isGeexConflict: loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), fixture).isGeexConflict,
      viewChild: Object.assign(() => () => undefined, { required: () => () => ({}) }),
      RoutedListComponent: class extends listBase(fixture) {
        fb = formBuilder;
        I18N = {
          Identity: { role: { active: "on", inactive: "off", confirmEnable: "Enable {name}", confirmDisable: "Disable {name}",
            copy: "copy", copyCreateRequired: "needs create" }, user: {}, permission: { preview: "review", loadFailed: "retry" } },
          Common: { list: {}, action: { enable: "enable", disable: "disable" }, message: {} }, Geex: geexI18nPacks["en-us"].Geex,
        };
      },
    });
    const dialogs = [], calls = [];
    const page = Object.assign(new RoleListComponent(), {
      can: key => acl.can(key),
      nzModalSrv: { confirm: options => dialogs.push(options) },
      msgSrv: { success: () => calls.push("success") },
      refresh: async () => calls.push("refresh"),
      mutation: { pending: () => false, openForm: options => dialogs.push(options), run: async (operation, { request }, confirmed) => {
        calls.push([operation, structuredClone(request)]);
        const result = operation === "copy" ? { copyRole: page.response } : { updateRole: page.response };
        return confirmed(result) ? result : undefined;
      } },
    });
    const columns = page.columns();
    const actions = columns.at(-1);
    return { page, acl, dialogs, calls, actions, status: columns.find(column => column.index === "isEnabled"),
      buttons: actions.buttons.filter(button => ["enable", "disable"].includes(button.text)) };
  };

  test(prefix + " rechecks only off-page role IDs within the applied name filter", async () => {
    const { page } = roleList();
    const roles = Array.from({ length: 8 }, (_, n) => ({ id: String(n), name: "Stock " + n, revision: "v1" }));
    const reads = [];
    page.loading = () => false;
    page.params.set({ name: "Stock", pi: 3, ps: 2 });
    page.apollo = { query: ({ variables }) => ({ firstValuePromise: async () => {
      reads.push(structuredClone(variables));
      const { filter, skip, take } = variables;
      const matching = roles.filter(role => role.name.includes(filter.name.contains) && (!filter.id || filter.id.in.includes(role.id)));
      const items = matching.slice(skip, skip + take);
      if (reads.length === 2) page.onItemChecked(page.data()[0], true);
      return { data: { roles: { items, totalCount: matching.length }, defaultRoleRevision: "d1" } };
    } }) };
    await page.setPage(page.params(), { items: roles.slice(4, 6), totalCount: roles.length });
    page.selection.check([roles[0]], [roles[0]]);
    await page.checkDataChange();
    const name = { contains: "Stock" };
    assert.deepEqual(reads, [
      { skip: 4, take: 2, filter: { name } },
      { skip: 0, take: 1, filter: { name, id: { in: ["0"] } } },
    ]);
    assert.deepEqual(Array.from(page.selectedData(), role => role.id), ["0", "4"]);
  });

  test(prefix + " blocks role copy without both copy and grant permissions", () => {
    const { acl, actions, dialogs } = roleList();
    const copy = actions.buttons.find(button => button.text === "copy");
    for (const granted of ["identity_mutation_copyRole", "authorization_mutation_authorize"]) {
      acl.roles = [granted];
      copy.click({ id: "source-id", revision: "v1", code: "staff" });
      assert.equal(dialogs.length, 0, granted + " alone must not open the copy dialog");
      assert.equal(acl.can(copy.acl), false);
    }
  });

  test(prefix + " rejects role copy to the same trimmed code", () => {
    const { page, actions, dialogs, calls } = roleList();
    page.can = () => true;
    actions.buttons.find(button => button.text === "copy").click({ id: "source-id", revision: "v1", code: "staff" });
    const [dialog] = dialogs;
    changeField(dialog.form.controls.toRoleCode, " staff ");
    assert.equal(dialog.form.valid, false);
    assert.deepEqual(calls, []);
  });

  const openRoleCopy = () => {
    const { page, acl, actions, dialogs, calls } = roleList();
    const { of } = createRequire(path.join(libs, "geex-angular/package.json"))("rxjs");
    const copy = actions.buttons.find(button => button.text === "copy");
    const source = { id: "source-id", revision: "v1", code: "staff", name: "Staff" };
    const queries = [], confirmations = [], errors = [];
    const state = {
      preview: { targetId: null, targetName: null, permissions: {
        permissionRevision: null, before: [], added: ["read"], removed: [], memberCount: 0, affectedUsers: [],
      } },
      current: source, accept: false, refresh: false,
    };
    page.apollo = { query: options => ({ firstValuePromise: async () => {
      queries.push(structuredClone(options));
      if (options.query === "roles") return { data: { roles: { items: [state.current], totalCount: 1 } } };
      if (state.error) throw state.error;
      return { data: { roleCopyPreview: state.preview } };
    } }) };
    page.msgSrv.error = page.msgSrv.warning = text => errors.push(text);
    page.nzModalSrv.create = options => {
      confirmations.push(options);
      return { afterClose: of(state.accept ? options.nzOnOk() : undefined) };
    };
    page.mutation.confirmRefresh = async () => state.refresh;
    acl.roles = ["identity_mutation_copyRole", "authorization_mutation_authorize"];
    assert.equal(acl.can(copy.acl), true);
    copy.click(source);
    return { page, acl, dialog: dialogs[0], calls, queries, confirmations, errors, state };
  };

  test(prefix + " gates role copy, keeps rejected input and refreshes only after a confirmed copy", async () => {
    const { page, acl, dialog, calls, queries, confirmations, errors } = openRoleCopy();
    const { toRoleCode, toRoleName } = dialog.form.controls;
    let showError = false;
    const feedback = page.copyCodeInvalid.subscribe(value => { showError = value; });
    assert.equal(toRoleCode.hasError("required"), true);
    assert.equal(dialog.form.valid, false);
    dialog.form.markAllAsTouched();
    assert.equal(showError, true);
    assert.equal(dialog.form.pristine, true);
    changeField(toRoleCode, "   ");
    assert.equal(dialog.form.valid, false);
    assert.equal(showError, true);
    assert.deepEqual(calls, []);

    changeField(toRoleCode, " audit ");
    assert.equal(dialog.form.valid, true);
    assert.equal(showError, false);
    feedback.unsubscribe();
    changeField(toRoleName, " Review ");
    assert.equal(await dialog.submit(), false);
    const variables = { source: { id: "source-id", revision: "v1" }, toRoleCode: "audit" };
    assert.deepEqual(queries, [{ query: "preview", variables, fetchPolicy: "no-cache", errorPolicy: "none" }]);
    assert.deepEqual(calls, []);
    assert.deepEqual(errors, ["needs create"]);
    acl.roles.push("identity_mutation_createRole");
    assert.equal(await dialog.submit(), false);
    assert.deepEqual(calls, [["copy", { ...variables, targetPermissionRevision: null, toRoleName: "Review" }]]);
    assert.equal(toRoleCode.value, " audit ");
    assert.equal(toRoleName.value, " Review ");

    changeField(toRoleName, "");
    page.response = { id: "target-id", code: "audit", name: "Staff_Copy" };
    assert.equal(await dialog.submit(), true);
    assert.deepEqual(calls.slice(1), [["copy", { ...variables, targetPermissionRevision: null, toRoleName: null }], "success"]);
    assert.equal(confirmations.length, 0);
    await dialog.afterSuccess();
    assert.equal(calls.at(-1), "refresh");
    assert.equal(calls.length, 4);
  });

  test(prefix + " requires a complete role copy preview and explicit confirmation before replacing grants", async () => {
    const { page, state, dialog, calls, confirmations } = openRoleCopy();
    changeField(dialog.form.controls.toRoleCode, "audit");
    changeField(dialog.form.controls.toRoleName, "Ignored");
    page.response = { id: "audit-id", code: "audit", name: "Auditors" };
    state.preview = { targetId: "audit-id", targetName: "Auditors", permissions: {
      before: ["write"], added: ["read"], removed: ["write"], memberCount: 1,
      affectedUsers: [{ id: "member", username: "member", added: ["read"], removed: ["write"] }],
    } };
    assert.equal(await dialog.submit(), false);
    assert.equal(confirmations.length, 0);
    state.preview.permissions.permissionRevision = "cancelled";
    assert.equal(await dialog.submit(), false);
    assert.equal(confirmations.length, 1);
    assert.deepEqual(calls, []);
    assert.equal(dialog.form.controls.toRoleName.value, "Ignored");
    state.accept = true;
    state.preview.permissions.permissionRevision = "confirmed";
    assert.equal(await dialog.submit(), true);
    assert.equal(confirmations.length, 2);
    assert.deepEqual(calls, [["copy", {
      source: { id: "source-id", revision: "v1" }, toRoleCode: "audit", toRoleName: null, targetPermissionRevision: "confirmed",
    }], "success"]);
  });

  test(prefix + " blocks role copy retries after a conflict until the original source is reviewed again", async () => {
    const { page, acl, dialog, calls, queries, state } = openRoleCopy();
    const save = () => dialog.review?.required() ? dialog.review.refresh() : dialog.submit();
    acl.roles.push("identity_mutation_createRole");
    changeField(dialog.form.controls.toRoleCode, "audit");
    page.mutation.conflicted = true;
    assert.equal(await save(), false);
    assert.equal(await save(), false);
    assert.equal(calls.length, 1);
    assert.equal(queries.length, 1);
    state.refresh = true;
    state.current = { ...state.current, id: "replacement", revision: "v2" };
    assert.equal(await save(), false);
    assert.deepEqual(queries.at(-1).variables.filter, { id: { eq: "source-id" } });
    state.current = { ...state.current, id: "source-id" };
    assert.equal(await save(), false);
    assert.equal(dialog.form.controls.toRoleCode.value, "audit");
    assert.equal(calls.length, 1);
    page.mutation.conflicted = false;
    page.response = { id: "target-id", code: "audit", name: "Staff_Copy" };
    assert.equal(await save(), true);
    assert.equal(queries.at(-1).variables.source.revision, "v2");
    assert.equal(calls[1][1].source.revision, "v2");
  });

  test(prefix + " never writes after a failed role copy preview or loss of grant access", async () => {
    const { acl, state, dialog, calls, queries } = openRoleCopy();
    acl.roles.push("identity_mutation_createRole");
    changeField(dialog.form.controls.toRoleCode, "audit");
    state.error = Error("offline");
    assert.equal(await dialog.submit(), false);
    assert.deepEqual(calls, []);
    state.error = undefined;
    acl.roles = ["identity_mutation_copyRole", "identity_mutation_createRole"];
    assert.equal(await dialog.submit(), false);
    assert.equal(queries.length, 1);
    assert.deepEqual(calls, []);
    assert.equal(dialog.form.controls.toRoleCode.value, "audit");
  });

  test(prefix + " revalidates the role copy source on notification and preview conflict without auto-saving", async () => {
    const { state, dialog, calls, queries } = openRoleCopy();
    changeField(dialog.form.controls.toRoleCode, "audit");
    state.error = { errors: [{ extensions: { code: "Conflict", reason: "RevisionChanged" } }] };
    assert.equal(await dialog.submit(), false);
    assert.equal(dialog.review.required(), true);
    state.refresh = true;
    state.current = { ...state.current, code: "audit", revision: "v2" };
    assert.equal(await dialog.review.refresh(), false);
    assert.equal(dialog.form.valid, false);
    state.current = { ...state.current, code: "staff", revision: "v3" };
    await dialog.watch.check(() => false);
    assert.equal(dialog.form.valid, false);
    await dialog.watch.check(() => true);
    assert.equal(dialog.form.valid, true);
    assert.equal(dialog.form.controls.toRoleCode.value, "audit");
    assert.deepEqual(calls, []);
    assert.equal(queries.filter(q => q.query === "preview").length, 1);
  });

  test(prefix + " locks the default role list through cancellation and failed reads without a second write", async () => {
    const { page, actions } = roleList();
    const writes = [];
    let accept = false, fail = true, reads = 0;
    const stale = { id: "a", revision: "old", defaultRoleRevision: "one" };
    const another = { ...stale, id: "b" };
    page.data.set([stale, another]);
    page.params.set({ pi: 1, ps: 20 });
    page.apollo = { query: options => ({ firstValuePromise: async () => {
      assert.equal(options.fetchPolicy, "no-cache");
      reads++;
      if (fail) throw Error("offline");
      return { data: { defaultRoleRevision: "two", roles: { items: [{ id: "b", revision: "new" }], totalCount: 1 } } };
    } }) };
    Object.assign(page.mutation, { conflicted: true, confirmRefresh: async () => accept,
      run: async (_, args) => { writes.push(structuredClone(args)); } });
    const select = actions.buttons.find(action => action.acl === "identity_mutation_setRoleDefault").click;
    await select(stale);
    await select(another);
    assert.equal(writes.length, 1);
    assert.equal(reads, 0);
    accept = true;
    await select(another);
    assert.equal(reads, 1);
    assert.equal(writes.length, 1);
    fail = false;
    await select(another);
    assert.equal(reads, 2);
    assert.equal(writes.length, 1);
    assert.deepEqual(writes[0], { roleId: "a", revision: "old", defaultRoleRevision: "one" });
    await select(page.data()[0]);
    assert.deepEqual(writes[1], { roleId: "b", revision: "new", defaultRoleRevision: "two" });
  });

  test(prefix + " validates target roles before delegating a single or selected delete", async () => {
    const { page, calls } = roleList();
    const item = { id: "r", name: "A$&" };
    const system = { id: "s", isStatic: true };
    const selection = [item, system];
    page.can = permission => permission === "identity_mutation_deleteRole";
    Object.assign(page.I18N.Identity.role, { staticDelete: "blocked", confirmDelete: "Delete {name}", confirmBatchDelete: "Delete selected" });
    page.msgSrv.warning = text => calls.push(text);
    page.selectedData = () => selection;
    page.reviewedOperation = async (rows, write, { title }) => {
      page.mutation.run = (document, { targets }, confirmed) => {
        calls.push([document, title, targets[0].id]);
        assert.equal(targets[0].revision, "seen");
        assert.equal(confirmed({ deleteRole: false }), false);
        return confirmed({ deleteRole: true });
      };
      return write(rows);
    };
    item.revision = "seen";
    assert.equal(await page.batchDelete(), false);
    assert.equal(await page.batchDelete(system), false);
    assert.deepEqual(calls, ["blocked", "blocked"]);
    assert.deepEqual(selection, [item, system]);
    assert.equal(await page.batchDelete(item), true);
    selection.pop();
    assert.equal(await page.batchDelete(), true);
    assert.deepEqual(calls.slice(2), [["delete", "Delete A$&", "r"], ["delete", "Delete selected", "r"]]);
  });

  test(prefix + " confirms role activation and deactivation separately, then refreshes verified state", async () => {
    for (const isEnabled of [true, false]) {
      const role = { id: "r", revision: "r1", name: "<QA>&$&B", isEnabled, isDefault: true, permissions: ["Read"], users: [{ id: "m" }] };
      const { page, dialogs, calls, actions, status, buttons } = roleList();
      assert.equal(status.format(role), isEnabled ? "on" : "off");
      assert.ok(actions.buttons.some(button => button.acl === "identity_mutation_setRoleDefault"));
      assert.equal(actions.fixed, "right");
      const visible = buttons.filter(button => button.iif(role));
      assert.equal(visible.length, 1);
      const [action] = visible;
      assert.equal(action.text, isEnabled ? "disable" : "enable");
      assert.equal(action.acl, "identity_mutation_editRole");
      action.click(role);
      assert.equal(dialogs.length, 1);
      assert.equal(dialogs[0].nzTitle, isEnabled ? "Disable &lt;QA&gt;&amp;$&amp;B" : "Enable &lt;QA&gt;&amp;$&amp;B");
      assert.equal(dialogs[0].nzOnCancel(), true);
      assert.equal(calls.length, 0);
      action.click(role);
      const request = { id: "r", revision: "r1", isEnabled: !isEnabled };
      page.response = request;
      assert.equal(await dialogs[1].nzOnOk(), true);
      assert.deepEqual(calls, [["update", request], "success", "refresh"]);
      assert.equal(role.isEnabled, isEnabled);
    }
  });

  test(prefix + " blocks unauthorized or stale role status changes and leaves failures retryable", async () => {
    const role = { id: "r", name: "Operators", isEnabled: false };
    const { page, dialogs, calls, buttons } = roleList();
    const [enable] = buttons.filter(button => button.iif(role));
    for (const action of buttons) {
      assert.equal(action.iif({ ...role, isStatic: true }), false);
      action.click({ ...role, isStatic: true });
    }
    enable.click({ ...role, isEnabled: true });
    const can = page.can;
    page.can = () => false;
    enable.click(role);
    assert.equal(dialogs.length, 0);
    page.can = can;
    enable.click(role);
    const confirm = dialogs[0].nzOnOk;
    page.can = () => false;
    assert.equal(await confirm(), false);
    assert.equal(calls.length, 0);
    page.can = can;
    for (const response of [undefined, role, { id: "other", isEnabled: true }]) {
      page.response = response;
      assert.equal(await confirm(), false);
    }
    assert.equal(calls.length, 3);
    assert.ok(calls.every(call => call[0] === "update"));
    page.response = { ...role, isEnabled: true };
    assert.equal(await confirm(), true);
    assert.deepEqual(calls.slice(-2), ["success", "refresh"]);
  });

  test(prefix + " ignores empty user changes after assignment filtering and preserves the baseline", async () => {
    let render;
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...editorFixture(), afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } }, userById: "user",
    });
    const page = new UserEditPage();
    const account = { id: "u1", revision: "original", username: "first", email: "first@example.com", orgCodes: ["A"], roleIds: ["r"] };
    page.can = key => ["identity_query_users", "identity_mutation_editUser"].includes(key);
    page.params.set({ id: account.id });
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => ({ data:
      query === "user" ? { users: { items: [account] } } : { userHandoverItems: [] },
    }) }) };
    await page.onRouted(page.params());
    page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
    render();
    const events = [];
    page.I18N.Geex = geexI18nPacks["en-us"].Geex;
    page.msgSrv = { info: text => events.push(text), success: () => events.push("success") };
    page.mutation = { run: (_, { request }) => { events.push({ ...request }); return { editUser: account }; } };
    Object.assign(page.sf.value, { roleIds: [], orgCodes: [] });
    page.userChanged();
    await submitEditor(page);
    assert.deepEqual(events, ["No changes to save."]);
    assert.equal(page.dirty, true);
    assert.deepEqual({ ...page.entityForm.getChanges(input => input.fields) }, { roleIds: [], orgCodes: [] });
    page.sf.value.email = "";
    await submitEditor(page);
    assert.deepEqual(events.slice(1), [{ id: account.id, revision: "original", email: null }, "success"]);
  });

  test(prefix + " keeps an existing username read-only and omits it from edit requests", async () => {
    const fixture = editorFixture();
    let render;
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...fixture, afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity: { orgs: () => [] } }, userById: "user",
    });
    const page = new UserEditPage();
    page.params.set({ id: "u1" });
    const account = { id: "u1", revision: "original", username: "first", email: "first@example.com", isEnable: true };
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => ({
      data: query === "user" ? { users: { items: [account] } } : { userHandoverItems: [] },
    }) }) };
    await page.onRouted(page.params());
    assert.equal(page.schema.properties.username.readOnly, true);
    page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
    render();
    const requests = [];
    page.mutation = { pending: () => false, run: (_, { request }) => { requests.push(request); return { editUser: account }; } };
    Object.assign(page.sf.value, { username: "ignored", email: "updated@example.com" });
    await submitEditor(page);
    assert.deepEqual(JSON.parse(JSON.stringify(requests)), [{ id: account.id, revision: "original", email: "updated@example.com" }]);
  });

  test(prefix + " filters restricted assignments on create and edit and submits authorized clears", async () => {
    const fixture = editorFixture();
    const orgCache = fixture.signal([]);
    let render;
    const requests = [];
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...fixture, afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity: { orgs: orgCache } }, userById: "user", passwordDigest: () => "digest",
    });
    for (const id of [undefined, "u1"]) {
      for (const rights of [[], ["assignOrgs"], ["assignRoles"], ["assignOrgs", "assignRoles"]]) {
        const page = new UserEditPage();
        let authorized = false;
        page.can = key => key === "identity_query_users" || (authorized && key === (id ? "identity_mutation_editUser" : "identity_mutation_createUser")) || rights.some(name => key === "identity_mutation_" + name);
        page.params.set({ id });
        const org = { id: "original", code: "org" };
        orgCache.set([org]);
        const account = { id, revision: "original", username: "name", orgCodes: ["org"], orgs: [org], roleIds: ["role"] };
        page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => ({
          data: query === "user" ? { users: { items: [account] } } : { userHandoverItems: [] },
        }) }) };
        await page.onRouted(page.params());
        const fields = page.schema.properties;
        const orgs = rights.includes("assignOrgs");
        const roles = rights.includes("assignRoles");
        assert.equal(!!fields.orgCodes.readOnly, !orgs);
        assert.equal(!!fields.roleIds.readOnly, !roles);
        assert.equal(!!fields.username.readOnly, !!id);
        assert.ok(!page.schema.required.includes("roleIds"));
        page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() }, setDisabled() { return this; } };
        render();
        page.mutation = { pending: () => false, run: (_, { request }) => { requests.push(request); } };
        Object.assign(page.sf.value, { ...account, email: "new@example.com", password: "initial" });
        if (id) Object.assign(page.sf.value, { orgCodes: [], roleIds: [] });
        orgCache.set([{ id: "replacement", code: "org" }]);
        await submitEditor(page);
        assert.equal(requests.length, 0);
        authorized = true;
        await submitEditor(page);
        const actual = JSON.parse(JSON.stringify(requests.pop()));
        assert.equal(actual.orgCodes, undefined);
        assert.deepEqual(actual.organizations, orgs ? (id ? [] : [org]) : undefined);
        assert.deepEqual(actual.roleIds, roles ? (id ? [] : account.roleIds) : undefined);
        assert.equal(actual.username, id ? undefined : "name");
      }
    }
  });

  checkHandoverLabels(prefix, file);
  checkDuplicateLocale(prefix, file);

  test(prefix + " an occupied account field stays editable with every other draft value intact", async () => {
    const fixture = editorFixture();
    for (const field of ["username", "email", "phoneNumber"]) for (const assigned of [true, false]) for (const editing of [true, false]) {
      if (editing && field === "username") continue;
      let render;
      const identity = { orgs: () => [{ id: "o", code: "A" }], init: () => assert.fail("unexpected refresh") };
      const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
        ...fixture, afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity },
        userById: "user", createUser: "create", editUser: "edit", passwordDigest: () => "hash",
      });
      const page = new UserEditPage();
      if (editing) page.params.set({ id: "u" });
      page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { users: { items: [{ id: "u", revision: "prior", username: "existing", orgCodes: [], orgs: [] }] } } }) }) };
      await page.onRouted(page.params());
      const rejected = [], writes = [];
      const sf = page.sf = { valid: true, validator: () => true, value: { ...page.createOrEditRequest() },
        setValue: () => {}, getProperty: path => ({ value: sf.value[path.slice(1)], setErrors: error => rejected.push([path, error.keyword]) }) };
      render();
      Object.assign(sf.value, { username: editing ? "existing" : "name", password: "test", email: "first@example.org",
        phoneNumber: "13800000000", orgCodes: assigned ? ["A"] : [] });
      page.userChanged();
      const form = page.entityForm;
      page.mutation = {
        conflicted: true, conflict: { reason: "DuplicateValue", field, message: "taken" },
        confirmRefresh: () => assert.fail("cannot discard for a duplicate"),
        run: async (name, { request }) => {
          writes.push(request);
          if (writes.length === 2) return editing ? { editUser: { id: "u" } } : { createUser: { id: "u" } };
        },
      };
      assert.equal(await page.save(form), false);
      assert.equal(page.entityForm, form);
      assert.deepEqual(rejected, [["/" + field, "duplicate"]]);
      assert.equal(sf.value.email, "first@example.org");
      assert.deepEqual(sf.value.orgCodes, assigned ? ["A"] : []);
      sf.value[field] = field === "phoneNumber" ? "13800000001" : field === "email" ? "new@example.org" : "new";
      assert.equal(await page.save(form), true);
      assert.equal(writes.length, 2);
      assert.equal(writes[1][field], sf.value[field]);
      if (assigned) assert.equal(writes[1].organizations[0].id, "o");
    }
  });

  test(prefix + " refreshes the same transfer members and discards the obsolete organization only on success", async () => {
    const fixture = editorFixture();
    for (const stage of ["preview", "submit"]) {
      const { MemberTransferModalComponent } = loadEditor(file("identity/components/modals/member-transfer-modal.component.ts"), {
        ...fixture, GEEX_I18N: { Identity: { user: {} }, Geex: geexI18nPacks["en-us"].Geex }, Input: () => () => {},
        ModalComponentBase: class { watchChanges() {} configureForm() {} }, orgsCache: "orgs", userLists: "members", isGeexConflict: e => e.status === 409,
        previewOrganizationMemberTransfer: "preview", transferOrganizationMembers: "submit",
      });
      const page = new MemberTransferModalComponent();
      let confirm = false, fail = true, writes = 0;
      page.members = [{ id: "u", orgCodes: ["A"] }];
      page.mutation = { conflicted: true, pending: () => false, run: async () => { writes++; }, confirmRefresh: async () => confirm };
      page.apollo = { query: options => ({ firstValuePromise: async () => {
        assert.equal(options.fetchPolicy, "no-cache");
        assert.equal(options.errorPolicy, "none");
        if (options.query === "orgs") return { data: { orgsCache: [{ id: "a", code: "A" }, { id: fail ? "b" : "new", code: "B" }] } };
        if (options.query === "members") {
          if (fail) throw Error("offline");
          return { data: { users: { totalCount: 1, items: [{ id: "u", orgCodes: ["B"] }] } } };
        }
        if (stage === "preview" && fail) throw { status: 409 };
        return { data: { previewOrganizationMemberTransfer: [{ userId: "u", revision: "from-preview" }] } };
      } }) };
      await page.ngOnInit();
      page.target = "B";
      await page.preview();
      await page.submit();
      assert.equal(page.stale(), true);
      confirm = true;
      await page.recovery.retry(page.members);
      assert.equal(page.target, "B");
      assert.equal(page.stale(), true);
      await page.submit();
      assert.equal(writes, stage === "submit" ? 1 : 0);
      fail = false;
      await page.recovery.retry(page.members);
      assert.equal(page.target, undefined);
      assert.equal(page.rows().length, 0);
      assert.equal(page.stale(), false);
      assert.equal(page.orgs[1].id, "new");
      assert.equal(page.source, "B");
      page.target = "A";
      await page.preview();
      assert.equal(page.previewRequest.sourceOrgId, "new");
      assert.deepEqual(structuredClone(page.previewRequest.members), [{ id: "u", revision: "from-preview" }]);
    }
  });

  test(prefix + " protects a changed user when the organization directory fails after reading the detail", async () => {
    const started = Promise.withResolvers(), resume = Promise.withResolvers();
    const errors = [], writes = [];
    let render, offline, orgs = [];
    const identity = { orgs: () => orgs, init: async () => {
      if (offline === "directory") { started.resolve(); await resume.promise; throw new Error("offline"); }
      orgs = item.orgs;
    } };
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...editorFixture(), afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity }, userById: "user",
    });
    const page = new UserEditPage();
    page.params.set({ id: "u" });
    page.I18N.Geex = geexI18nPacks["en-us"].Geex;
    page.msgSrv.error = message => errors.push(message);
    let item = { id: "u", username: "user", email: "first@example.com", revision: "v1", orgs: [], orgCodes: [] };
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
      if (query !== "user") return { data: { userHandoverItems: [] } };
      if (offline === "detail") throw new Error("offline");
      return { data: { users: { items: [item] } } };
    } }) };
    page.mutation = { pending: () => false, reviewChanges: async () => "refresh",
      run: async (_, { request }) => { writes.push(request.revision); } };
    await page.onRouted(page.params());
    page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
    render();
    offline = "detail";
    await assert.rejects(page.checkDataChange(), /offline/);
    assert.equal(page.editConflict.has(page.entityForm), false);
    page.sf.value.email = "mine@example.com";
    page.userChanged();
    offline = "directory";
    item = { ...item, revision: "v2", orgs: [{ id: "org", code: "HQ" }], orgCodes: ["HQ"] };
    const checking = page.checkDataChange();
    await started.promise;
    await submitEditor(page);
    resume.resolve();
    await checking;
    assert.equal(errors.length, 1);
    assert.equal(page.editConflict.has(page.entityForm), true);
    await submitEditor(page);
    assert.equal(page.entity.revision, "v1");
    assert.equal(page.sf.value.email, "mine@example.com");
    assert.deepEqual(writes, []);
    offline = undefined;
    item = { ...item, revision: "" };
    await submitEditor(page);
    assert.equal(page.editConflict.has(page.entityForm), true);
    assert.equal(page.entity.revision, "v1");
    item = { ...item, revision: "v3" };
    await submitEditor(page);
    assert.equal(page.entity.revision, "v3");
    assert.equal(page.organizationOptions[0].id, "org");
    assert.deepEqual(writes, []);
    render();
    const previousErrors = errors.length;
    let active = true;
    identity.init = async () => { active = false; throw new Error("late failure"); };
    item = { ...item, revision: "v4", orgs: [{ id: "other", code: "HQ" }] };
    await page.checkDataChange(() => active);
    assert.equal(errors.length, previousErrors);
  });

  test(prefix + " accepts a matching committed user notification without replacing its next draft", async () => {
    let render, reads = 0;
    const writes = [];
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...editorFixture(), afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, userById: "user",
      geex: { identity: { orgs: () => [], init: async () => {} } },
    });
    const page = new UserEditPage();
    page.params.set({ id: "u" });
    page.tabs.closeCurrent = () => false;
    let item = { id: "u", username: "user", email: "first@example.com", revision: "v1", orgCodes: [], orgs: [] };
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
      if (query !== "user") return { data: { userHandoverItems: [] } };
      reads++;
      return { data: { users: { items: [structuredClone(item)] } } };
    } }) };
    page.mutation = { pending: () => false, reviewChanges: async () => "keep", run: async (_, { request }) => {
      writes.push([request.revision, request.email]);
      item = { ...item, email: request.email };
      return { editUser: structuredClone(item) };
    } };
    await page.onRouted(page.params());
    page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
    render();
    item.revision = "";
    await assert.rejects(page.checkDataChange(), /revision/);
    item.revision = "v1";
    page.sf.value.email = "saved@example.com";
    page.userChanged();
    await submitEditor(page);
    item.revision = "";
    await assert.rejects(page.checkDataChange(), /revision/);
    assert.equal(page.entity.revision, "v1");
    reads = 0;
    page.sf.value.email = "next@example.com";
    page.userChanged();
    item.revision = "v2";
    await page.checkDataChange();
    await submitEditor(page);
    assert.deepEqual(writes, [["v1", "saved@example.com"], ["v2", "next@example.com"]]);
    assert.equal(reads, 1);
    item = { ...item, id: "legacy", revision: "" };
    page.params.set({ id: item.id });
    await page.onRouted(page.params());
    assert.deepEqual([page.entity.id, page.entity.revision], ["legacy", ""]);
  });

  for (const trigger of ["notification", "organization change", "second save"]) test(prefix + " reviews one fresh account detail on " + trigger, async () => {
    const fixture = editorFixture();
    let render, reviews = 0, writes = 0, orgs = [];
    const reads = [];
    const identity = { orgs: () => orgs, init: async force => {
      assert.equal(force, true);
      reads.push("directory");
      orgs = entity.orgs;
    } };
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...fixture, afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity }, userById: "user",
    });
    const page = new UserEditPage();
    page.params.set({ id: "u" });
    let entity = { id: "u", revision: "old", username: "test", email: trigger === "second save" ? "before" : "old", orgCodes: [], orgs: [] };
    page.I18N.Identity.user.schemaEmail = "Email";
    page.apollo = { query: ({ query, variables, fetchPolicy, errorPolicy }) => ({ firstValuePromise: async () => {
      if (query !== "user") return { data: { userHandoverItems: [] } };
      assert.deepEqual([variables.id, fetchPolicy, errorPolicy], ["u", "no-cache", "none"]);
      reads.push("user");
      return { data: { users: { items: [entity] } } };
    } }) };
    page.mutation = { pending: () => false, run: async (_, { request }) => {
      writes++;
      entity = { ...entity, email: request.email };
      return { editUser: entity };
    }, reviewChanges: async (rows, allow) => {
      reviews++;
      assert.equal(allow, false);
      assert.equal(JSON.stringify(rows).includes("exclude-me"), false);
      const row = rows.find(x => x.label === "Email");
      assert.deepEqual([row.baseline, row.latest, row.draft], ["old", reviews === 1 ? "current" : "newer", "mine"]);
      return reviews === 1 ? "keep" : "refresh";
    } };
    await page.onRouted(page.params());
    page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
    render();
    if (trigger === "second save") {
      page.sf.value.email = "old";
      page.userChanged();
      await submitEditor(page);
    }
    reads.length = 0;
    Object.assign(page.sf.value, { email: "mine", password: "exclude-me" });
    page.userChanged();
    entity = { ...entity, revision: "next", email: "current" };
    if (trigger === "organization change") entity = { ...entity, orgCodes: ["B"], orgs: [{ id: "org", code: "B" }] };
    if (trigger === "second save") await submitEditor(page);
    else await page.checkDataChange();
    await page.checkDataChange();
    assert.equal(reviews, 1);
    assert.deepEqual(reads, trigger === "organization change" ? ["user", "directory"] : ["user"]);
    assert.equal(page.entity.revision, "old");
    entity = { ...entity, revision: "latest", email: "newer" };
    reads.length = 0;
    await submitEditor(page);
    assert.equal(reviews, 2);
    assert.deepEqual(reads, ["directory", "user"]);
    assert.equal(page.entity.revision, "latest");
    assert.equal(writes, trigger === "second save" ? 1 : 0);
    if (trigger === "notification") {
      const earlier = Promise.withResolvers();
      page.apollo.query = () => ({ firstValuePromise: () => earlier.promise });
      const checking = page.checkDataChange();
      page.params.set({ id: "another" });
      earlier.resolve({ data: { users: { items: [{ ...entity, revision: "late" }] } } });
      await checking;
      assert.equal(page.entity.revision, "latest");
      assert.equal(page.editConflict.has(page.entityForm), false);
    }
  });

  for (const [scenario, updated] of [
    ["reused code", { id: "new", code: "A" }],
    ["moved organization", { id: "old", code: "B" }],
  ]) test(prefix + " keeps the original user organization after a cancelled or failed conflict refresh: " + scenario, async () => {
    const fixture = editorFixture();
    let render, confirm = false, failed = false;
    const seen = [];
    const orgs = fixture.signal([{ id: "old", code: "A" }]);
    const identity = { orgs, init: async () => orgs.set([updated]) };
    const { UserEditPage } = loadEditor(file("identity/pages/user/edit.page.ts", "identity/user/pages/user-edit.page.ts"), {
      ...fixture, afterNextRender: fn => { render = fn; }, OrgTypeEnum: {}, geex: { identity }, userById: "user",
    });
    const page = new UserEditPage();
    page.params.set({ id: "u1" });
    page.I18N.Geex = geexI18nPacks["en-us"].Geex;
    page.msgSrv = { error: () => seen.push("retry") };
    page.apollo = { query: ({ query }) => ({ firstValuePromise: async () => {
      if (query !== "user") return { data: { userHandoverItems: [] } };
      if (failed) throw Error("offline");
      return { data: { users: { items: [{ id: "u1", revision: "original", username: "first", orgCodes: [], orgs: [] }] } } };
    } }) };
    page.mutation = {
      run: (_, { request }) => { seen.push({ ...request.organizations[0] }); },
      conflicted: true, conflict: { reason: "SelectionChanged" }, confirmRefresh: async () => confirm,
    };
    await page.onRouted(page.params());
    const select = code => {
      page.sf = { validator: () => true, valid: true, value: { ...page.createOrEditRequest() } };
      render();
      page.sf.value.orgCodes = [code];
      page.userChanged();
    };
    select("A");
    const form = page.entityForm;
    await submitEditor(page);
    confirm = failed = true;
    await submitEditor(page);
    assert.equal(page.entityForm, form);
    assert.equal(page.dirty, true);
    failed = false;
    await submitEditor(page);
    assert.notEqual(page.entityForm, form);
    select(updated.code);
    confirm = false;
    await submitEditor(page);
    assert.deepEqual(seen, [{ id: "old", code: "A" }, "retry", updated]);
  });

  test(prefix + " checks assignment permission before previewing or importing non-empty relations", async () => {
    const fixture = editorFixture();
    const calls = [];
    const rows = [{ rowNumber: 2, username: "example", orgCodes: [], roleCodes: [] }];
    const allowed = new Set(["identity_mutation_importUsers"]);
    const { UserImportModalComponent } = loadEditor(file("identity/components/modals/user-import-modal.component.ts"), {
      ...fixture, ModalComponentBase: class {}, GEEX_I18N: { Identity: { user: { importRolesDenied: "roles", importOrgsDenied: "orgs" } } },
      ACLService: { can: permission => allowed.has(permission) }, readUserImport: async () => rows,
    });
    const page = Object.assign(new UserImportModalComponent(), {
      apollo: { query: options => { assert.equal(options.errorPolicy, "none"); calls.push("preview"); return { firstValuePromise: async () => ({
        data: { previewUserImport: { errors: [], references: {
          organizations: [{ id: "org", code: "A", __typename: "OrganizationReference" }],
          roles: [{ id: "role", code: "A", __typename: "RoleReference" }],
        } } },
      }) }; } },
      mutation: { pending: () => false, run: (_, { request }) => {
        assert.deepEqual(JSON.parse(JSON.stringify(request.references)), {
          organizations: [{ id: "org", code: "A" }], roles: [{ id: "role", code: "A" }],
        });
        calls.push("save");
      } },
    });
    const input = { files: [{ name: "rows.xlsx" }] };
    for (const [column, label] of [["roleCodes", "roles"], ["orgCodes", "orgs"]]) {
      rows[0][column] = ["A"];
      await page.preview(input);
      assert.equal(page.problem(), label);
      await page.submit();
      assert.deepEqual(calls, []);
      rows[0][column] = [];
    }
    allowed.add("identity_mutation_assignOrgs");
    allowed.add("identity_mutation_assignRoles");
    rows[0].orgCodes = ["A"];
    rows[0].roleCodes = ["A"];
    await page.preview(input);
    assert.deepEqual(calls, ["preview"]);
    await page.submit();
    assert.deepEqual(calls, ["preview", "save"]);
  });

  test(prefix + " registration starts a new login with its issued token and original return URL", async () => {
    const fixture = editorFixture();
    const { UserRegisterComponent } = loadEditor(file("authentication/pages/register.page.ts", "auth/pages/register.page.ts"), {
      ...fixture, ViewEncapsulation: {}, passwordDigest: value => value,
    });
    const target = "/orders/17?view=history#details";
    const logins = [];
    const page = Object.assign(Object.create(UserRegisterComponent.prototype), {
      form: { controls: {}, getRawValue: () => ({ phoneNumber: "123", password: "pw" }) },
      sms: { pending: () => false, key: () => "verified" }, submitting: fixture.signal(false),
      mutation: { run: async () => ({ register: { token: "issued" } }) }, destroyRef: { destroyed: false },
      route: { snapshot: { queryParamMap: new URLSearchParams({ redirect_uri: target }) } },
      login: { start: (url, options) => logins.push([url, { ...options }]) },
    });
    await page.submit();
    assert.deepEqual(logins, [[target, { token: "issued" }]]);
  });

  if (!platform) test("WeChat login restores a deep link for linked, existing and newly registered accounts", async () => {
    const fixture = editorFixture();
    const pending = new Map();
    const state = loadEditor(file("authentication/shared/wechat-link.ts"), {}, [], {
      crypto: globalThis.crypto,
      sessionStorage: { getItem: key => pending.get(key) ?? null, setItem: (key, value) => pending.set(key, value), removeItem: key => pending.delete(key) },
    });
    const target = "/inventory?code=SP123&filter=a%2Fb#details";
    const errors = [], sessions = [], codes = [];
    let qr, params;
    const session = { token: "session" };
    const bindings = {
      ...fixture, ...state, OAuthErrorEvent: class {}, ViewEncapsulation: {}, passwordDigest: value => value,
      environment: { auth: { wechatWeb: { appId: "app", redirectUri: "https://admin.test/authentication/login" } } },
      geex: { authenticationWechat: {
        renderQr: async options => { qr = options; },
        resolveLogin: async ({ code }) => {
          codes.push(code);
          return code === "linked" ? { isLinked: true, session } : { userLoginLinkToken: "ticket", displayName: "tester" };
        },
        linkLogin: async () => session, registerAndLinkLogin: async () => session,
        establishSession: ({ returnUrl }) => sessions.push(returnUrl),
      } },
      rison: { decode_query_param: value => value ?? "" },
    };
    const { UserLoginComponent } = loadEditor(file("authentication/pages/login.page.ts"), bindings);
    const { UserLoginLinkPage } = loadEditor(file("authentication/pages/user-login-link.page.ts"), bindings);
    const auth = Object.assign(Object.create(UserLoginComponent.prototype), {
      route: { snapshot: {} }, router: { navigate: async (_, extras) => { params = extras.queryParams; } },
      oauthLoading: fixture.signal(false), normalizeWechatQrSvg() {}, msg: { error: text => errors.push(text) },
      I18N: { Authentication: { login: { sessionNotEstablished: "retry" } } },
    });
    for (const code of ["linked", "linkExisting", "registerAndLink"]) {
      auth.route.snapshot.queryParamMap = new URLSearchParams({ redirect_uri: target });
      await auth.renderWechatQr();
      assert.ok(qr.state.startsWith("WechatWeb"));
      assert.equal(qr.state.includes("SP123"), false);
      auth.route.snapshot.queryParamMap = new URLSearchParams({ code, state: qr.state });
      await auth.ngOnInit();
      if (code !== "linked") {
        const value = { userName: "account", password: "pw", captcha: "1234" };
        const page = Object.assign(Object.create(UserLoginLinkPage.prototype), {
          route: { snapshot: { queryParamMap: new URLSearchParams(params) } }, submitting: fixture.signal(false),
          linkForm: { value, controls: { captcha: { value: value.captcha } } }, registerForm: { value, getRawValue: () => ({}) },
          imageCaptcha: { key: () => "key", required: () => true, canSubmit: () => true, reload() {} },
          sms: { pending: () => false, key: () => null },
          mutation: { run: async () => ({ authenticate: { token: "local" } }) },
        });
        page.ngOnInit();
        await page[code]();
      }
      assert.equal(sessions.at(-1), target);
      assert.equal(auth.oauthLoading(), false);
    }
    await auth.ngOnInit();
    assert.deepEqual(codes, ["linked", "linkExisting", "registerAndLink"]);
    assert.deepEqual(sessions, [target, target, target]);
    assert.deepEqual(errors, ["retry"]);
    assert.equal(pending.size, 0);
  });

  if (platform) test("Platform restores a usable login form after an invalid OAuth callback", async () => {
    const fixture = editorFixture();
    const { UserLoginComponent } = loadEditor(file("auth/pages/login.page.ts"), {
      ...fixture, OAuthErrorEvent: class {}, ViewEncapsulation: {}, geex: { authentication: { user: () => null } },
    });
    for (const queryParamMap of [new URLSearchParams("code="), new URLSearchParams("code=unused&state=WechatWeb")]) {
      const errors = [];
      const page = Object.assign(Object.create(UserLoginComponent.prototype), {
        route: { snapshot: { queryParamMap } }, oauthService: { hasValidAccessToken: () => false },
        oauthLoading: fixture.signal(false), msg: { error: text => errors.push(text) },
        I18N: { Authentication: { login: { sessionNotEstablished: "retry" } } },
      });
      await page.ngOnInit();
      assert.equal(page.oauthLoading(), false);
      assert.deepEqual(errors, ["retry"]);
    }
  });
}

checkAdminPages(templates);

test("Approval start protects changed input and uploads on Back and blocks Back during creation", async () => {
  const fixture = editorFixture();
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { Subject, firstValueFrom, filter, take, of } = angular("rxjs");
  const { NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped } = angular("@angular/router");
  let answer = false, saving = false, prompts = 0, cancels = 0, closed = 0, nav;
  const router = { currentNavigation: () => nav, events: new Subject(), url: "/start", serializeUrl: url => url };
  const modal = {
    openModals: [],
    confirm: options => { prompts++; return { afterClose: of(answer && options.nzOnOk()) }; },
    create: options => {
      const ref = { options, afterClose: new Subject(), getState: () => 0, getElement: () => element,
        getContentComponent: () => page, close: () => { closed++; ref.afterClose.complete(); },
        triggerCancel: () => { cancels++; return options.nzOnCancel(page); } };
      modal.openModals.push(ref);
      return ref;
    },
  };
  const element = { inert: false };
  const guards = loadEditor(path.join(libs, "geex-angular/src/delon/base/form-modal.ts"), {
    ...fixture, Router: router, NzModalService: modal, NzModalState: { OPEN: 0 }, firstValueFrom,
    NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped, filter, take,
  });
  const { StartApprovalFlowService, StartApprovalFlowComponent } = loadEditor(path.join(templates,
    "approval-flows/components/start-flow/start-flow.component.ts"),
    { ...fixture, ...guards, Injectable: () => type => type, NzModalService: modal, GEEX_I18N: geexI18nPacks["en-us"] });
  const page = Object.assign(new StartApprovalFlowComponent(), {
    cdr: { markForCheck() {} }, mutation: { pending: () => saving },
    dynamicForm: { filesReady: () => true, readValues: () => page.draft.values },
  });
  const dialog = page.modal = new StartApprovalFlowService().open({ title: "Start flow" });
  const back = id => {
    nav = { id, trigger: "popstate", finalUrl: "/previous" };
    return guards.canLeaveGeexForms();
  };
  page.applyTemplate({ id: "a", name: "New", revision: "v1", nodes: [{ auditUserId: "u" }] });
  page.form.controls.description.setValue("Keep this");
  assert.equal(await back(1), false);
  assert.equal(dialog.options.nzCloseOnNavigation, false);
  assert.equal(prompts, 1);
  assert.equal(page.form.value.description, "Keep this");
  await page.close();
  assert.equal(cancels, 1);
  assert.equal(prompts, 2);
  assert.equal(closed, 0);
  saving = true;
  assert.equal(await back(2), false);
  assert.equal(prompts, 2);
  assert.equal(await dialog.options.nzOnCancel(page), false);
  saving = false;
  page.form.controls.description.setValue("");
  page.draft.values = [{ key: "upload", values: ["file"] }];
  assert.equal(await back(3), false);
  assert.equal(prompts, 3);
  page.back();
  assert.equal(await back(4), false);
  assert.equal(prompts, 4);
  answer = true;
  assert.equal(await back(5), true);
  assert.equal(closed, 0);
  router.events.next(new NavigationEnd(5, "/previous", "/previous"));
  assert.equal(closed, 1);
});

test("Approval start ignores an older detail response after editing the new selection", async () => {
  const pending = { a: Promise.withResolvers(), b: Promise.withResolvers() };
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"), { ...editorFixture(), Injectable: () => type => type });
  const page = Object.assign(new StartApprovalFlowComponent(), {
    apollo: { query: ({ variables }) => ({ firstValuePromise: () => pending[variables.id].promise }) },
    cdr: { markForCheck() {} }, selectedId: "a",
  });
  const openA = page.next();
  page.selectedId = "b";
  const openB = page.next();
  const response = id => ({ data: { approvalFlowTemplateById: { id, name: id, revision: id, formFields: [],
    nodes: [{ id: "n", name: "Review", formFields: [] }] } } });
  pending.b.resolve(response("b"));
  await openB;
  page.form.controls.name.setValue("edited B");
  pending.a.resolve(response("a"));
  await openA;
  assert.equal(page.selected.id, "b");
  assert.equal(page.form.value.name, "edited B");
});

test("Approval preserves inaccessible form, recipient and opinion drafts until explicit discard", async () => {
  for (const kind of ["node", "flow", "copy", "opinion", "consult"]) {
    const { page, flow, stub, value } = await approvalDetail();
    const first = page.flow().nodes[0];
    if (kind === "node") page.nodeValues.n1 = value("local");
    if (kind === "flow") page.flowValues = value("local");
    if (kind === "copy") page.setCarbonCopy(first, ["unsubmitted"]);
    if (kind === "opinion" || kind === "consult") {
      page.openAction(kind === "opinion" ? "approve" : "consult", first);
      page.actionMessage = "keep this comment";
    }
    flow.revision = "v2";
    flow.nodes[0].canOperate = flow.nodes[0].canEditForm = flow.canEditForm = false;
    await page.load(true);
    assert.equal(page.refreshRequired(), true, kind);
    assert.equal(page.dirty, true, kind);
    assert.equal(page.flow().revision, "v1");
    assert.equal(page.canSubmit(), false);
    stub.acceptRefresh = true;
    await page.load(true);
    assert.equal(page.dirty, false);
    assert.equal(page.flow().revision, "v2");
  }
});

test("Approval invalidates its original list on a confirmed action even when detail reload fails", async () => {
  const changes = [];
  const { page, stub } = await approvalDetail(changes);
  stub.mutate = () => ({ data: { approveApprovalFlowNode: { id: "n1" } } });
  stub.query = () => { throw Error("offline"); };
  page.openAction("approve", page.flow().nodes[0]);
  await page.submitAction();
  assert.equal(page.loadFailed(), true);
  assert.deepEqual(changes, ["/inbox"]);
});

test("Approval inbox refreshes after closing a successful wizard, never during its result or after cancellation", () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { Subject } = angular("rxjs");
  const { InboxListPage } = loadEditor(path.join(templates, "approval-flows/pages/inbox/list.page.ts"), {
    ...editorFixture(), RoutedListComponent: class {}, ApprovalFlowStatus: { Finished: "Finished" },
  });
  for (const created of [false, true]) {
    const afterClose = new Subject();
    let options, refreshed = 0;
    const page = { startFlow: { open(context) { options = context; return { afterClose }; } }, refresh() { refreshed++; } };
    InboxListPage.prototype.start.call(page);
    if (created) options.onCreated("flow");
    assert.equal(refreshed, 0, "refresh navigates and would destroy the result step");
    afterClose.next(undefined);
    afterClose.complete();
    assert.equal(refreshed, created ? 1 : 0);
  }
});

test("Approval progress includes future steps and excludes superseded history", () => {
  const { InboxListPage } = loadEditor(path.join(templates, "approval-flows/pages/inbox/list.page.ts"), {
    ...editorFixture(), RoutedListComponent: class {}, ApprovalFlowStatus: { Finished: "Finished" },
  });
  const step = (isApproved, isEffective) => ({ nodeStatus: { isApproved }, isEffective });
  const nodes = [step(true, false), step(false, false), step(true, true), step(false, true), step(false, true)];
  assert.equal(InboxListPage.prototype.progressPercent({ nodes, status: "Processing" }), 33);
  assert.equal(InboxListPage.prototype.progressPercent({ nodes, status: "Finished" }), 100);
});

async function approvalDetail(changes = []) {
  const fixture = editorFixture();
  const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), { ...fixture, firstValueFrom: result => result });
  const { cleanValues } = loadEditor(path.join(templates, "approval-flows/components/dynamic-form/form-model.ts"), { ApprovalFormFieldType: {} });
  const { InboxDetailPage } = loadEditor(path.join(templates, "approval-flows/pages/inbox/detail.page.ts"), {
    injectGeexListRefresh: () => () => changes.push("/inbox"),
    ...fixture, ...approvalReader, ...approvalOperations, cleanValues, GeexMutation, ViewChildren: () => () => {},
    GEEX_I18N: { ...geexI18nPacks["en-us"], Common: { message: { operationSuccess: "saved" } }, ApprovalFlows: { detail: {
      copySaved: "copied", resolveDrafts: "drafts",
    } } },
    ActivatedRoute: { snapshot: { paramMap: { get: () => "f" } } },
  });
  const value = text => [{ key: "note", values: [text] }];
  const node = id => ({ id, index: id === "n1" ? 0 : 1, canEditForm: true, canOperate: true, carbonCopyUserIds: [], formValues: value(id) });
  const flow = { id: "f", revision: "v1", canEditForm: true, formValues: value("f"), nodes: [node("n1"), node("n2")] };
  const calls = [], notices = [];
  const stub = {
    query: () => ({ data: { approvalFlowById: structuredClone(flow) } }),
    mutate: () => { throw Error("offline"); },
  };
  const page = Object.assign(new InboxDetailPage(), {
    apollo: { query: options => ({ firstValuePromise: async () => stub.query(options) }) },
    message: { success: text => notices.push(text), warning: text => notices.push(text), error: text => notices.push(text) },
  });
  page.mutation.I18N = geexI18nPacks["en-us"];
  page.mutation.modal = { confirm(options) {
    if (stub.acceptRefresh) options.nzOnOk();
    return { afterClose: Promise.resolve() };
  } };
  page.mutation.apollo = { mutate: async ({ mutation, variables }) => {
    const [field] = getOperationAST(mutation).selectionSet.selections;
    const args = Object.fromEntries(field.arguments.map(arg => [arg.name.value, valueFromASTUntyped(arg.value, variables)]));
    calls.push([field.name.value, structuredClone(args)]);
    return stub.mutate(field.name.value, args);
  } };
  await page.load();
  return { page, value, flow, cleanValues, calls, notices, stub };
}

test("Approval protects a pending file as the only draft during closing and change review", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const html = path.join(templates, "approval-flows/pages/inbox/detail.page.html");
  const template = angular("@angular/compiler").parseTemplate(read(html), html);
  assert.equal(template.errors, null);
  const detail = template.nodes[0].children.flatMap(node => node.branches ?? [])
    .find(branch => branch.children.some(child => child.attributes?.some(attr => attr.value === "flow-main")));
  const { ApprovalDynamicFormComponent } = loadEditor(path.join(templates,
    "approval-flows/components/dynamic-form/dynamic-form.component.ts"), {
    ...editorFixture(), ApprovalFormFieldType: { File: "File" },
    Input: () => () => {}, Output: () => () => {}, ViewChildren: () => () => {},
    EventEmitter: class {},
  });
  for (const status of ["uploading", "error"]) {
    const { page, flow, stub } = await approvalDetail();
    const editor = new ApprovalDynamicFormComponent();
    const file = { status };
    editor.uploads = { toArray: () => [{ fileList: [file] }] };
    page.forms = { toArray: () => [editor] };
    assert.equal(page.dirty, true, status);
    flow.revision = "v2";
    await page.load(true);
    assert.equal(page.flow().revision, "v1");
    await page.checkFlow(() => true);
    assert.equal(page.flow().revision, "v1");
    assert.equal(page.refreshRequired(), true);
    assert.equal(page.dirty, true);
    stub.acceptRefresh = true;
    const query = stub.query;
    const pending = Promise.withResolvers();
    stub.query = () => pending.promise;
    const loading = page.load(true);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(page.loading(), true);
    const mounted = vm.runInNewContext(detail.expression.source, { loading: page.loading, flow: page.flow });
    pending.reject(new Error("offline"));
    await loading;
    assert.ok(mounted, "keep the upload controls mounted until a successful read");
    assert.equal(page.loadFailed(), true);
    assert.equal(page.dirty, true);
    file.status = "done";
    assert.equal(page.dirty, false);
    stub.query = query;
    await page.load(true);
    assert.equal(page.flow().revision, "v2");
  }
});

test("Approval save re-reads its committed version while an older check is pending", async () => {
  const { ApolloClient, InMemoryCache, ApolloLink, Observable } =
    createRequire(path.join(libs, "geex-angular/package.json"))("@apollo/client/core");
  const { page, value, flow, stub } = await approvalDetail();
  const hold = Promise.withResolvers(), inflight = Promise.withResolvers(), submitted = Promise.withResolvers();
  const reads = [];
  const link = new ApolloLink(() => new Observable(observer => {
    const copy = structuredClone(flow);
    reads.push(copy.revision);
    inflight.resolve();
    function send() { observer.next({ data: { approvalFlowById: copy } }); observer.complete(); }
    if (copy.revision === "v1") void hold.promise.then(send);
    else send();
  }));
  const client = new ApolloClient({ cache: new InMemoryCache(), link });
  stub.query = options => client.query(options);
  stub.mutate = (_, args) => {
    flow.formValues = args.values;
    flow.revision = "v2";
    submitted.resolve();
    return { data: { saveApprovalFlowForm: { id: flow.id } } };
  };
  page.flowValues = value("edited");
  const review = page.checkFlow(() => true);
  await inflight.promise;
  const saving = page.saveFlow({ validate: () => true, readValues: () => page.flowValues });
  await submitted.promise;
  await new Promise(setImmediate);
  hold.resolve();
  await Promise.all([review, saving]);
  client.stop();
  assert.deepEqual(reads, ["v1", "v2"]);
  assert.equal(page.flow()?.revision, "v2");
  assert.equal(page.flowValues[0].values[0], "edited");
  assert.equal(page.dirty, false);
});

test("Approval sends changed node values in a single operation and retains drafts on rejection", async () => {
  const { page, calls, value, notices, stub } = await approvalDetail();
  const node = page.flow().nodes[0];
  page.openAction("approve", node);
  page.actionMessage = "ok";
  page.nodeValues.n1 = value("draft");
  await page.submitAction();
  const request = ["approveApprovalFlowNode", { request: { nodeId: "n1", revision: "v1", message: "ok", values: value("draft") } }];
  assert.deepEqual(calls, [request]);
  assert.equal(page.nodeAction, "approve");
  assert.deepEqual(page.nodeValues.n1, value("draft"));
  await page.submitAction();
  assert.equal(calls.length, 1, "an unknown outcome requires a fresh read");
  page.cancelAction();
  page.openAction("approve", page.flow().nodes[0]);
  await page.submitAction();
  assert.equal(calls.length, 1, "reopening cannot bypass the required review");
  await page.load(true);
  page.openAction("approve", page.flow().nodes[0]);
  page.mutation.I18N = { Geex: { mutation: { unconfirmed: "unconfirmed" } } };
  page.mutation.message = page.message;
  stub.mutate = () => ({ data: { approveApprovalFlowNode: { id: "different" } } });
  await page.submitAction();
  assert.deepEqual(notices, ["unconfirmed"]);
  assert.equal(page.nodeAction, "approve");
  assert.equal(page.actionMessage, "ok");
  await page.load(true);
  page.openAction("approve", page.flow().nodes[0]);
  stub.mutate = () => ({ data: { approveApprovalFlowNode: { id: "n1" } } });
  await page.submitAction();
  assert.deepEqual(calls, [request, request, request]);
  assert.equal(page.nodeAction, null);
});

for (const section of ["flow", "node"]) {
  test("Approval " + section + " conflict preserves the old revision until the user discards stale input", async () => {
    const { page, flow, calls, value, stub } = await approvalDetail();
    page.flowValues = value("unsaved flow");
    page.nodeValues.n1 = value("unsaved node");
    flow.revision = "v2";
    flow.formValues = value("new flow");
    flow.nodes[0].formValues = value("new node");
    stub.mutate = () => { throw { status: 409 }; };
    const save = () => section === "flow"
      ? page.saveFlow({ validate: () => true, readValues: () => page.flowValues })
      : page.saveNode(page.flow().nodes[0]);
    await save();
    assert.equal(calls[0][1].revision, "v1");
    assert.equal(page.flow().revision, "v1");
    assert.equal(page.flowValues[0].values[0], "unsaved flow");
    assert.equal(page.nodeValues.n1[0].values[0], "unsaved node");
    await save();
    assert.equal(calls.length, 1);
    stub.acceptRefresh = true;
    await page.load(true);
    assert.equal(page.flow().revision, "v2");
    assert.equal(page.flowValues[0].values[0], "new flow");
    assert.equal(page.nodeValues.n1[0].values[0], "new node");
    assert.equal(page.dirty, false);
  });
}

test("Approval background refresh never attaches an old complete form to a new revision", async () => {
  const { page, flow, value, stub } = await approvalDetail();
  const amount = number => ({ key: "amount", values: [number] });
  flow.nodes[0].formValues.push(amount("100"));
  await page.load();
  page.nodeValues.n1 = [...value("local"), amount("100")];
  flow.revision = "v2";
  flow.nodes[0].formValues = [...value("n1"), amount("300")];
  await page.load(true);
  assert.equal(page.flow().revision, "v1");
  assert.equal(page.nodeValues.n1[0].values[0], "local");
  stub.acceptRefresh = true;
  await page.load(true);
  assert.equal(page.flow().revision, "v2");
  assert.equal(page.nodeValues.n1.find(item => item.key === "amount").values[0], "300");
  assert.equal(page.dirty, false);
});

test("Approval reopens the same decision only on explicit confirmation after a newer version is reviewed", async () => {
  const { page, flow, calls, value, stub } = await approvalDetail();
  page.openAction("approve", page.flow().nodes[0]);
  page.actionMessage = "reviewed";
  page.nodeValues.n1 = value("draft");
  flow.revision = "v2";
  flow.formValues = value("changed by creator");
  flow.nodes[0].formValues = value("changed by approver");
  stub.mutate = () => { throw Object.assign(new Error("Conflict"), { status: 409 }); };
  await page.submitAction();
  assert.equal(calls[0][1].request.revision, "v1");
  assert.equal(page.approvalUnconfirmed(), true);
  assert.equal(page.dirty, true);
  stub.acceptRefresh = true;
  const read = stub.query;
  stub.query = () => { throw Error("offline"); };
  await page.load(true);
  assert.equal(page.loadFailed(), true);
  assert.equal(page.nodeAction, null);
  assert.equal(page.approvalUnconfirmed(), true);
  stub.query = read;
  await page.load(true);
  assert.equal(page.approvalUnconfirmed(), false);
  assert.equal(page.nodeAction, null);
  assert.equal(page.flowValues[0].values[0], "changed by creator");
  assert.equal(page.nodeValues.n1[0].values[0], "changed by approver");
  await page.submitAction();
  assert.equal(calls.length, 1);
  page.openAction("approve", page.flow().nodes[0]);
  assert.equal(page.actionMessage, "");
  page.actionMessage = "reviewed again";
  page.nodeValues.n1 = value("draft");
  stub.mutate = () => {
    flow.nodes[0].canEditForm = flow.nodes[0].canOperate = false;
    flow.nodes[0].formValues = value("draft");
    return { data: { approveApprovalFlowNode: { id: "n1" } } };
  };
  await page.submitAction();
  assert.deepEqual(calls[1][1].request, { nodeId: "n1", revision: "v2", message: "reviewed again", values: value("draft") });
  assert.equal(page.dirty, false);
});

test("Approval detail guards the route and tracks only unsaved fields, action inputs and recipients", async () => {
  const { page, value } = await approvalDetail();
  const { canLeaveGeexEdit, cachedEditor } = loadEditor(path.join(libs, "geex-angular/src/delon/router/geex-tab.service.ts"), {
    Injectable: () => type => type,
  });
  const { approvalFlowsPagesRoutes } = loadEditor(path.join(templates, "approval-flows/pages/approval-flows-pages.routes.ts"), {
    canLeaveGeexEdit, InboxDetailPage: page.constructor,
  });
  const route = approvalFlowsPagesRoutes.find(entry => entry.component === page.constructor);
  assert.equal(route.data.tab.reuse, "path");
  assert.equal(route.canDeactivate[0], canLeaveGeexEdit);
  const editor = cachedEditor({ componentRef: { instance: page } });
  assert.equal(editor, page);
  assert.equal(editor.dirty, false);
  page.flowValues = value("updated");
  assert.equal(editor.dirty, true);
  page.flowValues = [...value("f"), { key: "optional", values: [] }];
  assert.equal(editor.dirty, false);
  page.nodeValues.n2 = value("other draft");
  assert.equal(editor.dirty, true);
  page.nodeValues.n2 = value("n2");
  assert.equal(editor.dirty, false);
  const node = page.flow().nodes[0];
  page.setCarbonCopy(node, ["new"]);
  assert.equal(editor.dirty, true);
  page.setCarbonCopy(node, []);
  assert.equal(editor.dirty, false);
  page.openAction("approve", node);
  assert.equal(editor.dirty, false);
  page.actionMessage = "draft";
  assert.equal(editor.dirty, true);
  await page.load(true);
  assert.equal(editor.dirty, true);
  page.openAction("approve", page.flow().nodes[0]);
  assert.equal(page.actionMessage, "draft");
  page.actionMessage = "";
  assert.equal(editor.dirty, false);
});

test("Approval leaves confirmed node values clean even if the follow-up read fails", async () => {
  const { page, value, stub } = await approvalDetail();
  page.nodeValues.n1 = value("changed");
  const pending = Promise.withResolvers();
  stub.mutate = () => pending.promise;
  stub.query = () => { throw Error("offline"); };
  const saving = page.saveNode(page.flow().nodes[0]);
  assert.equal(page.saving, true);
  pending.resolve({ data: { saveApprovalFlowNodeForm: { id: "n1" } } });
  await saving;
  assert.equal(page.saving, false);
  assert.equal(page.loadFailed(), true);
  assert.equal(page.dirty, false);
  page.nodeValues.n2 = value("other draft");
  assert.equal(page.dirty, true);
});

test("Approval prevents losing pending copies and form edits, then allows an explicit discard", async () => {
  for (const action of ["approve", "transfer", "reject", "close"]) {
    const { page, calls, value, notices } = await approvalDetail();
    const [node, last] = page.flow().nodes;
    page.setCarbonCopy(node, ["recipient"]);
    page.openAction(action, node);
    await page.submitAction();
    assert.equal(page.nodeAction, null);
    assert.equal(notices.at(-1), "drafts");
    assert.deepEqual([...page.newCarbonCopyIds(node)], ["recipient"]);
    page.setCarbonCopy(node, []);
    page.nodeValues.n1 = value("local");
    if (action !== "approve") {
      page.openAction(action, node);
      assert.equal(page.nodeAction, null);
    }
    page.discardForm(node);
    page.flowValues = value("flow draft");
    page.openAction("approve", last);
    assert.equal(page.nodeAction, null);
    page.openAction("close", node);
    assert.equal(page.nodeAction, null);
    page.discardForm();
    page.openAction(action, node);
    assert.equal(page.nodeAction, action);
    assert.deepEqual(calls, []);
  }
});

test("Approval keeps a conflicting decision visible when the user accepts refresh but the read fails", async () => {
  for (const action of ["reject", "transfer", "close"]) {
    const { page, calls, flow, stub } = await approvalDetail();
    page.openAction(action, page.flow().nodes[0]);
    page.actionMessage = "correction";
    page.targetNodeId = "n1";
    page.selectedUser = "reviewer";
    const query = stub.query;
    stub.mutate = () => { throw { status: 409 }; };
    stub.acceptRefresh = true;
    stub.query = () => { throw Error("offline"); };
    await page.submitAction();
    assert.equal(page.refreshRequired(), true);
    assert.equal(page.nodeAction, action);
    assert.equal(page.actionMessage, "correction");
    assert.equal(page.selectedUser, "reviewer");
    assert.equal(page.targetNodeId, "n1");
    await page.submitAction();
    assert.equal(calls.length, 1);
    flow.revision = "v2";
    stub.query = query;
    await page.load(true);
    assert.equal(page.nodeAction, null);
    assert.equal(page.flow().revision, "v2");
    assert.equal(calls.length, 1);
  }
});

test("Approval uses the reviewed revision and server-selected rejection targets", async () => {
  for (const action of ["transfer", "reject", "close"]) {
    const { page, calls, stub } = await approvalDetail();
    const last = page.flow().nodes[1];
    page.flow().rejectTargetNodeIds = [last.id];
    page.openAction(action, last);
    assert.deepEqual(page.rejectTargets().map(node => node.id), ["n2"]);
    page.actionMessage = "fix";
    page.targetNodeId = last.id;
    page.selectedUser = "receiver";
    stub.mutate = key => ({ data: { [key]: action === "close" ? true : { id: last.id } } });
    await page.submitAction();
    assert.equal(calls.length, 1);
    assert.equal(calls[0][1].revision, "v1");
    assert.equal(calls[0][1].nodeId, "n2");
  }
});

test("Approval omits unchanged form values but explicitly sends clearing", async () => {
  const { page, calls, stub } = await approvalDetail();
  stub.mutate = (_, { request }) => ({ data: { approveApprovalFlowNode: { id: request.nodeId } } });
  const empty = page.flow().nodes[1];
  empty.formFields = [];
  empty.formValues = [];
  page.nodeValues.n2 = [];
  page.openAction("approve", empty);
  await page.submitAction();
  page.openAction("approve", page.flow().nodes[0]);
  await page.submitAction();
  page.nodeValues.n1 = [];
  page.openAction("approve", page.flow().nodes[0]);
  await page.submitAction();
  assert.deepEqual(calls, [
    ["approveApprovalFlowNode", { request: { nodeId: "n2", revision: "v1", message: "" } }],
    ["approveApprovalFlowNode", { request: { nodeId: "n1", revision: "v1", message: "" } }],
    ["approveApprovalFlowNode", { request: { nodeId: "n1", revision: "v1", message: "", values: [] } }],
  ]);
});

test("Approval refresh with a GraphQL error keeps all drafts and retries only the read after a confirmed write", async t => {
  const { page, flow, calls, value, notices, stub } = await approvalDetail();
  page.flowValues = value("draft");
  page.nodeValues.n2 = value("later");
  page.setCarbonCopy(flow.nodes[1], ["A"]);
  page.openAction("transfer", page.flow().nodes[0]);
  page.selectedUser = "new";
  stub.mutate = () => ({ data: { transferApprovalFlowNode: { id: "n1" } } });
  const query = stub.query;
  let responseCount = 0;
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { ApolloClient, ApolloLink, InMemoryCache } = angular("@apollo/client/core");
  const { of } = angular("rxjs");
  const { geexApolloDefaultOptions } = loadEditor(path.join(libs, "geex-angular/src/provide-geex-apollo.ts"),
    { InjectionToken: class {} });
  const client = new ApolloClient({
    cache: new InMemoryCache(), defaultOptions: geexApolloDefaultOptions,
    link: new ApolloLink(() => {
      responseCount++;
      return of({ data: { approvalFlowById: null }, errors: [{ message: "failed", path: ["approvalFlowById"] }] });
    }),
  });
  t.after(() => client.stop());
  stub.query = options => client.query(options);
  await page.submitAction();
  assert.equal(responseCount, 1);
  assert.equal(page.flow()?.id, "f");
  assert.deepEqual(notices, ["saved"]);
  assert.equal(page.nodeAction, null);
  assert.equal(page.loadFailed(), true);
  assert.deepEqual(page.flowValues, value("draft"));
  assert.deepEqual(page.nodeValues.n2, value("later"));
  assert.deepEqual([...page.carbonCopyValues.n2], ["A"]);
  await page.saveCarbonCopy(page.flow().nodes[1]);
  assert.equal(calls.length, 1, "stale data cannot start a second write");
  stub.query = query;
  await page.load(true);
  assert.equal(page.loadFailed(), false);
  assert.equal(calls.length, 1);
  assert.deepEqual([...page.carbonCopyValues.n2], ["A"]);
});

test("Approval discards incomplete responses and reports absence only after a successful query", async () => {
  const { page, stub } = await approvalDetail();
  for (const response of [{ data: {} }, { data: { approvalFlowById: { id: "f" } } },
    { data: { approvalFlowById: { id: "other", revision: "v1" } } }, { data: { approvalFlowById: null }, error: Error() }]) {
    stub.query = () => response;
    await page.load(true);
    assert.equal(page.flow().id, "f");
    assert.equal(page.loadFailed(), true);
  }
  stub.query = () => ({ data: { approvalFlowById: null } });
  await page.load(true);
  assert.equal(page.flow(), null);
  assert.equal(page.loadFailed(), false);
});

test("Approval CC submits the reviewed recipients once and refreshes only after confirmation", async () => {
  const changes = [];
  const { page, flow, calls, notices, stub } = await approvalDetail(changes);
  const node = page.flow().nodes[0];
  page.setCarbonCopy(node, ["A", "B", "A"]);
  stub.mutate = () => { throw Error("offline"); };
  await page.saveCarbonCopy(node);
  const request = ["carbonCopyApprovalFlowNode", { nodeId: node.id, userIds: ["A", "B"], revision: "v1" }];
  assert.deepEqual(calls, [request]);
  assert.deepEqual([...page.newCarbonCopyIds(page.flow().nodes[0])], ["A", "B"]);
  assert.deepEqual(notices, []);
  assert.deepEqual(changes, []);
  stub.mutate = (_, { userIds }) => {
    flow.nodes[0].carbonCopyUserIds = userIds;
    flow.revision = "v2";
    return { data: { carbonCopyApprovalFlowNode: { id: node.id, carbonCopyUserIds: userIds } } };
  };
  await page.saveCarbonCopy(page.flow().nodes[0]);
  assert.deepEqual(calls, [request, request]);
  assert.deepEqual(notices, ["copied"]);
  assert.deepEqual(changes, ["/inbox"]);
  assert.equal(page.flow().revision, "v2");
  assert.equal(page.dirty, false);
});

test("Approval CC retains stale selections until the reviewer chooses to refresh", async () => {
  const { page, flow, calls, notices, stub } = await approvalDetail();
  const node = page.flow().nodes[0];
  page.setCarbonCopy(node, ["A", "B"]);
  flow.revision = "v2";
  flow.nodes[0].carbonCopyUserIds = ["A"];
  stub.mutate = () => { throw { status: 409 }; };
  await page.saveCarbonCopy(node);
  assert.equal(page.refreshRequired(), true);
  assert.equal(page.flow().revision, "v1");
  assert.deepEqual([...page.newCarbonCopyIds(node)], ["A", "B"]);
  await page.saveCarbonCopy(node);
  assert.equal(calls.length, 1);
  stub.acceptRefresh = true;
  await page.load(true);
  assert.equal(page.flow().revision, "v2");
  assert.equal(page.dirty, false);
  assert.deepEqual([...page.carbonCopyValues.n1], ["A"]);
  assert.deepEqual(notices, []);
  page.setCarbonCopy(page.flow().nodes[0], ["A", "B"]);
  await page.saveCarbonCopy(node);
  assert.equal(calls.length, 1);
  await page.saveCarbonCopy(page.flow().nodes[0]);
  assert.deepEqual(calls[1], ["carbonCopyApprovalFlowNode", { nodeId: node.id, userIds: ["B"], revision: "v2" }]);
});

test("Approval CC needs the entire selected set in the returned node", async () => {
  const { page, calls, notices, stub } = await approvalDetail();
  page.mutation.message = page.message;
  const node = page.flow().nodes[0];
  page.setCarbonCopy(node, ["A", "B"]);
  stub.mutate = () => ({ data: { carbonCopyApprovalFlowNode: { id: node.id, carbonCopyUserIds: ["A"] } } });
  await page.saveCarbonCopy(node);
  assert.equal(calls.length, 1);
  assert.deepEqual(notices, [geexI18nPacks["en-us"].Geex.mutation.unconfirmed]);
  assert.deepEqual([...page.newCarbonCopyIds(page.flow().nodes[0])], ["A", "B"]);
});

for (const section of ["flow", "node"]) {
  test("Approval " + section + " save preserves later edits, sibling drafts and unsent copies", async () => {
    const { page, value, flow, cleanValues } = await approvalDetail();
    const pending = Promise.withResolvers();
    let discard = false;
    page.mutation = { run: () => pending.promise, confirmRefresh: async () => discard };
    page.flowValues = value("flow draft");
    page.nodeValues.n1 = value("node draft");
    page.nodeValues.n2 = value("other draft");
    page.setCarbonCopy(flow.nodes[1], ["copy"]);
    const saving = section === "flow"
      ? page.saveFlow({ validate: () => true, readValues: () => cleanValues(page.flowValues) })
      : page.saveNode(flow.nodes[0]);
    if (section === "flow") flow.formValues = page.flowValues;
    else flow.nodes[0].formValues = page.nodeValues.n1;
    page.flowValues = value("later flow");
    page.nodeValues.n1 = value("later node");
    pending.resolve(true);
    await saving;
    assert.equal(page.flowValues[0].values[0], "later flow");
    assert.equal(page.nodeValues.n1[0].values[0], "later node");
    assert.equal(page.nodeValues.n2[0].values[0], "other draft");
    assert.deepEqual([...page.newCarbonCopyIds(flow.nodes[1])], ["copy"]);
    flow.nodes[0].canEditForm = false;
    await page.load(true);
    assert.equal(page.refreshRequired(), true);
    assert.equal(page.loadFailed(), false);
    assert.equal(page.nodeValues.n1[0].values[0], "later node");
    assert.equal(page.nodeValues.n2[0].values[0], "other draft");
    assert.deepEqual([...page.newCarbonCopyIds(flow.nodes[1])], ["copy"]);
    discard = true;
    await page.load(true);
    assert.equal(page.refreshRequired(), false);
    assert.equal(page.nodeValues.n1[0].values[0], flow.nodes[0].formValues[0].values[0]);
  });
}

test("User selector refreshes on reopen and keeps locked recipients across late responses", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { SimpleChange } = angular("@angular/core");
  const { map, from, firstValueFrom } = angular("rxjs");
  const { UserSelectDirective } = loadEditor(path.join(templates, "identity/directives/user-select.directive.ts"), {
    ...editorFixture(), SimpleChange, map, NzSelectComponent: { nzPlaceHolder: "select" }, Input: () => () => {}, Directive: () => type => type,
  });
  const queue = [];
  const page = Object.assign(new UserSelectDirective(), {
    options: [], lockedIds: new Set(), host: { ngOnChanges() {} }, cdr: { markForCheck() {} },
    apollo: { query: options => {
      const task = Promise.withResolvers();
      queue.push({ ...task, options });
      const result = from(task.promise.then(usersCache => ({ data: { usersCache } })));
      return { pipe: operator => ({ firstValuePromise: () => firstValueFrom(result.pipe(operator)) }) };
    } },
  });
  const first = page.ensureOptions();
  queue[0].resolve([{ id: "old", username: "old" }]);
  await first;
  page.lockedUserIds = ["kept"];
  const stale = page.ensureOptions();
  const current = page.ensureOptions();
  assert.equal(queue.length, 3);
  assert.equal(queue[2].options.fetchPolicy, "no-cache");
  queue[2].resolve([{ id: "new", username: "new" }]);
  await current;
  queue[1].resolve([{ id: "old", username: "old" }]);
  await stale;
  assert.deepEqual(Array.from(page.host.nzOptions, o => [o.value, o.disabled]), [["new", false], ["kept", true]]);
  page.userScope = { enabledOnly: true, orgCode: "sales" };
  const filtered = page.ensureOptions();
  queue.at(-1).resolve([
    { id: "off", isEnable: false, orgCodes: ["sales"] },
    { id: "other", isEnable: true, orgCodes: ["other"] },
    { id: "enabled", isEnable: true, orgCodes: ["sales"] },
  ]);
  await filtered;
  assert.deepEqual(Array.from(page.host.nzOptions, o => o.value), ["enabled", "kept"]);
  page.userScope = { enabledOnly: true, orgCode: "other" };
  assert.deepEqual(Array.from(page.host.nzOptions, o => o.value), ["other", "kept"]);
});

function unreadFixture(receipt, changes = { reset() {}, notify() {}, watch() { return () => {}; } }) {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal, computed } = angular("@angular/core");
  const { of, Subject, Subscription, firstValueFrom, map, from } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const { createMessagingModule } = loadEditor(path.join(libs, "geex-extensions-messaging/src/messaging.module.ts"), {
    guardedSignal, signal, firstValueFrom, Subscription, map, Subject, GeexDataChanges: "changes",
    ...loadEditor(path.join(libs, "geex-angular/src/delon/base/list-page.ts"), {}),
    Apollo: "apollo", OAuthService: "auth", DestroyRef: "destroy",
  });
  const events = new Subject(), notifications = new Subject(), queue = [];
  const apollo = {
    use: () => ({ subscribe: () => notifications }),
    query: ({ variables }) => {
      const task = Promise.withResolvers();
      queue.push({ ...task, ...variables });
      return from(task.promise);
    },
    mutate: ({ variables }) => {
      requests.push(variables.request);
      return receipt ? from(receipt.promise) : of({ data: { markMessagesRead: true } });
    },
  };
  const services = { apollo, changes, destroy: { onDestroy() {} }, auth: { events, hasValidAccessToken: () => true } };
  const module = createMessagingModule({ get: key => services[key] });
  const requests = [];
  const reply = (index, ids, totalCount = ids.length) => queue[index].resolve({
    data: { unreadMessages: { items: ids.map(id => ({ id, receipt: { id: "row-" + id, generation: String(index), __typename: "MessageReceipt" } })), totalCount } },
  });
  const ids = computed(() => {
    try { return Array.from(module.unreadMessages(), row => row.id); } catch { return []; }
  });
  return { module, queue, reply, ids, events, notifications, requests };
}

test("Navigating from a message respects a previously rejected read receipt", async () => {
  const fixture = editorFixture();
  const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), { ...fixture, firstValueFrom: x => x });
  const receipt = Promise.withResolvers();
  const { module: messaging, requests } = unreadFixture(receipt);
  const geex = { messaging, authentication: { user: () => ({ id: "u" }) } };
  const { messageActions } = loadEditor(path.join(templates, "approval-flows/message-actions.ts"), { geex });
  const navigations = [];
  const { GeexMessageActions } = loadEditor(path.join(libs, "geex-extensions-messaging/src/message-actions.ts"), {
    geex, GeexMutation, Injector: "injector", Injectable: () => x => x, InjectionToken: class {},
    inject: token => token === "injector" ? { get: () => ({ navigate: async path => !!navigations.push(path) }) } : [messageActions],
  });
  const row = { id: "m", receipt: { id: "r", generation: "v1" }, meta: { ApprovalFlowId: "flow1" } };
  const mutation = new GeexMutation();
  mutation.confirmRefresh = async () => false;
  const first = messaging.acknowledge(mutation, [row.receipt], "u", () => {});
  receipt.reject({ status: 409 });
  await first;
  const actions = new GeexMessageActions();
  assert.equal(await actions.execute("approval-flows.handle", row, "u", mutation), true);
  assert.equal(requests.length, 1);
  assert.equal(navigations.length, 1);
});

test("Mock checkout rechecks an expired payment after a failed confirmation", async () => {
  const fixture = editorFixture();
  const rx = createRequire(path.join(libs, "geex-angular/package.json"))("rxjs");
  const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), { ...fixture, ...rx });
  const { MockPaymentCheckoutPage } = loadEditor(path.join(templates, "mocking/pages/mock-payment-checkout.page.ts"), {
    ...fixture, ...rx, GeexMutation, GEEX_I18N: { Mocking: { checkout: { failed: "failed" } } },
    GET_MOCK_PAYMENT_TRANSACTION: documents.find(op => op.name === "mockPaymentTransaction").document,
    CONFIRM_MOCK_PAYMENT_TRANSACTION: documents.find(op => op.name === "confirmMockPaymentTransaction").document,
  });
  const page = new MockPaymentCheckoutPage();
  const writes = [];
  let reads = 0;
  page.token = "t";
  page.apollo = { query: () => rx.of({ data: { mockPaymentTransaction: { token: "t", status: ++reads === 1 ? "Paying" : "Closed" } } }) };
  page.mutation.apollo = { mutate: request => {
    writes.push(request);
    return rx.throwError(() => ({ status: 400 }));
  } };
  await page.reload();
  await page.confirm("Succeeded");
  await page.confirm("Failed");
  assert.equal(page.tx().status, "Closed");
  assert.equal(writes.length, 1);
  assert.equal(getOperationAST(writes[0].mutation).name.value, "confirmMockPaymentTransaction");
  assert.equal(writes[0].variables.request.token, "t");
  assert.equal(reads, 2);
});

test("Approval inbox sends both participant filters with the requested page", async () => {
  let variables;
  const { InboxListPage } = loadEditor(path.join(templates, "approval-flows/pages/inbox/list.page.ts"), {
    ...editorFixture(), RoutedListComponent: class {}, ApprovalFlowStatus: { Processing: "Processing", Finished: "Finished", Closed: "Closed" },
    approvalListFilter: () => ({ name: { contains: "report" } }),
    SortEnumType: { descend: "descend" },
  });
  const page = Object.assign(new InboxListPage(), {
    pageSort: sort => sort,
    apollo: { query(options) {
      variables = options.variables;
      return { firstValuePromise: async () => ({ data: { approvalFlow: { items: [], totalCount: 4 } } }) };
    } },
  });
  const result = await page.loadPage({ pi: 2, ps: 3, activeAuditUserId: "current", stakeholderUserId: "participant" });
  assert.equal(variables.request.activeAuditUserId, "current");
  assert.equal(variables.request.stakeholderUserId, "participant");
  assert.equal(variables.filter.name.contains, "report");
  assert.equal(variables.skip, 3);
  assert.equal(result.totalCount, 4);
});

test("Management messages pass the recipient to the SDK and clear it on reset", async () => {
  const fixture = editorFixture();
  const { module, queue } = unreadFixture();
  const { MessagingAdminListPage } = loadEditor(path.join(templates, "messaging/pages/admin-messages-list.page.ts"), {
    ...fixture, viewChild: { required: () => () => ({}) },
    RoutedListComponent: class { fb = new fixture.FormBuilder(); }, geex: { messaging: module },
  });
  const page = new MessagingAdminListPage();
  for (const toUserId of ["recipient", null]) {
    const pending = page.loadPage({ pi: 3, ps: 10, toUserId });
    const query = queue.at(-1);
    assert.equal(query.toUserId, toUserId ?? undefined);
    assert.equal(query.skip, 20);
    assert.equal(query.take, 10);
    query.resolve({ data: { messages: { items: [{ id: "m" }], totalCount: 21 } } });
    assert.equal((await pending).totalCount, 21);
  }
});

test("Managed messages read the exact rejected message and reject incomplete results", async () => {
  const { module, queue } = unreadFixture();
  const pending = module.loadMessages({ id: "m", take: 1 });
  assert.deepEqual(structuredClone(queue[0].filter), { id: { eq: "m" } });
  queue[0].resolve({ data: { messages: { totalCount: 1, items: [{ id: "m", revision: "new" }] } } });
  assert.equal((await pending).items[0].revision, "new");
  const retry = module.loadMessages({ id: "m", take: 1 });
  queue[1].resolve({ data: { messages: { totalCount: 1 } } });
  await assert.rejects(retry, /Incomplete list page/);
});

test("Unread messages acknowledge the reviewed delivery only, including after an action awaits navigation", async () => {
  const { module, reply, requests, ids } = unreadFixture();
  const load = module.loadUnreadMessages();
  reply(0, ["m"]);
  const [reviewed] = await load;
  const reload = module.loadUnreadMessages();
  reply(1, ["m"]);
  await reload;
  await module.markMessagesRead([reviewed.receipt], "me");
  assert.deepEqual(JSON.parse(JSON.stringify(requests)), [{ userId: "me", receipts: [{ id: "row-m", generation: "0" }] }]);
  assert.deepEqual(ids(), ["m"]);
});

for (const order of ["refresh first", "receipt first", "verification failed", "signed out"]) {
  test(`Unread messages reconcile a resend with a delayed receipt - ${order}`, async () => {
    const receipt = Promise.withResolvers();
    const { module, queue, reply, ids, events } = unreadFixture(receipt);
    const tick = () => new Promise(resolve => setImmediate(resolve));
    const first = module.loadUnreadMessages();
    reply(0, ["m"]);
    await first;
    const mark = module.markMessagesRead([module.unreadMessages()[0].receipt], "me");
    if (order === "signed out") events.next({ type: "logout" });
    module.onPrivateNotify({ __typename: "NewMessageClientNotify" });
    if (order !== "receipt first") {
      reply(1, ["m", "new"]);
      await tick();
    }
    receipt.resolve({ data: { markMessagesRead: true } });
    await tick();
    if (order === "signed out") {
      assert.equal(await mark, false);
      assert.equal(queue.length, 2);
      assert.deepEqual(ids(), ["m", "new"]);
      return;
    }
    if (order === "receipt first") {
      reply(1, []);
      await tick();
    }
    assert.equal(queue.length, 3);
    if (order === "verification failed") queue[2].reject(new Error("offline"));
    else reply(2, ["m", "new"]);
    assert.equal(await mark, true);
    assert.deepEqual(ids(), ["m", "new"]);
    assert.equal(module.unreadRefreshFailed(), order === "verification failed");
    if (order === "verification failed") {
      const retry = module.loadUnreadMessages();
      reply(3, ["m"]);
      await retry;
      assert.equal(module.unreadRefreshFailed(), false);
      assert.deepEqual(ids(), ["m"]);
    }
  });
}

test("Unread messages preserve the snapshot when paging cannot account for all deliveries", async () => {
  const { module, reply, ids } = unreadFixture();
  const first = module.loadUnreadMessages();
  reply(0, ["m"]);
  await first;
  const second = module.loadUnreadMessages();
  reply(1, [], 1);
  await assert.rejects(second);
  assert.deepEqual(ids(), ["m"]);
  assert.equal(module.unreadRefreshFailed(), true);
});

test("Unread messages include every page of an inbox with more than fifty items", async () => {
  const { module, queue, reply } = unreadFixture();
  const messages = Array.from({ length: 103 }, (_, i) => String(i));
  const load = module.loadUnreadMessages();
  for (const [index, offset] of [0, 50, 100].entries()) {
    assert.equal(queue[index]?.skip, offset);
    reply(index, messages.slice(offset, offset + 50), messages.length);
    await new Promise(resolve => setImmediate(resolve));
  }
  assert.deepEqual(Array.from(await load, row => row.id), messages);
});

test("Unread messages keep acknowledged rows out of an older refresh", async () => {
  const { module, queue, reply, ids } = unreadFixture();
  const first = module.init();
  await new Promise(resolve => setImmediate(resolve));
  reply(0, ["a", "b"]);
  await first;
  const loading = module.loadUnreadMessages();
  assert.equal(await module.markMessagesRead([module.unreadMessages()[0].receipt], "me"), true);
  assert.deepEqual(ids(), ["b"]);
  reply(1, ["a", "b", "c"]);
  await new Promise(resolve => setImmediate(resolve));
  if (queue[2]) reply(2, ["b", "c"]);
  await loading;
  assert.deepEqual(ids(), ["b", "c"]);
});

test("Unread messages cannot cross a logout and the next user's initialization", async () => {
  const { module, queue, reply, ids, events } = unreadFixture();
  const old = module.loadUnreadMessages();
  events.next({ type: "logout" });
  const ready = module.init();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(queue.length, 2);
  reply(1, ["new"]);
  await ready;
  reply(0, ["old"]);
  const stale = await old;
  assert.ok(!stale.some(row => row.id === "old"));
  assert.deepEqual(ids(), ["new"]);
});

test("Unread messages notify a view that first read the inbox before initialization", async () => {
  const { module, reply, ids } = unreadFixture();
  assert.deepEqual(ids(), []);
  const fresh = module.loadUnreadMessages();
  reply(0, ["new"]);
  await fresh;
  assert.deepEqual(ids(), ["new"]);
});

test("A private receipt change reloads the current delivery instead of removing a later generation", async () => {
  let inbox;
  const events = [];
  const { module, queue, reply, ids, notifications } = unreadFixture(undefined, {
    watch(_, listener) { inbox = listener; return () => {}; },
    notify(type, eventId) {
      events.push([type, eventId]);
      if (inbox.types.includes(type) && inbox.active() && !inbox.busy()) void inbox.check(() => true);
    },
  });
  const tick = () => new Promise(resolve => setImmediate(resolve));
  const first = module.init();
  await tick();
  reply(0, ["old", "reissued"]);
  await first;
  notifications.next({ data: { onPrivateNotify: { __typename: "DataChangeClientNotify",
    dataChangeType: "MessageDistribution", eventId: "read" } } });
  assert.deepEqual(events, [["MessageDistribution", "read"]]);
  assert.equal(queue.length, 2);
  reply(1, ["reissued"]);
  await tick();
  assert.deepEqual(ids(), ["reissued"]);
  assert.equal(module.unreadMessages()[0].receipt.generation, "1");
});

test("Unread messages recover on the next notification after the first query fails", async () => {
  const { module, queue, reply, ids, notifications } = unreadFixture();
  const first = module.init();
  await new Promise(resolve => setImmediate(resolve));
  queue[0].reject(new Error("offline"));
  await first;
  notifications.next({ data: { onPrivateNotify: { __typename: "NewMessageClientNotify" } } });
  assert.equal(queue.length, 2);
  reply(1, ["new"]);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(ids(), ["new"]);
});

test("WeChat web and mini program sessions both start a fresh login with the issued token", async () => {
  const GeexAuthLogin = Symbol("GeexAuthLogin"), Apollo = Symbol("Apollo");
  const { of, firstValueFrom } = createRequire(path.join(libs, "geex-angular/package.json"))("rxjs");
  const { createAuthenticationWechatModule } = loadEditor(
    path.join(libs, "geex-extensions-authentication-wechat/src/authentication-wechat.module.ts"),
    { GeexAuthLogin, Apollo, firstValueFrom },
  );
  const logins = [];
  const login = { start: (url, options) => logins.push([url, { ...options }]) };
  const apollo = { mutate: () => of({ data: { resolveLogin: { isLinked: true, session: { token: "mini" } } } }) };
  const services = new Map([[GeexAuthLogin, login], [Apollo, apollo]]);
  const wechat = createAuthenticationWechatModule(services, {});
  wechat.establishSession({ token: "web", returnUrl: "/orders/7" });
  await wechat.loginWithMiniProgramCode("code", "/profile?tab=account");
  assert.deepEqual(logins, [["/orders/7", { token: "web" }], ["/profile?tab=account", { token: "mini" }]]);
});

const GeexModuleActivation = Symbol("GeexModuleActivation");
const activeTenantModule = { enabled: name => () => name === "multiTenant", load: async () => {} };

test("a host without multi-tenancy ignores saved tenants and never sends a tenant operation", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const CookieService = Symbol("CookieService");
  const { createMultiTenantModule } = loadEditor(path.join(libs, "geex-extensions-multi-tenant/src/multi-tenant.module.ts"), {
    CookieService, GeexModuleActivation, guardedSignal, signal, gql: ([source]) => parse(source),
  });
  const module = createMultiTenantModule({ get(token) {
    if (token === GeexModuleActivation) return { enabled: () => () => false, load: async () => {} };
    if (token === CookieService) return { get: () => assert.fail("unexpected cookie read"), put: () => assert.fail("unexpected cookie write") };
    assert.fail("unexpected Apollo request");
  } });
  await module.init();
  await module.init(true);
  assert.equal(module.enabled(), false);
  assert.equal(module.ready(), true);
  assert.equal(module.current(), null);
  assert.equal(module.selection().status, "host");
  assert.equal(module.selection().code, "");
  assert.equal(await module.switchTenant("old"), "unavailable");
  assert.equal(await module.loadTenantData("old"), null);
});

test("Identity distinguishes the organization tree from users in the shared menu", () => {
  const { menuContribution } = loadEditor(path.join(templates, "identity/identity.menu.ts"), {});
  const entries = menuContribution.flatMap(group => group.children);
  assert.equal(entries.find(item => item.link === "/identity/org").icon, "anticon anticon-apartment");
  assert.equal(entries.find(item => item.link === "/identity/user").icon, "anticon anticon-user");
});

test("multi-tenant menu and route predicates follow the same module signal", () => {
  let enabled = false;
  const { multiTenantEnabledCanMatch, isTenantMenuVisible } = loadEditor(
    path.join(libs, "geex-extensions-multi-tenant/src/multi-tenant.navigation.ts"),
    { geex: { multiTenant: { enabled: () => enabled } }, moduleEnabledGuard: predicate => predicate,
      tenantPermissions: { query: "multiTenant_query_tenants" } },
  );
  for (enabled of [false, true]) {
    assert.equal(multiTenantEnabledCanMatch(), enabled);
    for (const item of [{ link: "/tenant" }, { link: "/multi-tenant?page=2" }, { link: "/settings/tenant/shop/edit/name" },
      { i18n: "Common.menu.tenant" }, { acl: "multiTenant_query_tenants" }]) {
      assert.equal(isTenantMenuVisible(item), enabled);
    }
    for (const link of ["/settings", "/tenant-invoices", "/identity", "/settings/edit/tenant"]) {
      assert.equal(isTenantMenuVisible({ link }), true);
    }
  }
});

test("tenant selection reports failed checks locally while direct lookups keep their normal error channel", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { firstValueFrom, throwError } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const CookieService = Symbol("CookieService"), Apollo = Symbol("Apollo"), SilentApollo = Symbol("SilentApollo");
  const { createMultiTenantModule } = loadEditor(path.join(libs, "geex-extensions-multi-tenant/src/multi-tenant.module.ts"), {
    CookieService, GeexModuleActivation, Apollo, SilentApollo, guardedSignal, signal, firstValueFrom, gql: ([source]) => parse(source),
  });
  const checks = [];
  const client = name => ({ mutate({ variables: { code } }) {
    checks.push([name, code]);
    return throwError(() => new Error("offline"));
  } });
  const tenants = createMultiTenantModule(new Map([
    [GeexModuleActivation, activeTenantModule],
    [CookieService, { get: () => "old" }], [Apollo, client("normal")], [SilentApollo, client("silent")],
  ]));
  await tenants.init();
  assert.equal(tenants.selection().status, "unavailable");
  assert.equal(await tenants.switchTenant("new"), "unavailable");
  await assert.rejects(tenants.loadTenantData("other"), /offline/);
  assert.deepEqual(checks, [["silent", "old"], ["silent", "new"], ["normal", "other"]]);
});

test("tenant switching preserves the old choice on unavailable or invalid results and retries only the latest decision", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { of, from, firstValueFrom } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const CookieService = Symbol("CookieService");
  const { createMultiTenantModule } = loadEditor(path.join(libs, "geex-extensions-multi-tenant/src/multi-tenant.module.ts"), {
    CookieService, GeexModuleActivation, guardedSignal, signal, firstValueFrom, gql: ([source]) => parse(source),
  }, [], { location: { hostname: "admin.example.org" } });
  const writes = [], delay = Promise.withResolvers();
  let cookie = "old", online = false;
  const cookies = { get: () => cookie, put: (_, code) => { writes.push(code); cookie = code; } };
  const success = code => ({ data: { checkTenant: { code, name: code, isEnabled: code !== "off" } } });
  const apollo = { mutate({ variables: { code }, errorPolicy, fetchPolicy }) {
    assert.equal(errorPolicy, "none");
    assert.equal(fetchPolicy, "no-cache");
    if (code === "late") return from(delay.promise);
    if (!online) return of({ error: Error("offline") });
    return of(code === "bad" ? { data: { checkTenant: null } } : success(code));
  } };
  const module = createMultiTenantModule({ get: token => token === GeexModuleActivation ? activeTenantModule : token === CookieService ? cookies : apollo });
  await module.init();
  assert.equal(module.selection().status, "unavailable");
  assert.equal(module.ready(), false);
  assert.equal(cookie, "old");
  online = true;
  await module.init(true);
  assert.equal(module.current().code, "old");
  assert.equal(await module.switchTenant("old"), "applied");
  assert.deepEqual(writes, []);
  assert.equal(await module.switchTenant("bad"), "invalid");
  assert.equal(await module.switchTenant("off"), "disabled");
  online = false;
  assert.equal(await module.switchTenant("old"), "unavailable");
  assert.equal(await module.switchTenant("new"), "unavailable");
  assert.equal(module.current().code, "old");
  assert.deepEqual(writes, []);
  online = true;
  const pending = module.switchTenant("late");
  assert.equal(await module.switchTenant("new"), "applied");
  delay.resolve(success("late"));
  assert.equal(await pending, "superseded");
  assert.equal(module.current().code, "new");
  assert.equal(await module.switchTenant(""), "applied");
  assert.equal(module.ready(), true);
  assert.equal(module.selection().status, "host");
  assert.equal(module.current(), null);
  assert.deepEqual(writes, ["new", ""]);
});

test("Anonymous tenant startup requests only the public tenant fields and checks the returned code", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { of, firstValueFrom } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const CookieService = Symbol("CookieService");
  const { createMultiTenantModule } = loadEditor(path.join(libs, "geex-extensions-multi-tenant/src/multi-tenant.module.ts"), {
    CookieService, GeexModuleActivation, guardedSignal, signal, firstValueFrom, gql: ([source]) => parse(source),
  });
  const tenant = { code: "demo", name: "Example", isEnabled: true };
  const requests = [];
  const apollo = { mutate(request) {
    requests.push(request);
    return of({ data: { checkTenant: tenant } });
  } };
  const module = createMultiTenantModule({ get: token => token === GeexModuleActivation ? activeTenantModule : token === CookieService ? { get: () => tenant.code } : apollo });
  await module.init();
  assert.equal(module.current(), tenant);
  assert.equal(requests.length, 1);
  const field = requests[0].mutation.definitions[0].selectionSet.selections[0];
  assert.equal(requests[0].variables.code, tenant.code);
  assert.equal(field.name.value, "checkTenant");
  assert.deepEqual(field.selectionSet.selections.map(node => node.name.value).sort(), ["code", "isEnabled", "name"]);
  assert.equal(await module.loadTenantData("other"), null);
});

test("Geex retries only incomplete modules and shares concurrent attempts", async () => {
  let reads = 0;
  let other = 0;
  const core = loadEditor(path.join(libs, "geex-angular/src/geex.ts"), {
    InjectionToken: class {}, runInInjectionContext: (_, fn) => fn(),
    createUiModule: () => ({ init: async () => ++other }),
  });
  core.configGeex({}, { settings: { init: async () => {
    if (++reads === 1) throw new Error("offline");
    return "ready";
  } } });
  assert.equal((await core.geex.init()).settings, null);
  const [one, two] = await Promise.all([core.geex.init(), core.geex.init()]);
  assert.equal(one.settings, "ready");
  assert.equal(one, two);
  assert.equal(other, 1);
  assert.equal(reads, 2);
  await core.geex.init(true);
  assert.equal(other, 2);
  assert.equal(reads, 3);
});

for (const change of ["sign-in", "user", "tenant"]) {
  test("Geex retries failed settings after a " + change + " change without exposing the previous snapshot", async () => {
    const angular = createRequire(path.join(libs, "geex-angular/package.json"));
    const { signal } = angular("@angular/core");
    const { firstValueFrom, of, throwError } = angular("rxjs");
    const core = loadEditor(path.join(libs, "geex-angular/src/geex.ts"), {
      InjectionToken: class {}, runInInjectionContext: (_, fn) => fn(),
      createUiModule: () => ({ init: async () => {} }),
    });
    const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
    const { createSettingsModule } = loadEditor(path.join(libs, "geex-extensions-settings/src/settings.module.ts"), {
      Geex: core.Geex, guardedSignal, signal, firstValueFrom, gql: () => ({}),
    });
    const user = signal(change === "sign-in" ? null : { id: "A" });
    const selection = signal({ code: "tenant-a", status: "active" });
    let offline = false;
    let reads = 0;
    let refreshing;
    const apollo = {
      query(options) {
        assert.equal(options.context?.queryDeduplication, false);
        reads++;
        return offline ? throwError(() => new Error("offline")) :
          of({ data: { activeSettings: [{ name: "key", value: user().id + "/" + selection().code }] } });
      },
    };
    const injector = { get: token => token === core.Geex ? core.geex : apollo };
    core.configGeex(injector, {
      settings: createSettingsModule(injector),
      authentication: {
        user,
        init(force) {
          if (force && change === "user") {
            refreshing = new Promise(resolve => setImmediate(() => {
              user.set({ id: "B" });
              resolve();
            }));
          }
          return refreshing ?? Promise.resolve();
        },
      },
      multiTenant: { init: async () => {}, selection },
    });
    const app = core.geex;
    await app.init();
    assert.equal(app.settings.settings()[0]?.value, user() ? "A/tenant-a" : undefined);
    if (change === "tenant") selection.set({ code: "tenant-b", status: "active" });
    else if (change === "sign-in") user.set({ id: "B" });
    offline = true;
    assert.equal((await app.init(true)).settings, null);
    assert.throws(() => app.settings.settings(), /not initialized/);
    offline = false;
    const before = reads;
    await Promise.all([app.init(), app.init()]);
    assert.equal(reads, before + 1);
    assert.equal(app.settings.settings()[0].value, change === "tenant" ? "A/tenant-b" : "B/tenant-a");
  });
}

test("Settings wait for authentication, ignore stale refreshes and retry after a failed update", async () => {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { from, firstValueFrom } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const Geex = Symbol("Geex");
  const { createSettingsModule } = loadEditor(path.join(libs, "geex-extensions-settings/src/settings.module.ts"), {
    Geex, guardedSignal, signal, firstValueFrom, gql: () => ({}),
  });
  const queue = [];
  const apollo = {
    query() {
      const task = Promise.withResolvers();
      queue.push(task);
      return from(task.promise);
    },
  };
  let user = null;
  const authentication = { init: async () => {}, user: () => user };
  const module = createSettingsModule({ get: token => token === Geex ? { authentication } : apollo });
  await module.init();
  assert.equal(queue.length, 0);
  assert.equal(module.settings().length, 0);
  user = { id: "member" };
  const reply = (index, value) => queue[index].resolve({ data: { activeSettings: [{ name: "key", value }] } });
  const initial = module.init();
  await new Promise(resolve => setImmediate(resolve));
  const fresh = module.init(true);
  await new Promise(resolve => setImmediate(resolve));
  reply(1, "new");
  await fresh;
  reply(0, "stale");
  await initial;
  assert.equal(module.settings()[0].value, "new");
  const failure = module.init(true);
  await new Promise(resolve => setImmediate(resolve));
  queue[2].reject(new Error("offline"));
  await failure;
  assert.equal(module.settings()[0].value, "new");
  const retry = module.init();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(queue.length, 4);
  reply(3, "recovered");
  await retry;
  assert.equal(module.settings()[0].value, "recovered");
  user = null;
  await module.init(true);
  assert.equal(module.settings().length, 0);
  assert.equal(queue.length, 4);
});

function attemptStorage() {
  const items = new Map();
  return {
    key: i => Array.from(items.keys())[i] ?? null, get length() { return items.size; },
    getItem: key => items.get(key) ?? null, setItem: (key, value) => items.set(key, value),
    removeItem: key => items.delete(key),
  };
}

function paymentPage(file, component, identity = { init: async () => {} }, clock = {}) {
  const fixture = editorFixture();
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { FormBuilder } = angular("@angular/forms");
  const rights = new Set(), dialogs = [], calls = [], responses = [], messages = [], balances = [];
  const cleanup = [];
  const dismissed = [];
  const labels = new Proxy({}, { get: (_, key) => key });
  const payments = new Proxy({}, { get: (_, name) => async (request, reference) => {
    const key = name === "syncPaymentRefund" ? "expectedId" : "revision";
    calls.push({ name, request, ...(reference !== undefined && { [key]: reference }) });
    if (name === "loadPayment" && balances.length) return balances.shift();
    const status = name !== "loadPayment" && responses.length ? responses.shift() : "Succeeded";
    if (!status) return;
    if (typeof status === "function") return status(request);
    const payment = { id: "p", status, requestNo: request.requestNo, amount: request.amount, clientSn: "pay", revision: "p1", managedByOrder: false, remainingRefundableAmount: 2 };
    return { ...payment, refundRequestNo: name === "syncPaymentRefund" ? request : request.refundRequestNo, payment };
  } });
  const bindings = {
    ...fixture, geex: { payments, identity, authentication: { user: () => ({ id: identity.id ?? "cashier" }) },
      multiTenant: { selection: () => ({ status: "active", code: identity.tenant ?? "shop" }) } },
    computed: fn => fn, viewChild: { required: () => () => ({}) },
    DestroyRef: { onDestroy: callback => cleanup.push(callback) },
    createExampleEntityPayment: "createExampleEntityPayment", syncExampleEntityPayment: "syncExampleEntityPayment",
    exampleEntityById: "exampleEntityById", exampleEntityCheckout: "exampleEntityCheckout", createExampleEntityRefund: "createExampleEntityRefund",
    exampleEntityRefundQuote: "exampleEntityRefundQuote",
    isRouteActive: router => router.active,
    RoutedListComponent: class extends (component === "PaymentsListPage" ? listBase(fixture) : class {}) {
      router = { active: true };
      AppPermission = fixture.AppPermission;
      sortDirection() { return undefined; }
      loading = fixture.signal(false);
      I18N = { Payments: labels, Examples: { list: labels }, Common: { action: labels }, Geex: labels };
      fb = new FormBuilder();
      msgSrv = {
        create(kind, value) { messages.push([kind, value]); return { messageId: String(messages.length) }; },
        success(value) { return this.create("success", value); },
        info(value) { return this.create("info", value); },
        error(value) { return this.create("error", value); },
        warning(value) { return this.create("warning", value); },
        remove(id) { dismissed.push(id); },
      };
      params = fixture.signal({ refund: false });
      can = permission => rights.has(permission);
      apollo = { query: options => ({ firstValuePromise: async () => {
        if (options.query === "exampleEntityById") {
          assert.equal(options.fetchPolicy, "no-cache");
          assert.equal(options.errorPolicy, "none");
          assert.equal(options.variables.id, "order");
          return { data: { exampleEntityById: { id: "order", revision: "afterFailure", amount: 1,
            lastPaymentClientSn: "p", canCollect: true } } };
        }
        if (options.query === "exampleEntityRefundQuote") {
          assert.equal(options.fetchPolicy, "no-cache");
          assert.equal(options.variables.id, "order");
          return { data: { exampleEntityRefundQuote: { clientSn: "receipt", revision: "p1", remainingRefundableAmount: 120 } } };
        }
        assert.equal(options.query, "exampleEntityCheckout");
        assert.equal(options.fetchPolicy, "no-cache");
        assert.equal(options.errorPolicy, "none");
        assert.equal(options.variables.id, "order");
        return { data: { exampleEntityCheckout: { clientSn: "current", requestNo: "current",
          amount: 3, status: "Paying", codeUrl: "url" } } };
      } }) };
      refresh = async () => {};
      mutation = {
        pending: () => false, confirmAction: (_, submit) => submit(), openForm: options => {
          const submit = options.submit;
          options.submit = () => options.review?.required() ? options.review.refresh() : submit();
          dialogs.push(options);
          return { updateConfig: patch => Object.assign(options, patch), close: () => { options.dismissed = true; },
            afterClose: { subscribe: next => { options.closed = next; } } };
        },
        run: async (name, request, confirmed) => {
          if (typeof name === "function") {
            const value = await name();
            return value && request(value) ? value : undefined;
          }
          calls.push({ name, request });
          const status = responses.length ? responses.shift() : name === "createExampleEntityPayment" ? "Paying" : "Succeeded";
          const result = { [name]: { id: "f", canCollect: status === "Failed" || status === "Closed", orderStatus: "Paid", payment: { clientSn: request.expectedClientSn ?? "p", requestNo: request.request?.requestNo ?? "current", amount: 3, status },
            prepay: { codeUrl: "code" } } };
          return status && confirmed(result) ? result : undefined;
        },
      };
    },
  };
  const globals = { crypto: globalThis.crypto, localStorage: attemptStorage(), setTimeout, clearTimeout, ...clock };
  if (component === "PaymentsListPage") {
    Object.assign(bindings, loadEditor(path.join(path.dirname(file), "payment-attempts.ts"), {}, [], globals));
  }
  const Page = loadEditor(file, bindings, [], globals)[component];
  return { page: new Page(), rights, dialogs, calls, responses, messages, balances, dismissed, destroy: () => cleanup.forEach(fn => fn()) };
}

const paymentsRoot = path.join(templates, "payments");
const paymentsPage = path.join(paymentsRoot, "pages/payments-list.page.ts");

for (const [type, operation] of [["Payment", "loadPayments"], ["PaymentRefund", "loadPaymentRefunds"]]) {
  test(type + " changes refresh the active transactions tab", async () => {
    const { page, responses, calls, destroy } = paymentPage(paymentsPage, "PaymentsListPage");
    page.params.set({ pi: 1, ps: 10, refund: type === "PaymentRefund" });
    page.data.set([{ id: "p", status: "Pending" }]);
    responses.push(() => ({ items: [{ id: "p", status: "Succeeded" }], totalCount: 1 }));
    if (page.changeTypes?.includes(type)) await page.checkDataChange();
    assert.equal(calls.at(-1)?.name, operation);
    assert.equal(page.data()[0].status, "Succeeded");
    destroy();
  });
}

function prepayRow(id, amount) {
  return {
    id, amount, requestNo: id, clientSn: id, codeUrl: id, status: "Paying", channel: "Precreate",
    expireAt: new Date(Date.now() + 120000).toISOString(), managedByOrder: false,
  };
}

test("An earlier code lookup cannot switch or close the new receipt", async () => {
  const { page, rights, dialogs, balances, responses, calls, destroy } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processPayments");
  const old = prepayRow("A", 12);
  let reply;
  balances.push(new Promise(resolve => { reply = resolve; }));
  const earlier = page.openCode(old);
  page.openCreatePayment();
  page.createPaymentForm.setValue({ subject: "B", amount: 89, businessOrderId: "" });
  responses.push(req => ({ payment: { ...prepayRow("B", 89), requestNo: req.requestNo } }));
  await dialogs[0].submit();
  reply(old);
  await earlier;
  try {
    assert.equal(dialogs.length, 1);
    assert.equal(page.checkout().clientSn, "B");
    assert.equal(page.checkout().codeUrl, "B");
    assert.equal(page.checkout().amount, 89);
    assert.deepEqual(calls.map(x => x.name), ["loadPayment", "createPayment"]);
  } finally {
    destroy();
  }
});

for (const outcome of ["success", "missing", "failure"]) {
  test(`Payment code lookup keeps the last selection on a superseded ${outcome}`, async t => {
    const { page, calls, dialogs, balances, destroy, rights, messages } = paymentPage(paymentsPage, "PaymentsListPage");
    t.after(destroy);
    rights.add("Payments_admin_processPayments");
    const show = page.paymentColumns().at(-1).buttons.find(button => button.text === "showCode").click;
    const a = prepayRow("A", 12), b = prepayRow("B", 89);
    const old = Promise.withResolvers(), current = Promise.withResolvers();
    balances.push(old.promise, current.promise);
    const first = show(a);
    const second = show(b);
    if (outcome === "success") {
      current.resolve(b);
      await second;
      old.resolve(a);
    } else if (outcome === "missing") old.resolve(null);
    else old.reject(new Error("A unavailable"));
    await first;
    if (outcome !== "success") {
      assert.equal(dialogs.length, 0);
      const repeated = show({ ...b });
      current.resolve(b);
      await Promise.all([second, repeated]);
    }
    assert.deepEqual(calls.map(call => call.request), ["A", "B"]);
    assert.deepEqual(messages, []);
    assert.equal(dialogs.length, 1);
    assert.deepEqual(page.checkout(), b);
  });
}

test("Payment code lookup rechecks permission and permits retry after a failed read", async t => {
  const { page, calls, dialogs, balances, destroy, rights, messages } = paymentPage(paymentsPage, "PaymentsListPage");
  t.after(destroy);
  const show = page.paymentColumns().at(-1).buttons.find(button => button.text === "showCode").click;
  const row = prepayRow("A", 12);
  await show(row);
  assert.equal(calls.length, 0);
  rights.add("Payments_admin_processPayments");
  const pending = Promise.withResolvers();
  balances.push(pending.promise);
  const first = show(row);
  rights.clear();
  pending.resolve(row);
  await first;
  assert.equal(dialogs.length, 0);
  rights.add("Payments_admin_processPayments");
  balances.push(Promise.reject(new Error("offline")), row);
  await show(row);
  assert.deepEqual(messages, [["error", "editLoadFailed"]]);
  await show(row);
  assert.equal(dialogs.length, 1);
  assert.deepEqual(page.checkout(), row);
});

test("Payments gate both menu and direct access on the query permission", () => {
  const { AppPermission } = editorFixture();
  const aclCanActivate = () => {};
  const guard = "Payments_query_payments";
  const menu = loadEditor(path.join(paymentsRoot, "payments.menu.ts"), { AppPermission }).menuContribution;
  assert.equal(menu.find(item => item.link === "/payments").acl, guard);
  const routes = loadEditor(path.join(paymentsRoot, "pages/payments-pages.routes.ts"), { AppPermission, aclCanActivate }).paymentsPagesRoutes;
  const list = routes.find(entry => entry.path === "");
  assert.ok(list.canActivate.includes(aclCanActivate));
  assert.equal(list.data.guard, guard);
  assert.equal(list.data.guard_url, "/exception/403");
});

test("Payment tabs exchange committed pagination without submitting the review filter draft", async () => {
  const { page } = paymentPage(paymentsPage, "PaymentsListPage");
  const initial = { refund: false, reviewOnly: false, pi: 4, ps: 10, otherPi: 2, otherPs: 20 };
  let applied = initial;
  page.params = () => applied;
  page.paramsForm = { value: { ...initial, reviewOnly: true } };
  page.navigateWithParams = async params => { applied = { ...params }; };
  await page.onTabChange(1);
  assert.deepEqual(applied, { refund: true, reviewOnly: false, pi: 2, ps: 20, otherPi: 4, otherPs: 10 });
  await page.onTabChange(0);
  assert.deepEqual(applied, initial);
});

test("Payments keep order-controlled charges available for sync and review only", async () => {
  const { page, rights, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processPayments");
  const row = { id: "p", clientSn: "pay", revision: "seen", status: "Paying", managedByOrder: true };
  page.data.set([row]);
  const buttons = page.paymentColumns().at(-1).buttons;
  for (const key of ["close", "revoke"]) {
    const button = buttons.find(entry => entry.text === key);
    assert.equal(button.iif(row), false);
    assert.equal(button.iif({ ...row, managedByOrder: false }), true);
    await button.click(row);
  }
  assert.equal(calls.length, 0);
  await buttons.find(entry => entry.text === "sync").click(row);
  assert.equal(calls.pop().name, "syncPayment");
});

test("Payments separate payment processing, refund processing and reconciliation", async () => {
  const { page, rights, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  const payment = "Payments_admin_processPayments", refund = "Payments_admin_processRefunds";
  const review = "Payments_mutation_confirmPaymentReview";
  rights.add("Payments_query_payments");
  const buttons = [...page.paymentColumns().at(-1).buttons, ...page.refundColumns().at(-1).buttons];
  const actions = { sync: ["syncPayment", payment], verify: ["confirmPaymentReview", review],
    close: ["closePayment", payment], revoke: ["revokePayment", payment], syncRefund: ["syncPaymentRefund", refund] };
  for (const [key, [action, permission]] of Object.entries(actions)) {
    const button = buttons.find(entry => entry.text === key);
    const row = { id: "p", clientSn: "pay", revision: "seen", status: key === "verify" ? "ReviewRequired" : "Paying", managedByOrder: false, refundRequestNo: "refund" };
    page.data.set([row]);
    await button.click(row);
    assert.equal(calls.length, 0, key + " without permission");
    assert.equal(button.acl, permission);
    rights.add(permission);
    await button.click(row);
    assert.deepEqual(calls.pop(), { name: action, request: key === "syncRefund" ? "refund" : "pay",
      ...(key === "syncRefund" && { expectedId: "p" }), ...(["close", "revoke", "verify"].includes(key) && { revision: "seen" }) });
    rights.delete(permission);
  }
});

for (const [key, action, title, success] of [
  ["close", "closePayment", "confirmClose", "Closed"],
  ["revoke", "revokePayment", "confirmRevoke", "Revoked"],
  ["verify", "confirmPaymentReview", "confirmReview", "Succeeded"],
]) {
  test(`Payment ${key} checks the confirmed row and never retries an invalidated revision`, async () => {
    const { page, rights, calls, responses, messages } = paymentPage(paymentsPage, "PaymentsListPage");
    const permission = key === "verify" ? "Payments_mutation_confirmPaymentReview" : "Payments_admin_processPayments";
    rights.add(permission);
    const row = { ...prepayRow("pay", 12), id: "p", revision: "" };
    if (key === "verify") Object.assign(row, { status: "ReviewRequired", managedByOrder: true });
    const latest = { ...row, revision: "new" };
    page.data.set([row]);
    const button = page.paymentColumns().at(-1).buttons.find(entry => entry.text === key);
    const names = [];
    let accept = false, reads = 0;
    page.mutation.confirmAction = (title, submit) => { names.push(title); return submit(); };
    page.mutation.confirmRefresh = async () => accept;
    page.loadPage = async () => { reads++; return { items: [latest], totalCount: 1 }; };
    page.mutation.conflicted = true;
    responses.push(undefined);
    await button.click({ ...row });
    await button.click(row);
    assert.equal(reads, 0);
    assert.deepEqual(messages, []);
    accept = true;
    await button.click(row);
    assert.equal(reads, 1);
    assert.equal(page.data()[0].revision, latest.revision);
    const first = { name: action, request: "pay", revision: "" };
    assert.deepEqual(calls, [first]);
    assert.deepEqual(names, [title]);
    page.mutation.conflicted = false;
    responses.push(success);
    await button.click(latest);
    assert.deepEqual(calls, [first, { ...first, revision: "new" }]);
    assert.deepEqual(names, [title, title]);
    assert.deepEqual(messages, [["success", "actionSuccess"]]);
  });
}

test("Payment cancellation cannot follow a replaced list or lost permission during confirmation", async () => {
  const { page, rights, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  const permission = "Payments_admin_processPayments";
  rights.add(permission);
  const row = { ...prepayRow("pay", 12), id: "p", revision: "seen" };
  const close = page.paymentColumns().at(-1).buttons.find(entry => entry.text === "close");
  page.data.set([row]);
  page.mutation.confirmAction = (_, submit) => { page.data.set([{ ...row, revision: "new" }]); return submit(); };
  await close.click(row);
  page.data.set([row]);
  page.mutation.confirmAction = (_, submit) => { rights.clear(); return submit(); };
  await close.click(row);
  assert.deepEqual(calls, []);
});

test("Payment cancellation retires a pending code lookup before confirmation", async t => {
  const { page, rights, balances, dialogs, responses, destroy } = paymentPage(paymentsPage, "PaymentsListPage");
  t.after(destroy);
  rights.add("Payments_admin_processPayments");
  const row = { ...prepayRow("pay", 12), id: "p", revision: "seen" };
  page.data.set([row]);
  const buttons = page.paymentColumns().at(-1).buttons;
  const code = Promise.withResolvers();
  balances.push(code.promise);
  const earlier = buttons.find(entry => entry.text === "showCode").click(row);
  responses.push("Closed");
  await buttons.find(entry => entry.text === "close").click(row);
  code.resolve(row);
  await earlier;
  assert.equal(dialogs.length, 0);
  assert.equal(page.checkout(), null);
});

test("Changing a refund target cannot submit the previous payment's revision", async () => {
  const { page, rights, dialogs, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processRefunds");
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ clientSn: "pay" });
  await page.reviewBalance();
  assert.equal(page.reviewedPayment().revision, "p1");
  dialog.form.patchValue({ clientSn: "different", amount: 1 });
  page.clearBalance();
  assert.equal(page.reviewedPayment(), null);
  assert.equal(dialog.form.value.amount, 0);
  await dialog.submit();
  assert.deepEqual(calls.map(x => x.name), ["loadPayment", "loadPayment"]);
});

test("An accepted refund switches from receipts to refunds only after closing", async () => {
  const { page, rights, dialogs, responses } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processRefunds");
  const pages = [];
  page.params.set({ refund: false, pi: 2, ps: 20, otherPi: 1, otherPs: 10 });
  page.navigateWithParams = async params => pages.push(structuredClone(params));
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ clientSn: "pay", amount: 1 });
  await page.reviewBalance();
  responses.push("Processing");
  assert.equal(await dialog.submit(), true);
  assert.deepEqual(pages, []);
  await dialog.closed();
  assert.deepEqual(pages, [{ refund: true, pi: 1, ps: 10, otherPi: 2, otherPs: 20 }]);
});

test("Refund recovery retains the original intent on a second, ambiguous conflict", async () => {
  const storage = attemptStorage();
  const first = openIndependent(true, storage);
  first.dialog.form.patchValue({ clientSn: "pay", amount: 1 });
  await first.page.reviewBalance();
  const no = first.page.requestNo();
  first.page.mutation.run = async () => undefined;
  await first.dialog.submit();
  const retry = openIndependent(true, storage);
  Object.assign(retry.page.mutation, { conflicted: true, run: async () => undefined });
  assert.equal(await retry.dialog.submit(), false);
  const last = openIndependent(true, storage);
  assert.equal(last.page.requestNo(), no);
  assert.equal(last.page.recovering().amount, 1);
  await last.dialog.watch.check(() => true);
  assert.deepEqual(last.calls, []);
});

test("Payment notifications recheck a new refund quote once and require fresh input", async () => {
  const { page, dialog, balances } = openIndependent(true, attemptStorage());
  const reviewed = { id: "id", clientSn: "pay", managedByOrder: false, revision: "r1", remainingRefundableAmount: 60 };
  const fresh = { ...reviewed, revision: "r2", remainingRefundableAmount: 20 };
  balances.push(reviewed, reviewed, fresh, fresh);
  let prompts = 0;
  page.mutation.confirmRefresh = async () => ++prompts === 2;
  dialog.form.patchValue({ clientSn: "pay", amount: 30 });
  await page.reviewBalance();
  await dialog.watch.check(() => true);
  assert.equal(prompts, 0);
  await dialog.watch.check(() => true);
  await dialog.watch.check(() => true);
  assert.equal(prompts, 1);
  assert.equal(dialog.form.value.amount, 30);
  assert.equal(await dialog.submit(), false);
  assert.equal(page.reviewedPayment().revision, "r2");
  assert.equal(dialog.form.value.amount, 0);
});

test("Refund conflict clears the amount when another cashier exhausted the payment", async () => {
  const { page, rights, dialogs, balances } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processRefunds");
  Object.defineProperty(page.mutation, "unregisteredRequestNo", { get: () => page.requestNo() });
  Object.assign(page.mutation, { conflicted: true, confirmRefresh: async () => true, run: async () => undefined });
  const original = { id: "p", clientSn: "pay", revision: "v1", managedByOrder: false, remainingRefundableAmount: 8 };
  balances.push(original, { ...original, revision: "v2", remainingRefundableAmount: 0 });
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ clientSn: "pay" });
  await page.reviewBalance();
  dialog.form.patchValue({ amount: 2 });
  await dialog.submit();
  assert.deepEqual([page.reviewedPayment().revision, page.reviewedPayment().remainingRefundableAmount, dialog.form.value.amount],
    ["v2", 0, 0]);
});

test("Refund conflict accepts a complete zero balance but retains the draft on incomplete or different data", async () => {
  const { page, rights, dialogs, balances, messages } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processRefunds");
  let writes = 0, prompts = 0;
  Object.defineProperty(page.mutation, "unregisteredRequestNo", { get: () => page.requestNo() });
  Object.assign(page.mutation, { conflicted: true, confirmRefresh: async () => ++prompts > 0, run: async () => { writes++; } });
  const original = { id: "p", clientSn: "pay", revision: "v1", managedByOrder: false, remainingRefundableAmount: 8 };
  balances.push(original, { ...original, remainingRefundableAmount: null }, { ...original, id: "other" },
    { ...original, revision: "v2", remainingRefundableAmount: 0 });
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ clientSn: "pay" });
  await page.reviewBalance();
  dialog.form.patchValue({ amount: 2 });
  for (let attempt = 0; attempt < 2; attempt++) {
    assert.equal(await dialog.submit(), false);
    assert.equal(page.reviewedPayment(), original);
    assert.equal(dialog.form.value.amount, 2);
  }
  assert.equal(await dialog.submit(), false);
  assert.equal(page.reviewedPayment().remainingRefundableAmount, 0);
  assert.equal(page.reviewedPayment().revision, "v2");
  assert.equal(dialog.form.value.amount, 0);
  assert.equal(dialog.form.invalid, true);
  assert.deepEqual(messages.at(-1), ["error", "refundUnavailable"]);
  assert.equal(await dialog.submit(), false);
  assert.equal(writes, 1);
  assert.equal(prompts, 3);
});

test("Refund conflict requires a fresh balance and new input without replaying a charge", async () => {
  const { page, rights, dialogs, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processRefunds");
  let accept = false, writes = 0;
  Object.defineProperty(page.mutation, "unregisteredRequestNo", { get: () => page.requestNo() });
  Object.assign(page.mutation, { conflicted: true, confirmRefresh: async () => accept, run: async () => { writes++; } });
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ clientSn: "pay" });
  await page.reviewBalance();
  assert.equal(calls.shift().name, "loadPayment");
  dialog.form.patchValue({ amount: 1 });
  assert.equal(await dialog.submit(), false);
  assert.equal(dialog.form.value.amount, 1);
  assert.equal(calls.length, 0);
  await dialog.submit();
  assert.equal(writes, 1);
  accept = true;
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(calls, [{ name: "loadPayment", request: "pay" }]);
  assert.equal(writes, 1);
  assert.equal(page.reviewedPayment().remainingRefundableAmount, 2);
  assert.equal(dialog.form.value.amount, 0);
  assert.equal(dialog.form.invalid, true);
});

for (const refund of [false, true]) {
  test((refund ? "Refund" : "Payment") + " retries unknown results with the original number and replaces it only on explicit retry", async () => {
    const { page, rights, dialogs, calls, responses, messages } = paymentPage(paymentsPage, "PaymentsListPage");
    rights.add(refund ? "Payments_admin_processRefunds" : "Payments_admin_processPayments");
    page.params.set({ refund });
    if (refund) page.openCreateRefund();
    else page.openCreatePayment();
    const dialog = dialogs.pop();
    const amount = refund ? 2 : 3;
    dialog.form.patchValue(refund ? { amount, clientSn: "pay" } : { amount, subject: "order" });
    if (refund) {
      await page.reviewBalance();
      assert.deepEqual(calls.shift(), { name: "loadPayment", request: "pay" });
    }
    const key = refund ? "refundRequestNo" : "requestNo";
    responses.push(null, "Failed", "Succeeded");
    assert.equal(await dialog.submit(), false);
    const original = calls[0].request[key];
    assert.ok(original);
    assert.equal(await dialog.submit(), false);
    assert.equal(calls[1].request[key], original);
    assert.equal(page.failedRequestNo(), original);
    assert.equal(dialog.nzOkText, "newAttempt");
    assert.equal(messages.filter(([kind]) => kind === "success").length, 0);
    if (refund) {
      assert.equal(await dialog.submit(), false);
      assert.equal(calls.pop().name, "loadPayment");
    }
    assert.equal(await dialog.submit(), true);
    assert.notEqual(calls[2].request[key], original);
    if (refund) assert.equal(calls[2].request.revision, "p1");
    assert.equal(calls[2].request.amount, amount);
    assert.equal(messages.filter(([kind]) => kind === "success").length, 1);
  });
}

function openIndependent(refund, localStorage, identity = {}, clock = {}) {
  const fixture = paymentPage(paymentsPage, "PaymentsListPage", identity, { localStorage, ...clock });
  const { page, rights, dialogs } = fixture;
  rights.add(refund ? "Payments_admin_processRefunds" : "Payments_admin_processPayments");
  page.params.set({ refund, pi: 1, ps: 10 });
  if (refund) page.openCreateRefund();
  else page.openCreatePayment();
  return { ...fixture, dialog: dialogs.pop() };
}

for (const refund of [false, true]) {
  test("A rejected " + (refund ? "refund" : "payment") + " amount can be corrected without keeping an orphan", async () => {
    const storage = attemptStorage();
    const { page, responses, dialog } = openIndependent(refund, storage);
    const { GeexMutation } = loadEditor(path.join(libs, "geex-angular/src/mutation.ts"), {
      ...editorFixture(), inject: () => ({}),
    });
    page.mutation = new GeexMutation();
    dialog.form.patchValue(refund ? { clientSn: "pay", amount: 1.005 } : { amount: 1.005, subject: "sale" });
    if (refund) await page.reviewBalance();
    const no = page.requestNo();
    responses.push(() => { throw { errors: [{ extensions: { code: "VALIDATION_ERROR", unregisteredRequestNo: no } }] }; });
    assert.equal(await dialog.submit(), false);
    assert.equal(storage.length, 0);
    assert.equal(page.recovering(), null);
    assert.equal(dialog.form.value.amount, 1.005);
    assert.notEqual(page.requestNo(), no);
    assert.equal(openIndependent(refund, storage).page.recovering(), null);
    dialog.form.patchValue({ amount: 1.01 });
    responses.push("Succeeded");
    assert.equal(await dialog.submit(), true);
    assert.equal(storage.length, 0);
  });

  test("Independent " + (refund ? "refund" : "payment") + " keeps a lost reply across screens and user boundaries", async () => {
    const storage = attemptStorage();
    const first = openIndependent(refund, storage);
    first.dialog.form.patchValue(refund ? { clientSn: "pay", amount: 1 } : { amount: 1, businessOrderId: "X", subject: "sale" });
    if (refund) await first.page.reviewBalance();
    first.responses.push(null);
    assert.equal(await first.dialog.submit(), false);
    const original = structuredClone(first.calls.at(-1).request);
    const number = original[refund ? "refundRequestNo" : "requestNo"];
    assert.ok(number);
    assert.equal(storage.length, 1);
    first.destroy();
    for (const other of [{ id: "manager" }, { tenant: "other" }]) {
      const separate = openIndependent(refund, storage, other);
      assert.notEqual(separate.page.requestNo(), number);
      assert.equal(separate.dialog.form.value.amount, 0);
      separate.destroy();
    }
    const restored = openIndependent(refund, storage);
    assert.equal(restored.page.requestNo(), number);
    assert.equal(restored.dialog.nzOkText, "verifyAttempt");
    assert.equal(restored.dialog.form.value.amount, 1);
    assert.equal(restored.dialog.form.value[refund ? "clientSn" : "subject"], refund ? "pay" : "sale");
    restored.dialog.form.patchValue({ amount: 5 });
    restored.responses.push(null, "Succeeded");
    assert.equal(await restored.dialog.submit(), false);
    assert.deepEqual(structuredClone(restored.calls.at(-1).request), original);
    assert.equal(await restored.dialog.submit(), true);
    assert.deepEqual(structuredClone(restored.calls.at(-1).request), original);
    assert.equal(storage.length, 0);
  });

  test("Independent " + (refund ? "refund" : "payment") + " only starts a separate intent on explicit choice", async () => {
    const storage = attemptStorage();
    const first = openIndependent(refund, storage);
    const otherTab = openIndependent(refund, storage);
    for (const fixture of [first, otherTab]) {
      fixture.dialog.form.patchValue(refund ? { clientSn: "pay", amount: 1 } : { subject: "sale", amount: 1 });
      if (refund) await fixture.page.reviewBalance();
      fixture.calls.length = 0;
    }
    first.responses.push(null);
    assert.equal(await first.dialog.submit(), false);
    const original = first.page.requestNo();
    assert.equal(await otherTab.dialog.submit(), false);
    assert.equal(otherTab.calls.length, 0);
    assert.equal(otherTab.page.requestNo(), original);
    otherTab.page.startIndependent();
    assert.notEqual(otherTab.page.requestNo(), original);
    assert.equal(otherTab.dialog.form.value.amount, 0);
    otherTab.dialog.form.patchValue(refund ? { clientSn: "pay", amount: 1 } : { subject: "sale", amount: 1 });
    if (refund) await otherTab.page.reviewBalance();
    assert.equal(await otherTab.dialog.submit(), true);
    assert.equal(storage.length, 1);
    assert.equal(openIndependent(refund, storage).page.requestNo(), original);
  });
}

test("Independent refund leaves over-limit drafts editable without recording a missing receipt", async () => {
  const storage = attemptStorage();
  const { page, dialog, messages, calls, responses } = openIndependent(true, storage);
  const no = page.requestNo();
  dialog.form.patchValue({ clientSn: "pay" });
  await page.reviewBalance();
  dialog.form.patchValue({ amount: 2.01 });
  responses.push(null);
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(calls.map(x => x.name), ["loadPayment"]);
  assert.equal(page.recovering(), null);
  assert.equal(storage.length, 0);
  assert.equal(messages.at(-1)[1], "refundExceedsBalance");
  dialog.form.patchValue({ amount: 2 });
  assert.equal(await dialog.submit(), false);
  assert.equal(calls.at(-1).request.refundRequestNo, no);
  assert.equal(calls.at(-1).request.amount, 2);
  assert.equal(storage.length, 1);
});

test("Independent requests stop on unavailable persistence and identity changes", async () => {
  const storage = attemptStorage();
  const identity = { id: "first" };
  const { page, calls, dialog, messages } = openIndependent(false, storage, identity);
  dialog.form.patchValue({ subject: "sale", amount: 1 });
  identity.id = "other";
  assert.equal(await dialog.submit(), false);
  assert.equal(calls.length, 0);
  identity.id = "first";
  storage.setItem = () => { throw new Error("denied"); };
  assert.equal(await dialog.submit(), false);
  assert.equal(calls.length, 0);
  assert.equal(messages.at(-1)[1], "recoveryUnavailable");
});

for (const synchronized of [false, true]) {
  test("Independent prepay refreshes once after closing checkout " + (synchronized ? "by sync" : "manually"), async () => {
    const { page, responses, dialog } = openIndependent(false, attemptStorage());
    const row = { id: "id", requestNo: page.requestNo(), clientSn: "sn", status: "Paying", amount: 8, managedByOrder: false,
      expireAt: new Date(Date.now() + 60000).toISOString(), channel: "Precreate", codeUrl: "local:qr" };
    let loads = 0;
    page.refresh = async () => { loads++; };
    dialog.form.patchValue({ subject: "sale", amount: 8 });
    responses.push(() => ({ payment: row }), () => ({ ...row, status: "Succeeded" }));
    assert.equal(await dialog.submit(), false);
    assert.equal(loads, 0);
    if (synchronized) assert.equal(await dialog.submit(), true);
    await dialog.closed();
    if (synchronized) await dialog.afterSuccess?.();
    assert.equal(loads, 1);
    assert.equal(page.checkout(), null);
  });
}

test("Independent prepay displays its own code, resumes it by row and removes it at expiry", async () => {
  let now = Date.now(), timer;
  const clock = { Date: class extends Date { static now() { return now; } },
    setTimeout: callback => { timer = callback; return 1; }, clearTimeout: () => { timer = undefined; } };
  const { page, responses, dialog, balances, dialogs } = openIndependent(false, attemptStorage(), {}, clock);
  const row = { id: "id", requestNo: page.requestNo(), clientSn: "sn", status: "Paying", amount: 8, managedByOrder: false,
    expireAt: new Date(now + 30000).toISOString(), channel: "Precreate" };
  dialog.form.patchValue({ subject: "sale", amount: 8 });
  responses.push(() => ({ payment: row, prepay: { codeUrl: "local:qr", outTradeNo: "sn" } }));
  assert.equal(await dialog.submit(), false);
  assert.equal(page.checkout().codeUrl, "local:qr");
  assert.equal(dialogs.length, 0);
  dialog.closed();
  const action = page.paymentColumns().at(-1).buttons.find(button => button.text === "showCode");
  assert.equal(action.iif(row), true);
  assert.equal(action.iif({ ...row, managedByOrder: true }), false);
  assert.equal(action.iif({ ...row, status: "Closed" }), false);
  balances.push({ ...row, codeUrl: "local:qr", id: "other" }, { ...row, status: "Closed", codeUrl: "local:qr" },
    { ...row, codeUrl: "local:qr" });
  for (let i = 0; i < 2; i++) {
    await action.click(row);
    assert.equal(page.checkout(), null);
    assert.equal(dialogs.length, 0);
  }
  await action.click(row);
  assert.equal(page.checkout().codeUrl, "local:qr");
  assert.equal(dialogs.length, 1);
  now += 30000;
  timer();
  assert.equal(page.checkout().codeUrl, null);
  assert.equal(action.iif(row), false);
});

test("Independent prepay stops showing a closed code on sync and never offers a different row", async () => {
  const { page, responses, dialog } = openIndependent(false, attemptStorage());
  const row = { id: "id", requestNo: page.requestNo(), clientSn: "sn", status: "Paying", amount: 8, managedByOrder: false,
    expireAt: new Date(Date.now() + 60000).toISOString(), channel: "Precreate", codeUrl: "local:qr" };
  dialog.form.patchValue({ subject: "sale", amount: 8 });
  responses.push(() => ({ payment: row }), () => ({ ...row, status: "Closed" }));
  assert.equal(await dialog.submit(), false);
  assert.equal(page.checkout().codeUrl, "local:qr");
  await dialog.submit();
  assert.ok(!page.checkout()?.codeUrl);
  dialog.closed();
});

test("Sync reports the actual status and ignores a different row with the same refund number", async () => {
  const { page, rights, messages, responses } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processPayments");
  rights.add("Payments_admin_processRefunds");
  const row = { id: "p", clientSn: "pay", refundRequestNo: "r" };
  responses.push("Succeeded", "Processing", "Failed", "Paying", "ReviewRequired", "Failed", "Succeeded");
  await page.runRefundSync({ ...row, id: "other" });
  assert.deepEqual(messages, []);
  await page.runRefundSync(row);
  await page.runRefundSync(row);
  for (let i = 0; i < 4; i++) await page.syncPayment(row);
  assert.deepEqual(messages, [
    ["info", "refundPending"], ["error", "refundFailed"], ["info", "paymentPending"],
    ["info", "reviewRequired"], ["error", "paymentFailed"], ["success", "paymentSucceeded"],
  ]);
});

test("The next payment action clears only the preceding transaction notice before a failed refund", async () => {
  const { page, rights, dialogs, messages, responses, dismissed } = paymentPage(paymentsPage, "PaymentsListPage");
  rights.add("Payments_admin_processPayments");
  rights.add("Payments_admin_processRefunds");
  const row = { id: "p", clientSn: "pay" };
  responses.push("Paying", "Succeeded", "Failed");
  await page.syncPayment(row);
  await page.syncPayment(row);
  page.msgSrv.info("unrelated");
  page.openCreateRefund();
  const dialog = dialogs.pop();
  dialog.form.patchValue({ amount: 1, clientSn: "pay" });
  await page.reviewBalance();
  assert.equal(await dialog.submit(), false);
  assert.deepEqual(dismissed, ["1", "2"]);
  assert.deepEqual(messages, [["info", "paymentPending"], ["success", "paymentSucceeded"], ["info", "unrelated"]]);
  assert.equal(dialog.nzOkText, "newAttempt");
});

test("Payments recheck the matching permission when submitting a pending form", async () => {
  const { page, rights, dialogs, calls } = paymentPage(paymentsPage, "PaymentsListPage");
  const html = read(path.join(paymentsRoot, "pages/payments-list.page.html"));
  rights.add("Payments_query_payments");
  for (const [open, permission, action] of [
    ["openCreatePayment", "Payments_admin_processPayments", "createPayment"],
    ["openCreateRefund", "Payments_admin_processRefunds", "createPaymentRefund"],
  ]) {
    page.params.set({ refund: open === "openCreateRefund" });
    page[open]();
    assert.equal(dialogs.length, 0);
    const tag = [...html.matchAll(/<button\b[^>]+>/g)].find(([text]) => text.includes(open + "()"));
    assert.ok(tag?.[0].includes('[acl]="AppPermission.' + permission + '"'));
    rights.add(permission);
    page[open]();
    const dialog = dialogs.pop();
    if (open === "openCreatePayment") dialog.form.patchValue({ amount: 1, subject: "sale" });
    else dialog.form.patchValue({ amount: 1, clientSn: "pay" });
    assert.equal(dialog.form.valid, true);
    rights.delete(permission);
    assert.equal(await dialog.submit(), false);
    assert.equal(calls.length, 0);
    rights.add(permission);
    if (open === "openCreateRefund") {
      await page.reviewBalance();
      assert.equal(calls.shift().name, "loadPayment");
    }
    assert.equal(await dialog.submit(), true);
    assert.equal(calls.pop().name, action);
    rights.delete(permission);
  }
});

function checkExamplePayments(app) {
  const file = path.join(app, "modules/examples/pages/list/list.page.ts");
  const item = { id: "order", revision: "original", canCollect: true, paymentStatus: "Unpaid", amount: 1, lastPaymentClientSn: "current" };
  const create = "examples_mutation_createExampleEntityPayment";
  const sync = "examples_mutation_syncExampleEntityPayment";
  const refund = "examples_mutation_createExampleEntityRefund";

  for (const result of ["available", "empty", "offline"]) {
    test("A late " + result + " refund quote leaves a newer collection alone", async () => {
      const { page, rights, dialogs, calls, messages, destroy } = paymentPage(file, "ExampleEntityListPage");
      rights.add(create);
      rights.add(refund);
      let finish;
      page.apollo.query = ({ variables }) => ({ firstValuePromise: () => {
        assert.equal(variables.id, "paid");
        return new Promise((resolve, reject) => {
          finish = () => result === "offline" ? reject(Error("offline")) : resolve({ data: {
            exampleEntityRefundQuote: result === "empty" ? null : { clientSn: "p", revision: "r", remainingRefundableAmount: 120 },
          } });
        });
      } });
      const old = page.openCreateRefund({ id: "paid", name: "A", canRequestRefund: true });
      page.openCreatePayment(item);
      page.createPaymentForm.patchValue({ amount: 72 });
      finish();
      await old;
      assert.equal(dialogs.length, 1);
      assert.equal(dialogs[0].form, page.createPaymentForm);
      assert.equal(page.createPaymentForm.getRawValue().amount, 72);
      assert.deepEqual(messages, []);
      assert.deepEqual(calls, []);
      destroy();
    });
  }

  test("Refund lookups follow the last order and coalesce only its own repeat click", async () => {
    const { page, rights, dialogs, calls, destroy } = paymentPage(file, "ExampleEntityListPage");
    rights.add(refund);
    const pending = [];
    page.apollo.query = ({ variables }) => ({ firstValuePromise: () => new Promise(resolve => {
      pending.push({ id: variables.id, finish: amount => resolve({ data: { exampleEntityRefundQuote: {
        clientSn: variables.id, revision: "r", remainingRefundableAmount: amount,
      } } }) });
    }) });
    const open = id => page.openCreateRefund({ id, name: id, canRequestRefund: true });
    const lookups = [open("A"), open("B"), open("B")];
    assert.deepEqual(pending.map(p => p.id), ["A", "B"]);
    pending[0].finish(120);
    await lookups[0];
    assert.equal(dialogs.length, 0);
    pending[1].finish(36);
    await Promise.all(lookups);
    assert.equal(dialogs.length, 1);
    assert.match(dialogs[0].nzTitle, /B$/);
    assert.equal(page.refundLimit(), 36);
    assert.deepEqual(calls, []);
    destroy();
  });

  test("A stale order lookup cannot displace a newer payment", async () => {
    const { page, rights, dialogs, calls, destroy } = paymentPage(file, "ExampleEntityListPage");
    rights.add(sync);
    rights.add(create);
    let resolve;
    page.apollo.query = () => ({ firstValuePromise: () => new Promise(done => { resolve = done; }) });
    const old = page.viewCheckout({ ...item, id: "older" });
    page.openCreatePayment(item);
    assert.equal(await dialogs[0].submit(), true);
    await dialogs[0].afterSuccess();
    const current = page.checkout();
    assert.ok(current?.codeUrl);
    resolve({ data: { exampleEntityCheckout: { ...current, clientSn: "older", codeUrl: "old" } } });
    await old;
    assert.equal(page.checkout(), current);
    assert.equal(dialogs.length, 2);
    assert.equal(calls.length, 1);
    destroy();
  });

  test("A definite refusal restores create before accepting a different amount", async () => {
    const { page, rights, dialogs, calls, responses } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    page.openCreatePayment(item);
    const dialog = dialogs[0];
    responses.push(null, null, "Paying");
    assert.equal(await dialog.submit(), false);
    assert.equal(dialog.nzOkText, "refreshPaymentStatus");
    dialog.form.patchValue({ amount: 12 });
    page.mutation.unregisteredRequestNo = calls[0].request.request.requestNo;
    assert.equal(await dialog.submit(), false);
    assert.deepEqual(calls[1].request, calls[0].request);
    assert.equal(dialog.nzOkText, "createPayment");
    assert.equal(page.paymentUnconfirmed(), false);
    assert.equal(await dialog.submit(), true);
    assert.equal(calls[2].request.request.amount, 12);
    assert.notEqual(calls[2].request.request.requestNo, calls[0].request.request.requestNo);
  });

  for (const fault of ["payment", "quote", "refund-order"]) {
    test("A failed " + fault + " check pauses a draft until the same conditions are verified", async () => {
      const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
      const payment = fault === "payment";
      rights.add(payment ? create : refund);
      const order = payment ? item : { ...item, lastPaymentClientSn: "receipt", canRequestRefund: true };
      if (payment) page.openCreatePayment(order);
      else await page.openCreateRefund(order);
      const dialog = dialogs[0];
      dialog.form.patchValue({ amount: 8, auditUserId: "reviewer" });
      const draft = dialog.form.getRawValue();
      let offline = true;
      page.mutation.confirmRefresh = () => assert.fail("An offline read does not prove a conflict");
      page.apollo.query = ({ query }) => ({ firstValuePromise: async () => {
        if (offline && (query === "exampleEntityRefundQuote") === (fault === "quote")) throw Error("offline");
        return { data: { exampleEntityById: order, exampleEntityRefundQuote: {
          clientSn: "receipt", revision: "p1", remainingRefundableAmount: 120,
        } } };
      } });
      await dialog.watch.check(() => true);
      assert.equal(dialog.review.required(), true);
      assert.equal(await dialog.submit(), false);
      assert.equal(dialog.review.required(), true);
      offline = false;
      assert.equal(await dialog.submit(), false);
      assert.equal(dialog.review.required(), false);
      assert.deepEqual(dialog.form.getRawValue(), draft);
      assert.equal(calls.length, 0);
    });
  }

  test("A create-only cashier gets the original number and handoff when the code cannot be verified", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    page.openCreatePayment(item);
    assert.ok(await dialogs[0].submit());
    await dialogs[0].afterSuccess();
    const original = page.checkout();
    page.apollo.query = () => assert.fail("No lookup permission");
    await dialogs[1].watch.check(() => true);
    assert.equal(page.checkout().clientSn, original.clientSn);
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(page.checkout().handoff, true);
    assert.equal(dialogs[1].nzOkText, null);
    assert.equal(calls.length, 1);
  });

  test("Template examples use the current order eligibility and let users reconcile pending refunds", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    rights.add(sync);
    const buttons = page.columns().at(-1).buttons;
    const pay = buttons.find(entry => entry.text === "createPayment");
    const waiting = { ...item, canCollect: false };
    assert.equal(pay.iif(waiting), false);
    assert.equal(pay.iif({ ...item, canCollect: true }), true);
    await pay.click(waiting);
    assert.equal(dialogs.length, 0);
    assert.equal(buttons.find(entry => entry.text === "viewCheckout").iif(waiting), true);
    const reconcile = buttons.find(entry => entry.text === "reconcileRefund");
    assert.equal(reconcile.acl, sync);
    assert.equal(reconcile.iif({ ...item, paymentStatus: "RefundPending" }), true);
    assert.equal(reconcile.iif(item), false);
    await reconcile.click({ ...item, paymentStatus: "RefundPending" });
    assert.equal(calls.pop().name, "syncExampleEntityPayment");
  });

  test("Collection watches its own order, keeps a declined draft and stops for a pending payment", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    rights.add("examples_query_exampleEntity");
    page.openCreatePayment(item);
    const form = dialogs.pop();
    form.form.patchValue({ amount: 7 });
    let latest = item, prompts = 0;
    page.mutation.confirmRefresh = async () => ++prompts > 1;
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { exampleEntityById: latest } }) });
    assert.deepEqual([...form.watch.types].sort(), ["ExampleEntity", "Payment"]);
    await form.watch.check(() => true);
    assert.equal(prompts, 0);
    assert.equal(form.form.value.amount, 7);
    latest = { ...item, revision: "new", amount: 12 };
    await form.watch.check(() => false);
    assert.equal(page.paymentStale(), false);
    await form.watch.check(() => true);
    await form.watch.check(() => true);
    assert.equal(prompts, 1);
    assert.equal(form.form.value.amount, 7);
    assert.equal(page.paymentStale(), true);
    assert.equal(await form.submit(), false);
    assert.equal(form.form.value.amount, 12);
    latest = { ...latest, revision: "pending", canCollect: false };
    await form.watch.check(() => true);
    assert.equal(form.dismissed, true);
    assert.equal(calls.length, 0);
  });

  test("A notification during an uncertain collection never rotates its request number or changes its amount", async () => {
    const { page, rights, dialogs, calls, responses } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    page.openCreatePayment(item);
    const form = dialogs.pop();
    form.form.patchValue({ amount: 4 });
    responses.push(null, "Pending");
    assert.equal(await form.submit(), false);
    await form.watch.check(() => true);
    assert.equal(page.paymentUnconfirmed(), true);
    form.form.patchValue({ amount: 9 });
    assert.equal(await form.submit(), true);
    assert.deepEqual(calls[1].request, calls[0].request);
    assert.equal(page.paymentUnconfirmed(), false);
  });

  test("Refund watches the original payment and order and only replaces the draft after review", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(refund);
    rights.add("examples_query_exampleEntity");
    const order = { ...item, paymentStatus: "Paid", canCollect: false, canRequestRefund: true, lastPaymentClientSn: "receipt" };
    await page.openCreateRefund(order);
    const form = dialogs.pop();
    assert.deepEqual([...form.watch.types].sort(), ["ExampleEntity", "Payment"]);
    const draft = { amount: 70, organization: { id: "org", code: "A" }, auditUserId: "reviewer" };
    form.form.patchValue(draft);
    let prompts = 0, latest = order;
    let quote = { clientSn: "receipt", revision: "p1", remainingRefundableAmount: 120 };
    page.mutation.confirmRefresh = async () => ++prompts > 1;
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { exampleEntityById: latest, exampleEntityRefundQuote: quote } }) });
    await form.watch.check(() => true);
    assert.equal(prompts, 0);
    quote = { ...quote, revision: "p2", remainingRefundableAmount: 30 };
    await form.watch.check(() => true);
    await form.watch.check(() => true);
    assert.equal(prompts, 1);
    assert.equal(page.refundStale(), true);
    assert.deepEqual(form.form.getRawValue(), draft);
    assert.equal(await form.submit(), false);
    assert.equal(page.refundLimit(), 30);
    assert.deepEqual(form.form.getRawValue(), { amount: 0, organization: null, auditUserId: "" });
    latest = { ...order, revision: "pending", canRequestRefund: false, paymentStatus: "RefundPending" };
    quote = null;
    await form.watch.check(() => true);
    assert.equal(form.dismissed, true);
    assert.equal(page.refundLimit(), 0);
    assert.equal(calls.length, 0);
  });

  test("Template examples retain a failed payment and retry only when instructed", async () => {
    const { page, rights, dialogs, calls, responses, messages } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    page.openCreatePayment(item);
    const form = dialogs.pop();
    form.form.patchValue({ amount: 3 });
    responses.push(null, "Failed", "Pending");
    assert.equal(await form.submit(), false);
    assert.equal(await form.submit(), false);
    assert.equal(dialogs.length, 0);
    assert.equal(messages.length, 0);
    const original = calls[0].request.request.requestNo;
    assert.equal(calls[1].request.request.requestNo, original);
    assert.equal(page.failedRequestNo(), original);
    assert.equal(form.nzOkText, "newAttempt");
    rights.delete(create);
    assert.equal(await form.submit(), false);
    assert.equal(calls.length, 2);
    assert.equal(page.failedRequestNo(), original);
    rights.add(create);
    assert.equal(await form.submit(), true);
    assert.notEqual(calls[2].request.request.requestNo, original);
    assert.equal(calls[2].request.request.amount, 3);
    assert.equal(calls[2].request.request.revision, "afterFailure");
    assert.equal(page.checkout(), null);
    await form.afterSuccess();
    assert.equal(page.checkout().codeUrl, "code");
  });

  test("Template examples expire checkout without a new query and retain the original number on sync failure", async () => {
    let now = 5000;
    const timers = new Map();
    const { page, rights, dialogs, responses, calls, destroy } = paymentPage(file, "ExampleEntityListPage", undefined, {
      Date: class extends Date { static now() { return now; } },
      setTimeout: (fn, delay) => { timers.set(fn, delay); return fn; },
      clearTimeout: fn => timers.delete(fn),
    });
    rights.add(sync);
    const open = number => page.openCheckout(item, {
      requestNo: number, clientSn: number, status: "Paying", codeUrl: "url-" + number,
      expireAt: new Date(now + 3000).toISOString(),
    });
    open("A");
    assert.equal(page.checkout().codeUrl, "url-A");
    const [early] = timers.keys();
    assert.deepEqual([...timers.values()], [3000]);
    now += 1000;
    open("B");
    const first = dialogs.shift();
    assert.equal(timers.has(early), false);
    now += 2000;
    early();
    first.closed();
    assert.equal(page.checkout().codeUrl, "url-B");
    now += 1000;
    const [deadline] = timers.keys();
    deadline();
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(page.checkout().expired, true);
    assert.equal(calls.length, 0);
    responses.push(undefined);
    const dialog = dialogs.pop();
    assert.equal(await dialog.submit(), false);
    assert.equal(page.checkout().requestNo, "B");
    assert.deepEqual(calls.map(x => x.name), ["syncExampleEntityPayment"]);
    assert.equal(dialog.nzOkText, "refreshPaymentStatus");
    dialog.closed();
    assert.equal(timers.size, 0);
    open("C");
    destroy();
    assert.equal(timers.size, 0);
    assert.equal(page.checkout(), null);
  });

  test("Template examples recheck the deadline on page resume and before following a checkout link", () => {
    let now = 2000;
    const { page, destroy } = paymentPage(file, "ExampleEntityListPage", undefined, {
      Date: class extends Date { static now() { return now; } },
      setTimeout: () => 1, clearTimeout() {},
    });
    const open = () => page.openCheckout(item, { requestNo: "req", clientSn: "p", status: "Pending",
      expireAt: new Date(now + 500).toISOString(), codeUrl: "pay" });
    open();
    now += 600;
    page.recheckCheckout();
    assert.equal(page.checkout().codeUrl, null);
    open();
    let blocked = 0;
    const event = { preventDefault: () => blocked++ };
    const before = page.checkout();
    page.checkPaymentLink(event, before);
    assert.equal(blocked, 0);
    now += 501;
    page.checkPaymentLink(event, before);
    assert.equal(blocked, 1);
    assert.equal(page.checkout().codeUrl, null);
    assert.match(read(file), /document:visibilitychange/);
    assert.match(read(file), /window:pageshow/);
    assert.match(read(file.replace(/\.ts$/, ".html")), /\(click\)="checkPaymentLink\(\$event, payment\)"/);
    destroy();
  });

  test("Template examples keep failed checkout open and never reuse its payment link", async () => {
    const { page, rights, dialogs, calls, responses, messages } = paymentPage(file, "ExampleEntityListPage");
    rights.add(sync);
    rights.add(create);
    await page.viewCheckout(item);
    const checkout = dialogs.pop();
    responses.push("Failed");
    assert.equal(await checkout.submit(), false);
    assert.equal(page.failedRequestNo(), "current");
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(messages.length, 0);
    assert.equal(checkout.nzOkText, "newAttempt");
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { exampleEntityById: {
      ...item, revision: "afterFailure", lastPaymentClientSn: "current", canCollect: true,
    } } }) });
    rights.delete(create);
    assert.equal(await checkout.submit(), false);
    rights.add(create);
    assert.equal(await checkout.submit(), true);
    await checkout.afterSuccess();
    const next = dialogs.pop();
    assert.equal(next.form.getRawValue().amount, 3);
    assert.equal(calls.length, 1);
  });

  test("Template examples separate creating a payment from refreshing checkout", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add("examples_query_exampleEntity");
    rights.add("Payments_admin_processPayments");
    page.openCreatePayment(item);
    assert.equal(dialogs.length, 0);
    rights.delete("Payments_admin_processPayments");
    rights.add(create);
    const button = page.columns().at(-1).buttons.find(entry => entry.text === "createPayment");
    assert.equal(button.acl, create);
    button.click(item);
    const form = dialogs.pop();
    rights.delete(create);
    assert.equal(await form.submit(), false);
    assert.equal(calls.length, 0);
    rights.add(create);
    assert.equal(await form.submit(), true);
    assert.equal(calls.pop().name, "createExampleEntityPayment");
    await form.afterSuccess();
    assert.equal(page.checkout().codeUrl, "code");
    const checkout = dialogs.pop();
    assert.equal(checkout.nzOkText, null);
    assert.equal(await checkout.submit(), false);
    assert.equal(calls.length, 0);
  });

  test("Template examples can sync an existing payment without creating a new one", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add("examples_query_exampleEntity");
    rights.add(sync);
    const button = page.columns().at(-1).buttons.find(entry => entry.acl === sync);
    assert.ok(button);
    assert.ok(button.iif(item));
    assert.ok(!button.iif({ ...item, lastPaymentClientSn: null }));
    await button.click(item);
    assert.equal(page.checkout().clientSn, "current");
    const checkout = dialogs.pop();
    assert.equal(checkout.nzOkText, "refreshPaymentStatus");
    rights.delete(sync);
    assert.equal(await checkout.submit(), false);
    assert.equal(calls.length, 0);
    rights.add(sync);
    assert.equal(await checkout.submit(), true);
    assert.equal(calls.length, 1);
    assert.equal(calls[0].name, "syncExampleEntityPayment");
    assert.equal(calls[0].request.id, item.id);
  });

  test("Template examples reread checkout after creating a new attempt", async () => {
    const { page, rights, dialogs } = paymentPage(file, "ExampleEntityListPage");
    rights.add("examples_query_exampleEntity");
    rights.add(create);
    rights.add(sync);
    let row = item;
    page.refresh = async () => { row = { ...item, lastPaymentClientSn: "p" }; };
    page.openCreatePayment(row);
    assert.equal(await dialogs.pop().submit(), true);
    const reopened = page.columns().at(-1).buttons.find(entry => entry.acl === sync);
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: {
      exampleEntityCheckout: { clientSn: "p", status: "Paying", requestNo: "request", codeUrl: "latest" },
    } }) });
    await reopened.click(row);
    assert.equal(page.checkout().clientSn, "p");
    assert.equal(page.checkout().codeUrl, "latest");
  });

  test("Template examples never show an old URL with a different payment number", async () => {
    const { page, rights } = paymentPage(file, "ExampleEntityListPage");
    rights.add("examples_query_exampleEntity");
    rights.add(create);
    rights.add(sync);
    await page.viewCheckout(item);
    assert.equal(page.checkout().codeUrl, "url");
    page.mutation.run = async () => ({ syncExampleEntityPayment: {
      payment: { clientSn: "new", status: "Pending", requestNo: "other" }, prepay: { codeUrl: null },
    } });
    assert.equal(await page.refreshCheckoutStatus(item.id), false);
    assert.equal(page.checkout().clientSn, "current");
    assert.equal(page.checkout().codeUrl, null);
  });

  test("A checkout notification reads the same receipt without charging or opening another dialog", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(sync);
    await page.viewCheckout(item);
    const [view] = dialogs;
    assert.deepEqual([...view.watch.types].sort(), ["ExampleEntity", "Payment"]);
    const initial = page.checkout();
    assert.equal(initial.codeUrl, "url");
    let reads = 0;
    page.apollo.query = options => ({ firstValuePromise: async () => {
      assert.equal(options.variables.id, "order");
      assert.equal(options.fetchPolicy, "no-cache");
      reads++;
      return { data: { exampleEntityCheckout: { ...initial, status: "Succeeded" } } };
    } });
    await view.watch.check(() => true);
    assert.equal(reads, 1);
    assert.equal(page.checkout().status, "Succeeded");
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(dialogs.length, 1);
    assert.deepEqual(calls, []);
  });

  test("A checkout notification cannot substitute a different receipt or overwrite a later window", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(sync);
    await page.viewCheckout(item);
    const [view] = dialogs;
    const initial = page.checkout();
    const replacement = { ...initial, clientSn: "new", requestNo: "new-no", codeUrl: "new-url" };
    page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { exampleEntityCheckout: replacement } }) });
    await view.watch.check(() => true);
    assert.equal(page.checkout().clientSn, initial.clientSn);
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(view.nzOkText, null);
    assert.equal(await view.submit(), false);
    assert.deepEqual(calls, []);
    let resolve;
    page.apollo.query = () => ({ firstValuePromise: () => new Promise(done => { resolve = done; }) });
    view.closed();
    page.openCheckout(item, initial);
    const waiting = dialogs.at(-1);
    const old = waiting.watch.check(() => true);
    waiting.closed();
    page.openCheckout(item, replacement);
    resolve({ data: { exampleEntityCheckout: { ...initial, status: "Succeeded" } } });
    await old;
    assert.equal(page.checkout().codeUrl, "new-url");
  });

  test("Template examples reopen a declined checkout by order without calling the provider", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    rights.add(sync);
    rights.add(create);
    let reads = 0;
    const query = page.apollo.query;
    page.apollo.query = options => options.query === "exampleEntityById" ? query(options) : ({ firstValuePromise: async () => {
      reads++;
      return { data: { exampleEntityCheckout: { clientSn: "p", requestNo: "failed-no",
        status: "Failed", canCollect: true, amount: 6.25, codeUrl: "expired" } } };
    } });
    await Promise.all([page.viewCheckout(item), page.viewCheckout(item)]);
    assert.equal(reads, 1);
    assert.equal(dialogs.length, 1);
    assert.equal(page.checkout().codeUrl, null);
    assert.equal(page.failedRequestNo(), "failed-no");
    const view = dialogs.pop();
    assert.equal(view.nzOkText, "newAttempt");
    assert.equal(await view.submit(), true);
    await view.afterSuccess();
    assert.equal(dialogs.pop().form.getRawValue().amount, 6.25);
    assert.deepEqual(calls, []);
  });

  test("Closed checkout retries only against the reviewed order and current payment", async () => {
    for (const amount of [1, 2]) {
      const { page, rights, dialogs, calls, messages, responses } = paymentPage(file, "ExampleEntityListPage");
      rights.add(create);
      rights.add(sync);
      page.openCheckout({ ...item, amount }, { clientSn: "p", requestNo: "current", amount: 3, status: "Paying", canCollect: false });
      const dialog = dialogs.pop();
      responses.push("Closed");
      assert.equal(await dialog.submit(), false);
      assert.equal(calls.shift().name, "syncExampleEntityPayment");
      assert.equal(page.checkout().status, "Closed");
      assert.equal(dialog.nzOkText, "newAttempt");
      assert.equal(await dialog.submit(), true);
      await dialog.afterSuccess();
      assert.equal(calls.length, 0);
      if (amount === 2) {
        assert.equal(dialogs.length, 0);
        assert.equal(messages.at(-1)[0], "warning");
        continue;
      }
      const next = dialogs.pop();
      assert.equal(await next.submit(), true);
      assert.equal(calls[0].request.request.revision, "afterFailure");
      assert.equal(calls[0].request.request.amount, 3);
      assert.notEqual(calls[0].request.request.requestNo, "current");
    }
  });

  test("Template order discards only a confirmed unavailable quote and never retries a stale refund", async () => {
    const { page, dialogs, rights, messages } = paymentPage(file, "ExampleEntityListPage");
    rights.add(refund);
    rights.add("examples_query_exampleEntity");
    await page.openCreateRefund({ ...item, paymentStatus: "Paid" });
    const form = dialogs.pop();
    let writes = 0, reads = 0, refreshed = 0, accept = false;
    page.mutation.run = async () => { writes++; };
    page.mutation.conflicted = true;
    page.mutation.confirmRefresh = async () => accept;
    page.apollo.query = () => ({ firstValuePromise: async () => {
      if (++reads === 1) throw Error("offline");
      return { data: { exampleEntityRefundQuote: null } };
    } });
    page.refresh = async () => refreshed++;
    page.createRefundForm.patchValue({ auditUserId: "reviewer", amount: 25 });
    assert.equal(await form.submit(), false);
    assert.equal(await form.submit(), false);
    assert.equal(writes, 1);
    assert.equal(reads, 0);
    accept = true;
    assert.equal(await form.submit(), false);
    assert.equal(page.createRefundForm.value.amount, 25);
    assert.equal(form.nzOkText, "refresh");
    assert.equal(page.refundStale(), true);
    assert.equal(await form.submit(), true);
    assert.equal(reads, 2);
    assert.equal(writes, 1);
    assert.equal(refreshed, 0);
    await form.afterSuccess();
    assert.equal(refreshed, 1);
    assert.equal(messages.some(([type]) => type === "success"), false);
  });

  test("Template order retries an unconfirmed conflict with the exact original request", async () => {
    const { page, dialogs, rights } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    page.openCreatePayment(item, 8);
    const form = dialogs.pop();
    const writes = [];
    page.mutation.run = async (_, { request }) => { writes.push(request); };
    page.mutation.conflicted = true;
    page.mutation.confirmRefresh = async () => assert.fail("no proof that registration failed");
    assert.equal(await form.submit(), false);
    assert.equal(page.paymentUnconfirmed(), true);
    page.createPaymentForm.reset({ amount: 12 });
    page.mutation.unregisteredRequestNo = "another";
    assert.equal(await form.submit(), false);
    assert.equal(writes.length, 2);
    assert.deepEqual(writes[1], writes[0]);
    assert.equal(writes[1].amount, 8);
  });

  test("Template order reviews a deleted target only after matching proof of non-registration", async () => {
    const { page, dialogs, rights } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    rights.add("examples_query_exampleEntity");
    page.openCreatePayment(item, 8);
    const form = dialogs.pop();
    let writes = 0, reads = 0, accept = false;
    page.mutation.run = async (_, { request }) => {
      writes++;
      page.mutation.unregisteredRequestNo = request.requestNo;
    };
    page.mutation.conflicted = true;
    page.mutation.confirmRefresh = async () => accept;
    page.apollo.query = () => ({ firstValuePromise: async () => {
      reads++;
      return { data: { exampleEntityById: null } };
    } });
    assert.equal(await form.submit(), false);
    assert.equal(page.paymentUnconfirmed(), false);
    assert.equal(page.paymentStale(), true);
    assert.equal(reads, 0);
    accept = true;
    assert.equal(await form.submit(), true);
    assert.equal(reads, 1);
    assert.equal(writes, 1);
  });

  test("Detached orders ignore late checkout and refund lookups even after returning", async () => {
    for (const action of ["viewCheckout", "openCreateRefund"]) {
      const { page, dialogs, messages, rights } = paymentPage(file, "ExampleEntityListPage");
      rights.add(sync);
      rights.add(refund);
      const read = Promise.withResolvers();
      page.apollo.query = () => ({ firstValuePromise: () => read.promise });
      const pending = page[action]({ ...item, canRequestRefund: true });
      page.router.lastSuccessfulNavigation = { id: 2 };
      read.resolve({ data: { exampleEntityRefundQuote: { clientSn: "p", revision: "p1", remainingRefundableAmount: 12 } } });
      await pending;
      assert.deepEqual(messages, []);
      assert.deepEqual(dialogs, []);
    }
  });

  test("Template order uses the displayed version for collection and checks again after a conflict", async () => {
    const { page, dialogs, rights } = paymentPage(file, "ExampleEntityListPage");
    rights.add(create);
    rights.add("examples_query_exampleEntity");
    page.openCreatePayment(item);
    const form = dialogs.pop();
    const writes = [];
    let accept = false;
    page.mutation.run = async (_, { request }) => {
      writes.push(request);
      page.mutation.unregisteredRequestNo = request.requestNo;
    };
    page.mutation.conflicted = true;
    page.mutation.confirmRefresh = async () => accept;
    page.apollo.query = () => ({ firstValuePromise: async () => ({
      data: { exampleEntityById: { ...item, revision: "corrected", amount: 12 } },
    }) });
    assert.equal(await form.submit(), false);
    assert.equal(writes[0].revision, "original");
    assert.equal(await form.submit(), false);
    accept = true;
    assert.equal(await form.submit(), false);
    assert.equal(writes.length, 1);
    assert.equal(page.createPaymentForm.value.amount, 12);
    assert.equal(await form.submit(), false);
    assert.equal(writes[1].revision, "corrected");
    assert.notEqual(writes[1].requestNo, writes[0].requestNo);
  });

  test("Template refund requires a new organization choice only after a confirmed refresh succeeds", async () => {
    let confirm = false, offline = true;
    const identity = { init: async force => {
      assert.equal(force, true);
      if (offline) throw Error("offline");
    } };
    const { page, dialogs, rights } = paymentPage(file, "ExampleEntityListPage", identity);
    rights.add("examples_query_exampleEntity");
    rights.add(refund);
    await page.openCreateRefund({ ...item, paymentStatus: "Paid" });
    const form = dialogs.pop();
    const quote = page.apollo.query;
    page.apollo.query = options => options.query !== "exampleEntityById" ? quote(options) : ({
      firstValuePromise: async () => ({ data: { exampleEntityById: {
        ...item, revision: "next", lastPaymentClientSn: "receipt", canRequestRefund: true, canCollect: false,
      } } }),
    });
    page.mutation.run = async () => undefined;
    page.mutation.conflicted = true;
    page.mutation.confirmRefresh = async () => confirm;
    const value = { organization: { id: "org1", code: "HQ" }, auditUserId: "reviewer", amount: 70 };
    page.createRefundForm.patchValue(value);
    await form.submit();
    assert.deepEqual(page.createRefundForm.getRawValue(), value);
    confirm = true;
    await form.submit();
    assert.deepEqual(page.createRefundForm.getRawValue(), value);
    offline = false;
    await form.submit();
    assert.deepEqual(page.createRefundForm.getRawValue(), { organization: null, auditUserId: "", amount: 0 });
  });

  test("Template examples only submit a refund with the example refund permission", async () => {
    const { page, rights, dialogs, calls } = paymentPage(file, "ExampleEntityListPage");
    const order = { ...item, paymentStatus: "Paid" };
    rights.add("examples_query_exampleEntity");
    rights.add("Payments_admin_processRefunds");
    page.openCreateRefund(order);
    assert.equal(dialogs.length, 0);
    rights.delete("Payments_admin_processRefunds");
    rights.add(refund);
    const button = page.columns().at(-1).buttons.find(entry => entry.text === "createRefund");
    assert.equal(button.acl, refund);
    assert.equal(button.iif({ ...order, canRequestRefund: false }), false);
    assert.equal(button.iif({ ...order, canRequestRefund: true }), true);
    const edit = page.columns().at(-1).buttons.find(entry => entry.text === "edit");
    assert.equal(edit.iif({ ...order, canEdit: false, submittable: true }), false);
    assert.equal(edit.iif({ ...order, canEdit: true, submittable: false }), true);
    await button.click({ ...order, amount: 100 });
    const form = dialogs.pop();
    assert.equal(page.createRefundForm.getRawValue().amount, 120);
    page.createRefundForm.patchValue({ organization: { id: "o1", code: "HQ" }, auditUserId: "reviewer", amount: 121 });
    assert.equal(await form.submit(), false);
    page.createRefundForm.patchValue({ amount: 120 });
    rights.delete(refund);
    assert.equal(await form.submit(), false);
    assert.equal(calls.length, 0);
    rights.add(refund);
    assert.equal(await form.submit(), true);
    assert.equal(calls[0].name, "createExampleEntityRefund");
    assert.equal(calls[0].request.request.clientSn, "receipt");
    assert.equal(calls[0].request.request.orderRevision, "original");
    assert.equal(calls[0].request.request.revision, "p1");
    assert.equal(calls[0].request.request.amount, 120);
    assert.equal(calls[0].request.request.nodes[0].auditUserId, "reviewer");
    assert.deepEqual(calls[0].request.request.organization, { id: "o1", code: "HQ" });
    assert.equal(calls[0].request.request.orgCode, undefined);
    assert.equal(calls[0].request.request.nodes[0].name, "refundNode");
    page.apollo.query = () => ({ firstValuePromise: async () => ({
      data: { exampleEntityRefundQuote: { clientSn: "receipt", revision: "p1", remainingRefundableAmount: 80 } },
    }) });
    await button.click({ ...order, amount: 100 });
    assert.equal(page.createRefundForm.getRawValue().amount, 80);
    const remove = page.columns().at(-1).buttons.find(entry => entry.text === "delete");
    assert.equal(remove.iif({ ...order, canDelete: false }), false);
    assert.equal(remove.iif({ ...item, canDelete: true }), true);
  });
}

function orgFixture() {
  const angular = createRequire(path.join(libs, "geex-angular/package.json"));
  const { signal } = angular("@angular/core");
  const { of, firstValueFrom } = angular("rxjs");
  const { guardedSignal } = loadEditor(path.join(libs, "geex-angular/src/guarded-signal.ts"), {});
  const bindings = {
    signal, firstValueFrom, guardedSignal, InjectionToken: class {}, GEEX_SUPER_ADMIN_USER_ID: "admin",
    deepCopy: items => structuredClone(items), gql: strings => strings[0], Apollo: "apollo",
  };
  const api = path.join(libs, "geex-extensions-identity/src");
  const matchFile = path.join(api, "org-hierarchy.ts");
  Object.assign(bindings, loadEditor(matchFile, {}));
  const { createDefaultGeexOrgOwnershipFilter } = loadEditor(path.join(api, "tokens/org-tree.tokens.ts"), bindings);
  const { createIdentityModule } = loadEditor(path.join(api, "identity.module.ts"), bindings);
  const rows = [
    { id: "t", code: "A", tenantCode: "t" }, { id: "ab", code: "AB", tenantCode: "t" },
    { id: "t1", code: "A.1", tenantCode: "t" }, { id: "t2", code: "A.10", tenantCode: "t" },
    { id: "t3", code: "A.1.C", tenantCode: "t" }, { id: "other", code: "A", tenantCode: "u" },
    { id: "case", code: "A", tenantCode: "T" }, { id: "host", code: "A", tenantCode: "" },
    { id: "host1", code: "A.1", tenantCode: null }, { id: "host2", code: "A.2" },
  ];
  return {
    ids: items => Array.from(items, item => item.id),
    rows,
    ancestors: createDefaultGeexOrgOwnershipFilter(),
    async descendants(user) {
      const apollo = { query: () => of({ data: { orgsCache: rows, usersCache: [] } }), client: { writeQuery() {} } };
      const module = createIdentityModule({ get: () => apollo }, () => ({
        multiTenant: { init: async () => {} }, authentication: { init: async () => {}, user: () => user },
      }));
      await module.init();
      return module.userOwnedOrgs();
    },
  };
}

test("visible organization parents follow the closest dotted path within one tenant regardless of order", () => {
  const { withOrgParents } = loadEditor(path.join(libs, "geex-extensions-identity/src/org-hierarchy.ts"), {});
  const rows = [
    { code: "HQ.A.B.C", tenantCode: "t" }, { code: "HQ.A.B", tenantCode: "t" },
    { code: "HQ.A", tenantCode: "T" }, { code: "HQ", tenantCode: "t" },
    { code: "HQ2.A", tenantCode: "t" }, { code: "HQ.A.B.C" }, { code: "HQ", tenantCode: null },
  ];
  const hierarchy = withOrgParents(rows);
  assert.deepEqual(Array.from(hierarchy, row => row.org), rows);
  assert.deepEqual(Array.from(hierarchy, row => row.parent), [
    rows[1], rows[3], undefined, undefined, undefined, rows[6], undefined,
  ]);
});

test("Organization membership exposes only the same tenant and exact or dotted descendants", async () => {
  const { rows, ids, descendants } = orgFixture();
  for (const [membership, expected] of [
    [{ code: "A", tenantCode: "t" }, ["t", "t1", "t2", "t3"]],
    [{ code: "A.1", tenantCode: "t" }, ["t1", "t3"]],
    [{ code: "A", tenantCode: null }, ["host", "host1", "host2"]],
    [{ code: "A" }, ["host", "host1", "host2"]],
  ]) assert.deepEqual(ids(await descendants({ id: "member", orgs: [membership] })), expected);
  assert.deepEqual(ids(await descendants({ id: "root", orgs: [] })), []);
  assert.deepEqual(ids(await descendants({ id: "root", orgs: [rows[2]] })), ["t1", "t3"]);
});

test("Organization selectors show exact ancestors within a tenant without prefix collisions", () => {
  const { rows, ids, ancestors } = orgFixture();
  for (const [membership, expected] of [
    [{ code: "A.10", tenantCode: "t" }, ["t", "t2"]],
    [{ code: "AB", tenantCode: "t" }, ["ab"]],
    [{ code: "A.1", tenantCode: "" }, ["host", "host1"]],
    [{ code: "A.2" }, ["host", "host2"]],
  ]) assert.deepEqual(ids(ancestors(rows, { id: "member", orgs: [membership] })), expected);
  assert.deepEqual(ids(ancestors(rows, null)), []);
  assert.deepEqual(ids(ancestors(rows, { id: "root", orgs: [] })), []);
  assert.deepEqual(ids(ancestors(rows, { id: "root", orgs: [rows[2]] })), ["t", "t1"]);
});

test("Organization memberships and cached options select the tenant discriminator", () => {
  const current = documents.find(operation => operation.name === "currentUser");
  const cache = documents.find(operation => operation.name === "orgsCache");
  function tenantSelected(operation, field) {
    const definition = operation.document.definitions[0];
    function find(selection) {
      if (selection.kind === Kind.FIELD && selection.name.value === field) return selection.selectionSet.selections.some(node =>
        node.kind === Kind.INLINE_FRAGMENT && node.typeCondition.name.value === "Org"
          && node.selectionSet.selections.some(child => child.name?.value === "tenantCode"));
      return selection.selectionSet?.selections.some(find);
    }
    return find(definition);
  }
  assert.equal(tenantSelected(current, "orgs"), true);
  assert.equal(tenantSelected(cache, "orgsCache"), true);
});

test("receipt conflict is shared between inbox views and only reload retries the read", async () => {
  const failure = Promise.withResolvers();
  const { module, queue, reply, requests } = unreadFixture(failure);
  const first = module.loadUnreadMessages();
  reply(0, ["m"]);
  const [row] = await first;
  let accept = false, cleared = 0;
  const action = {
    pending: () => false, conflicted: false,
    run: async send => {
      try { return await send(); }
      catch { action.conflicted = true; return undefined; }
    },
    confirmRefresh: async () => accept,
  };
  const submit = () => module.acknowledge(action, [row.receipt], "me", () => cleared++);
  const stale = submit();
  failure.reject(new Error("SelectionChanged"));
  assert.equal(await stale, false);
  assert.equal(await submit(), false);
  accept = true;
  const retry = submit();
  await new Promise(resolve => setImmediate(resolve));
  queue[1].reject(new Error("offline"));
  await retry;
  assert.equal(cleared, 0);
  const current = submit();
  await new Promise(resolve => setImmediate(resolve));
  reply(2, ["m"]);
  await current;
  assert.equal(requests.length, 1);
  assert.equal(cleared, 1);
  assert.equal(module.unreadMessages()[0].receipt.generation, "2");
});

test("Unread messages allow the surviving receipt after a rejected mixed selection", async () => {
  const { module, queue, reply, requests } = unreadFixture();
  const initial = module.loadUnreadMessages();
  reply(0, ["a", "b"]);
  const rows = await initial;
  let attempts = 0, accept = false, cleared = 0;
  const mutation = {
    pending: () => false, conflicted: true,
    run: send => ++attempts === 1 ? undefined : send(),
    confirmRefresh: async () => accept,
  };
  const submit = list => module.acknowledge(mutation, list.map(m => m.receipt), "me", () => cleared++);
  assert.equal(await submit(rows), false);
  assert.equal(await submit([...rows].reverse()), false);
  assert.equal(attempts, 1);
  accept = true;
  const review = submit(rows);
  await new Promise(resolve => setImmediate(resolve));
  queue[1].resolve({ data: { unreadMessages: { items: [rows[1]], totalCount: 1 } } });
  await review;
  assert.equal(cleared, 1);
  assert.equal(await submit(module.unreadMessages()), true);
  assert.deepEqual(structuredClone(requests), [{ userId: "me", receipts: [{ id: "row-b", generation: "0" }] }]);
});

test("approval list and inbox select the reviewed flow revision", () => {
  const { definitions } = parse(read(path.join(templates, "approval-flows/graphql/operations.gql")));
  const brief = definitions.find(fragment => fragment.name?.value === "ApprovalFlowBrief");
  assert.ok(brief.selectionSet.selections.some(field => field.name.value === "revision"));
});

test("Approval tag changes keep the original selection until a single review", async () => {
  const { ApprovalTagsPage } = loadEditor(path.join(templates, "approval-flows/pages/tags/tags.page.ts"), editorFixture());
  const page = new ApprovalTagsPage();
  let revision = "v1", prompts = 0;
  page.changeBusy = () => false;
  page.apollo = { query: () => ({ firstValuePromise: async () => ({
    data: { settings: { items: [{ value: [revision], writeTarget: { revision } }] } },
  }) }) };
  await page.onRouted();
  revision = "v2";
  await page.checkDataChange(() => true);
  assert.deepEqual([...page.form.controls.tags.value], ["v2"]);
  changeField(page.form.controls.tags, ["draft"]);
  page.mutation = { confirmRefresh: async () => { prompts++; return false; } };
  revision = "v3";
  await page.checkDataChange(() => true);
  await page.checkDataChange(() => true);
  assert.equal(prompts, 1);
  assert.deepEqual([...page.form.controls.tags.value], ["draft"]);
  assert.equal(await page.save(), false);
});

test("Approval detail notifications replace transferred authority without writing a viewed marker", async () => {
  const { page, flow, calls } = await approvalDetail();
  flow.revision = "v2";
  flow.nodes[0].canOperate = false;
  flow.activeNode = { ...flow.nodes[1], nodeStatus: { isViewed: false } };
  await page.checkFlow(() => true);
  await page.checkFlow(() => true);
  assert.equal(page.flow().revision, "v2");
  assert.equal(page.flow().nodes[0].canOperate, false);
  assert.deepEqual(calls, []);
  page.openAction("consult", page.flow().nodes[1]);
  page.actionMessage = "draft";
  let listener;
  page.changes = { watch(_, target) { listener = target; } };
  page.load = async () => {};
  page.ngOnInit();
  const modal = {};
  page.actionDialog = { getModalRef: () => modal };
  assert.equal(listener.modal, modal);
  flow.revision = "v3";
  let prompts = 0;
  page.mutation.confirmRefresh = async () => { prompts++; return false; };
  await listener.check(() => true);
  await listener.check(() => true);
  assert.equal(prompts, 1);
  assert.equal(page.actionMessage, "draft");
  assert.equal(page.canSubmit(), false);
  assert.deepEqual(calls, []);
});

function approvalStartFixture(entry) {
  const binding = editorFixture();
  const paging = loadEditor(path.join(libs, "geex-angular/src/delon/base/list-page.ts"), binding);
  const state = {
    tenant: "office", actor: "creator", tags: Promise.withResolvers(), receipt: Promise.withResolvers(),
    requests: [], created: [], errors: [], lists: 0, details: [],
    templates: ["a", "b"].map(id => ({
      id, name: id === "a" ? "Travel" : "Expense", revision: "v1", formFields: [],
      nodes: [{ id: "review", name: "Review", formFields: [], auditUserId: "auditor" }],
    })),
  };
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"), {
    ...binding, ...paging, ...approvalOperations, Injectable: () => type => type, cleanValues: values => values,
    geex: { multiTenant: { current: () => ({ code: state.tenant }) }, authentication: { user: () => ({ id: state.actor }) } },
  });
  let pending = false;
  const page = Object.assign(new StartApprovalFlowComponent(), {
    context: { templateId: entry, onCreated: id => state.created.push(id) },
    cdr: { markForCheck() {} }, lifetime: { destroyed: false },
    I18N: { ApprovalFlows: { loadFailed: "unavailable", start: { missing: "missing" } } },
    message: { error: reason => state.errors.push(reason) },
    changes: { watch: (_, observer) => { state.notify = () => observer.check(() => true); } },
    apollo: { query: ({ query, variables }) => ({ firstValuePromise: async () => {
      if (query === approvalOperations.approvalFlowTags) {
        await state.tags.promise;
        return { data: { approvalFlowTags: ["Sales"] } };
      }
      if (query === approvalOperations.approvalFlowTemplateById) {
        state.details.push(variables.id);
        const detail = state.readEntry ? await state.readEntry() : state.templates.find(row => row.id === variables.id);
        return { data: { approvalFlowTemplateById: detail ?? null } };
      }
      assert.equal(query, approvalOperations.approvalFlowTemplates);
      state.lists++;
      const rows = state.templates.filter(row => !variables.request.name || row.name === variables.request.name);
      return { data: { approvalFlowTemplate: {
        items: rows.slice(variables.skip, variables.skip + variables.take), totalCount: rows.length,
      } } };
    } }) },
    mutation: {
      pending: () => pending,
      run: async (operation, { request }, accepted, context) => {
        assert.equal(operation, approvalOperations.createApprovalFlow);
        assert.equal(context.geexReconciledCreate, true);
        state.requests.push(request.templateId);
        pending = true;
        const id = await state.receipt.promise;
        pending = false;
        const data = { createApprovalFlow: { id, name: request.name } };
        assert.ok(accepted(data));
        return data;
      },
    },
  });
  state.page = page;
  return state;
}

test("Approval start freezes dynamic inputs without remounting the uploaded attachment", () => {
  const { ApprovalDynamicFormComponent } = loadEditor(path.join(templates,
    "approval-flows/components/dynamic-form/dynamic-form.component.ts"), {
    ...editorFixture(), ApprovalFormFieldType: { File: "File" },
    Input: () => () => {}, Output: () => () => {}, ViewChildren: () => () => {},
    EventEmitter: class { emit() { assert.fail("Changing access should not edit the draft"); } },
  });
  const page = Object.assign(new ApprovalDynamicFormComponent(), {
    creating: true, flow: true, editable: true, fields: [{ key: "record", type: "File" }],
    values: [{ key: "record", values: ["blob"] }],
  });
  page.ngOnChanges({ fields: {}, values: {}, editable: {} });
  const control = page.form.controls.record;
  for (const editable of [false, true]) {
    page.editable = editable;
    page.ngOnChanges({ editable: {} });
    assert.equal(page.form.controls.record.enabled, editable);
    assert.ok(page.form.controls.record === control);
    assert.deepEqual(structuredClone(page.readValues()), [{ key: "record", values: ["blob"] }]);
  }
  page.ngOnDestroy();
});

test("Approval start keeps ordinary receipt checks for unversioned associations", async () => {
  const linked = { entityType: "Lifecycle", entityId: "order" };
  for (const [association, ordinary] of [
    [linked, true],
    [{ ...linked, entityRevision: "v1" }, false],
    [{ ...linked, entityRevision: "" }, false],
    [{}, false],
  ]) {
    const state = approvalStartFixture("a");
    const { page } = state;
    Object.assign(page.context, association);
    state.tags.resolve();
    await page.ngOnInit();
    await page.next();
    page.dynamicForm = { filesReady: () => true, validate: () => true, readValues: () => [] };
    page.mutation.run = async (operation, { request }, accepted, context) => {
      assert.equal(operation, approvalOperations.createApprovalFlow);
      assert.equal(!!request.requestNo, !association.entityId);
      assert.equal(request.associatedEntityRevision, association.entityRevision);
      assert.equal(mutationContext.ordinaryCreate(operation, context), ordinary);
      return { createApprovalFlow: { id: "saved", name: request.name } };
    };
    await page.submit();
    assert.deepEqual(state.created, ["saved"]);
  }
});

test("Approval start retries with one request number per wizard and ignores an account change", async () => {
  const open = async () => {
    const state = approvalStartFixture("a");
    state.tags.resolve();
    const { page } = state;
    await page.ngOnInit();
    await page.next();
    page.dynamicForm = { filesReady: () => true, validate: () => true, readValues: () => [] };
    page.form.controls.name.setValue("Expense");
    const attempts = [];
    page.mutation.run = async (_, { request }) => {
      attempts.push(request);
      if (attempts.length === 2) return { createApprovalFlow: { id: "saved", name: request.name } };
    };
    await page.submit();
    assert.equal(page.step, 1);
    assert.match(attempts[0].requestNo, /^[0-9a-f-]{36}$/i);
    return { state, page, attempts };
  };
  const first = await open();
  const original = structuredClone(first.attempts[0]);
  first.page.form.controls.name.setValue("Edited");
  first.page.draft.auditors[0] = "replacement";
  await first.page.submit();
  assert.deepEqual(structuredClone(first.attempts[1]), original);
  await first.page.submit();
  assert.deepEqual(first.attempts.map(x => x.requestNo), [first.attempts[0].requestNo, first.attempts[0].requestNo]);
  assert.deepEqual(first.state.created, ["saved"]);
  const next = await open();
  assert.notEqual(next.attempts[0].requestNo, first.attempts[0].requestNo);
  next.state.actor = "other";
  await next.page.submit();
  assert.equal(next.attempts.length, 1);
  assert.deepEqual(next.state.created, []);
});

test("Approval start protects the original receipt through a template change and unlocks only a confirmed rejection", async () => {
  const state = approvalStartFixture("a");
  state.tags.resolve();
  const { page } = state;
  await page.ngOnInit();
  await page.next();
  const attempts = [];
  page.dynamicForm = { filesReady: () => true, validate: () => true, readValues: () => [] };
  page.form.controls.name.setValue("First");
  page.mutation.run = async (_, { request }) => {
    attempts.push(structuredClone(request));
    page.mutation.unregisteredRequestNo = attempts.length === 2 ? request.requestNo : "unrelated";
  };
  await page.submit();
  state.templates = [];
  await state.notify();
  page.back();
  assert.equal(page.step, 1);
  page.form.controls.name.setValue("");
  await page.submit();
  assert.deepEqual(attempts[1], attempts[0]);
  page.form.controls.name.setValue("Corrected");
  await page.submit();
  assert.equal(attempts[2].name, "Corrected");
  assert.equal(attempts[2].requestNo, attempts[0].requestNo);
});

for (const scenario of ["during creation", "after changing the entry template", "after changing tenant", "after closing"]) {
  test("Approval start handles delayed tags " + scenario, async () => {
    const state = approvalStartFixture(scenario === "after changing the entry template" ? "a" : undefined);
    const { page } = state;
    const init = page.ngOnInit();
    page.search = "Expense";
    await page.loadTemplates(true);
    page.selectedId = "b";
    await page.next();
    assert.equal(page.step, 1);
    page.form.controls.name.setValue("Payment for hotel");
    page.dynamicForm = { filesReady: () => true, validate: () => true, readValues: () => [] };
    if (scenario === "after changing the entry template") {
      state.tags.resolve();
      await init;
      assert.equal(page.selectedId, "b");
    }
    const saving = page.submit();
    assert.equal(page.saving(), true);
    if (scenario === "after changing tenant") state.tenant = "branch";
    if (scenario === "after closing") page.lifetime.destroyed = true;
    state.tags.resolve();
    await init;
    state.receipt.resolve("original");
    await saving;
    if (scenario === "after changing tenant" || scenario === "after closing") {
      assert.equal(page.step, 1);
      assert.equal(page.createdId, undefined);
      assert.deepEqual(state.created, []);
      assert.equal(page.tags.length, 0);
    } else {
      assert.equal(page.step, 2);
      assert.equal(page.createdId, "original");
      assert.deepEqual(state.created, ["original"]);
      await page.submit();
    }
    assert.deepEqual(state.requests, ["b"]);
  });
}

test("Approval start can choose templates even when the tag service fails", async () => {
  const state = approvalStartFixture("a");
  const init = state.page.ngOnInit();
  state.tags.reject(Error("offline"));
  await init;
  assert.equal(state.page.selectedId, "a");
  assert.equal(state.page.templates.length, 2);
  assert.deepEqual(state.errors, ["unavailable"]);
});

async function offPageApproval() {
  const state = approvalStartFixture("a");
  state.templates.push(...Array.from({ length: 9 }, (_, i) => ({ ...state.templates[1], id: "other" + i, name: "Other" + i })));
  state.templates.push(state.templates.shift());
  state.tags.resolve();
  await state.page.ngOnInit();
  assert.equal(state.page.selectedId, "a");
  assert.equal(state.page.templates[0].id, "a");
  return state;
}

test("Approval start rechecks the entry outside page one until it disappears", async () => {
  const state = await offPageApproval();
  const { page } = state;
  state.templates[10] = { ...state.templates[10], revision: "v2" };
  await state.notify();
  assert.equal(page.selectedId, "a");
  assert.equal(page.templates[0].revision, "v2");
  assert.equal(page.templates.length, 11);
  assert.equal(page.total, 11);
  state.templates.pop();
  await state.notify();
  assert.equal(page.selectedId, undefined);
  assert.equal(page.templates.length, 10);
  await page.next();
  assert.equal(page.step, 0);
  assert.deepEqual(state.details, ["a", "a", "a"]);
});

test("Approval start drops a deleted entry when Next is the first action to confirm deletion", async () => {
  const state = await offPageApproval();
  state.templates.pop();
  await state.page.next();
  assert.equal(state.page.step, 0);
  assert.equal(state.page.selectedId, undefined);
  assert.equal(state.page.templates.some(row => row.id === "a"), false);
  assert.deepEqual(state.errors, ["missing"]);
  assert.deepEqual(state.requests, []);
});

test("Approval start keeps visible alternatives when only the initial entry read fails", async () => {
  const state = approvalStartFixture("a");
  state.templates.shift();
  state.readEntry = () => { throw Error("offline"); };
  state.tags.resolve();
  await state.page.ngOnInit();
  assert.equal(state.page.choicesUnavailable, true);
  assert.equal(state.page.selectedId, undefined);
  assert.equal(state.page.templates[0]?.id, "b");
  state.page.selectedId = "b";
  await state.page.refreshTemplates();
  assert.equal(state.page.choicesUnavailable, false);
  assert.equal(state.page.selectedId, "b");
  assert.deepEqual(state.details, ["a"]);
});

test("Approval start never restores an entry over a new choice, filter or page", async () => {
  for (const action of ["choose", "search", "page"]) {
    const state = await offPageApproval();
    const { page } = state;
    if (action === "choose") page.selectedId = "b";
    if (action === "search") {
      page.search = "Expense";
      await page.loadTemplates(true);
    }
    if (action === "page") {
      page.page = 2;
      await page.loadTemplates();
      page.page = 1;
      await page.loadTemplates();
    }
    await state.notify();
    assert.equal(page.selectedId, action === "choose" ? "b" : undefined);
    assert.equal(page.templates.some(row => row.id === "a"), false);
    assert.deepEqual(state.details, ["a"]);
  }
});

test("Approval start retries an offline entry check without treating it as deletion", async () => {
  const state = await offPageApproval();
  state.readEntry = () => { throw Error("offline"); };
  await state.notify();
  assert.equal(state.page.selectedId, "a");
  assert.equal(state.page.choicesUnavailable, true);
  assert.equal(state.page.templates[0].id, "a");
  state.readEntry = undefined;
  await state.page.refreshTemplates();
  assert.equal(state.page.choicesUnavailable, false);
  assert.equal(state.page.selectedId, "a");
  assert.deepEqual(state.details, ["a", "a", "a"]);
});

test("Approval start ignores delayed entry details after another selection or search", async () => {
  for (const search of [false, true]) {
    const state = await offPageApproval();
    const response = Promise.withResolvers();
    state.readEntry = () => response.promise;
    const check = state.notify();
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(state.details, ["a", "a"]);
    if (search) {
      state.page.search = "Expense";
      await state.page.loadTemplates(true);
    }
    state.page.selectedId = "b";
    response.resolve(state.templates[10]);
    await check;
    assert.equal(state.page.selectedId, "b");
    assert.equal(state.page.templates.length, search ? 1 : 10);
    assert.equal(state.page.loading, false);
  }
});

test("Approval start refreshes and pages by applied criteria until the operator searches", async () => {
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"),
    { ...editorFixture(), Injectable: () => type => type, requireListPage: value => value });
  const calls = [];
  const page = Object.assign(new StartApprovalFlowComponent(), {
    apollo: { query: ({ variables: { request, skip } }) => ({ firstValuePromise: async () => {
      calls.push([request.name, request.tag, skip]);
      const items = [{ id: request.name + skip }];
      return { data: { approvalFlowTemplate: { items, totalCount: 11 } } };
    } }) },
    cdr: { markForCheck() {} },
  });
  page.search = "Travel";
  page.tag = "HR";
  await page.loadTemplates(true);
  page.selectedId = "Travel0";
  page.search = "Expense";
  await page.checkTemplate(() => true);
  assert.equal(page.selectedId, "Travel0");
  assert.equal(page.search, "Expense");
  page.page = 2;
  await page.loadTemplates();
  assert.equal(page.templates[0].id, "Travel10");
  page.selectedId = "Travel10";
  await page.loadTemplates(true);
  assert.equal(page.selectedId, undefined);
  assert.equal(page.page, 1);
  assert.deepEqual(calls, [["Travel", "HR", 0], ["Travel", "HR", 0], ["Travel", "HR", 10], ["Expense", "HR", 0]]);
});

test("Approval start keeps same-version drafts through offline navigation and clears hidden choices", async () => {
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"),
    { ...editorFixture(), Injectable: () => type => type, requireListPage: value => value });
  const a = { id: "a", name: "First", revision: "v1", formFields: [], nodes: [{ id: "n", name: "Review", formFields: [] }] };
  const b = { ...a, id: "b", name: "Second" };
  let items = [a], offline = false;
  const ids = [];
  const page = Object.assign(new StartApprovalFlowComponent(), {
    apollo: { query: ({ variables }) => ({ firstValuePromise: async () => {
      if (offline) throw Error("offline");
      if (variables.id) ids.push(variables.id);
      return { data: { approvalFlowTemplateById: items.find(row => row.id === variables.id),
        approvalFlowTemplate: { items, totalCount: items.length } } };
    } }) },
    cdr: { markForCheck() {} }, selectedId: "a",
    mutation: { pending: () => false, confirmRefresh: () => assert.fail("Same version") },
  });
  await page.loadTemplates();
  await page.next();
  page.dynamicForm = { filesReady: () => true, readValues: () => [] };
  page.form.controls.name.setValue("draft");
  offline = true;
  await page.checkTemplate(() => true);
  offline = false;
  page.back();
  await page.loadTemplates();
  page.selectedId = "a";
  await page.next();
  assert.equal(page.form.value.name, "draft");
  page.back();
  items = [b];
  await page.loadTemplates(true);
  assert.equal(page.selectedId, undefined);
  await page.next();
  assert.deepEqual(ids, ["a", "a"]);
  page.selectedId = "b";
  await page.next();
  assert.equal(page.selected.id, "b");
  page.back();
  items = [];
  await page.loadTemplates(true);
  assert.equal(page.selectedId, undefined);
});

test("Approval start distinguishes an unavailable template from deletion and protects the draft", async () => {
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"),
    { ...editorFixture(), Injectable: () => type => type });
  let available = true, removed = false, reads = 0, writes = 0;
  const page = Object.assign(new StartApprovalFlowComponent(), {
    apollo: { query: () => ({ firstValuePromise: async () => {
      reads++;
      if (!available) throw Error("offline");
      return { data: { approvalFlowTemplateById: removed ? null : {
        id: "a", name: "First", revision: "v1", formFields: [], nodes: [{ id: "n", name: "Review", formFields: [] }],
      } } };
    } }) },
    cdr: { markForCheck() {} }, selectedId: "a",
    mutation: { pending: () => false, run: async () => { writes++; } },
  });
  await page.next();
  page.dynamicForm = { filesReady: () => true, readValues: () => [] };
  page.form.controls.name.setValue("draft");
  available = false;
  await page.checkTemplate(() => true);
  assert.equal(page.templateIssue, "unavailable");
  await page.submit();
  available = true;
  await page.refreshDraft();
  assert.equal(page.templateIssue, undefined);
  assert.equal(page.form.value.name, "draft");
  removed = true;
  await page.checkTemplate(() => true);
  await page.checkTemplate(() => true);
  await page.submit();
  assert.equal(page.templateIssue, "missing");
  assert.equal(reads, 4);
  assert.equal(writes, 0);
  assert.equal(page.form.value.name, "draft");
});

test("Approval start template notification retains the draft until confirmed and suppresses duplicates", async () => {
  const { StartApprovalFlowComponent } = loadEditor(path.join(templates, "approval-flows/components/start-flow/start-flow.component.ts"),
    { ...editorFixture(), Injectable: () => type => type });
  let version = "v1", prompts = 0;
  const page = Object.assign(new StartApprovalFlowComponent(), {
    apollo: { query: () => ({ firstValuePromise: async () => ({ data: { approvalFlowTemplateById: {
      id: "a", name: version, revision: version, formFields: [], nodes: [{ id: "n", name: "Review", formFields: [] }],
    } } }) }) },
    cdr: { markForCheck() {} }, selectedId: "a",
    mutation: { pending: () => false, confirmRefresh: async () => ++prompts > 1 },
  });
  await page.next();
  page.dynamicForm = { filesReady: () => true, readValues: () => [] };
  page.form.controls.name.setValue("draft");
  version = "v2";
  await page.checkTemplate(() => true);
  await page.checkTemplate(() => true);
  assert.equal(prompts, 1);
  assert.equal(page.form.value.name, "draft");
  assert.equal(page.selected.revision, "v1");
  await page.refreshDraft();
  assert.equal(page.selected.revision, "v2");
  assert.equal(page.form.value.name, "v2");
});
