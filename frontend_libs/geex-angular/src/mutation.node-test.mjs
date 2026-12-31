import assert from "node:assert/strict";
import fs from "node:fs";
import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { computed, signal, ViewEncapsulation } from "@angular/core";
import { ServerError } from "@apollo/client";
import { parse } from "graphql";
import { escape, isEqual } from "lodash-es";
import { firstValueFrom, of, Subject, throwError } from "rxjs";

await import("@angular/compiler");
const { FormGroup } = await import("@angular/forms");
const createContext = await import("./http/create-result.ts");
const drafts = await import("./mutation-draft.ts");
const { HttpErrorResponse } = await import("@angular/common/http");
const editDocument = parse("mutation Edit { save }");
const deleteDocument = parse("mutation Remove($ids: [String!]!) { deleted: deleteItems(ids: $ids) }");
const createDocument = parse("mutation New($request: CreateItemRequest!) { create: createItem(request: $request) { id } }");

function loadPage(file, bindings) {
  const source = fs.readFileSync(new URL(file, import.meta.url), "utf8");
  const exports = {};
  const stubs = {
    ...drafts, ...changes, Component: () => type => type, inject: token => token ?? {},
    signal, computed, viewChild: () => () => undefined, ...bindings,
  };
  vm.runInNewContext(ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, experimentalDecorators: true },
  }).outputText, { exports, require: () => stubs });
  return exports;
}

function routedEditor(mutation, layout) {
  const { RoutedEditComponent } = loadPage("./delon/base/routed-edit.component.base.ts", {
    RoutedComponent: class { mutation = mutation; }, GeexEditConflict: class {}, injectGeexCanLeave() {},
    viewChild: () => signal(layout), effect: run => run(() => {}),
  });
  return new RoutedEditComponent();
}

const pack = fs.readFileSync(new URL("./i18n/geex-i18n-packs.ts", import.meta.url), "utf8");
const dict = {};
vm.runInNewContext(ts.transpileModule(pack, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText, { exports: dict });

const forms = {};
const modalSource = fs.readFileSync(new URL("./delon/base/form-modal.ts", import.meta.url), "utf8");
vm.runInNewContext(ts.transpileModule(modalSource, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText,
  { exports: forms, require: () => ({ escape: s => s, firstValueFrom, NzModalState: { OPEN: 0 } }) });

const changes = {};
const changesSource = fs.readFileSync(new URL("./extensions/form-changes.ts", import.meta.url), "utf8");
vm.runInNewContext(ts.transpileModule(changesSource, { compilerOptions: { module: ts.ModuleKind.CommonJS } }).outputText,
  { exports: changes, require: () => ({ isEqual }) });

const { EditPageLayoutComponent } = loadPage("./delon/layout/edit-page-layout.component.ts", {
  GeexPageLayout: class {}, ViewEncapsulation, afterRenderEffect() {},
  input: Object.assign(signal, { required: () => signal(undefined) }), output: () => ({ emit() {} }),
});

const source = fs.readFileSync(new URL("./mutation.ts", import.meta.url), "utf8");
const javascript = ts.transpileModule(source, {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
}).outputText;

const coordinator = {};
const changeSource = fs.readFileSync(new URL("./data-changes.ts", import.meta.url), "utf8");
vm.runInNewContext(ts.transpileModule(changeSource, {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, experimentalDecorators: true },
}).outputText, { exports: coordinator, require: () => ({ Subject, inject: token => token, Injectable: () => type => type }) });

function setup(shared = new coordinator.GeexDataChanges()) {
  const calls = [];
  const messages = [];
  const apollo = {
    mutate(options) {
      calls.push(options);
      return this.result;
    },
  };
  const modal = {
    element: { inert: false },
    getElement() { return this.element; },
    getState() { return this.state ?? 0; },
    create(options) {
      this.afterClose = new Subject();
      this.options = options;
      return this;
    },
    updateConfig(options) { this.options = { ...this.options, ...options }; },
    confirm(options) {
      this.options = options;
      this.afterClose = new Subject();
      return this;
    },
    async close(ok) {
      this.afterClose.next(ok ? await this.options.nzOnOk() : undefined);
      this.afterClose.complete();
    },
  };
  class NavigationStart {}
  const router = { events: new Subject() };
  const lifetime = { onDestroy(close) { this.dispose = close; return () => { this.dispose = undefined; }; } };
  const modules = {
    "./change-review.component": { ChangeReviewComponent: class {} },
    "./delon/base/form-modal": forms,
    "./extensions/form-changes": changes,
    "./delon/tokens": { GEEX_I18N: dict.geexI18nPacks["zh-cn"] },
    "./data-changes": coordinator,
    "./http/create-result": createContext,
    "./mutation-draft": drafts,
    "@angular/router": { Router: router, NavigationStart },
    "@angular/core": { inject: service => service, signal, DestroyRef: lifetime,
      Injector: { get: token => token === coordinator.GeexDataChanges ? shared : token } },
    "@apollo/client": { ServerError },
    "apollo-angular": { Apollo: apollo },
    "ng-zorro-antd/message": { NzMessageService: { warning: s => messages.push(s), error: s => messages.push(s) } },
    "ng-zorro-antd/modal": { NzModalService: modal, NzModalState: { OPEN: 0 } },
    "lodash-es": { escape, isEqual },
    rxjs: { firstValueFrom },
  };
  const exports = {};
  vm.runInNewContext(javascript, { exports, require: name => modules[name] });
  return { action: new exports.GeexMutation(), changedFields: exports.changedFields, calls, messages, apollo, modal,
    shared, lifetime, navigate: () => router.events.next(new NavigationStart()) };
}

describe("enterprise form submissions", () => {
  it("reports a single business NotFound without treating a missing endpoint or a mixed failure as a conflict", async () => {
    const { action } = setup();
    const missing = { extensions: { code: "NotFound" } };
    const errors = [missing];
    const http = status => new ServerError("Response", { response: new Response(null, { status }), bodyText: JSON.stringify({ errors }) });
    for (const failure of [{ errors }, { status: 404, error: { errors } }, http(400), http(404)]) {
      await action.run(async () => { throw failure; }, Boolean);
      assert.equal(action.notFound, true);
      assert.equal(action.conflicted, false);
    }
    for (const failure of [{ status: 404 }, { errors: [missing, {}] }, http(500)]) {
      await action.run(async () => { throw failure; }, Boolean);
      assert.equal(action.notFound, false);
    }
    await action.run(async () => true, Boolean);
    assert.equal(action.notFound, false);
  });

  it("accepts only the explicit unregistered request number and resets it on the next action", async () => {
    const { action } = setup();
    const rejected = { extensions: { code: "VALIDATION_ERROR", unregisteredRequestNo: "one" } };
    const errors = [rejected];
    const http = status => new ServerError("Response", { response: new Response(null, { status }), bodyText: JSON.stringify({ errors }) });
    for (const failure of [{ errors }, { status: 400, error: { errors } }, http(400)]) {
      await action.run(async () => { throw failure; }, Boolean);
      assert.equal(action.unregisteredRequestNo, "one");
      assert.equal(action.conflicted, false);
      await action.run(async () => true, Boolean);
      assert.equal(action.unregisteredRequestNo, undefined);
    }
    for (const failure of [http(503), { errors: [rejected, {}] }, { errors: [{ extensions: { code: "VALIDATION_ERROR" } }] }]) {
      await action.run(async () => { throw failure; }, Boolean);
      assert.equal(action.unregisteredRequestNo, undefined);
    }
  });

  it("retains the original number unless a single conflict explicitly confirms no registration", async () => {
    const { action } = setup();
    const refused = { extensions: { code: "Conflict", unregisteredRequestNo: "refund" } };
    for (const [status, errors, expected] of [[409, [refused], "refund"], [409, [refused, {}]], [409, []], [503, [refused]]]) {
      const failure = new ServerError("Conflict", { response: new Response(null, { status }), bodyText: JSON.stringify({ errors }) });
      await action.run(async () => { throw failure; }, Boolean);
      assert.equal(action.unregisteredRequestNo, expected);
      assert.equal(action.conflicted, status === 409);
    }
  });

  it("reads business details from an Apollo HTTP 409 without guessing from unstructured transport errors", async () => {
    const { action, apollo } = setup();
    const fail = async (status, bodyText) => {
      apollo.result = throwError(() => new ServerError("Transport failure", { response: new Response(null, { status }), bodyText }));
      await action.run(editDocument, {}, Boolean);
      return action.conflict;
    };
    const body = JSON.stringify({ errors: [{ message: "Taken", extensions: { code: "Conflict", reason: "DuplicateValue", field: "username" } }] });
    const details = await fail(409, body);
    assert.equal(details?.reason, "DuplicateValue");
    assert.equal(details?.field, "username");
    assert.equal(details?.message, "Taken");
    const stale = await fail(409, JSON.stringify({ errors: [{ extensions: { code: "Conflict", reason: "SelectionChanged" } }] }));
    assert.equal(stale?.reason, "SelectionChanged");
    for (const text of ["", "DuplicateValue", "null", "{}", '{"errors":"wrong"}', '{"errors":[{"message":"Taken"}]}']) {
      const generic = await fail(409, text);
      assert.ok(generic);
      assert.equal(generic.reason, undefined);
      assert.equal(generic.field, undefined);
    }
    assert.equal(await fail(503, body), undefined);
  });

  it("keeps structured conflict details across GraphQL and HTTP and clears them for the next attempt", async () => {
    const { action } = setup();
    const errors = [{ message: "Duplicate", extensions: { code: "Conflict", reason: "DuplicateValue", field: "phoneNumber" } }];
    for (const failure of [{ errors }, { status: 409, error: { errors } }]) {
      await action.run(async () => { throw failure; }, () => true);
      assert.equal(action.conflict.reason, "DuplicateValue");
      assert.equal(action.conflict.field, "phoneNumber");
      assert.equal(action.conflict.message, "Duplicate");
      await action.run(async () => true, Boolean);
      assert.equal(action.conflict, undefined);
    }
    await action.run(async () => { throw { status: 409, message: "Duplicate" }; }, Boolean);
    assert.equal(action.conflicted, true);
    assert.equal(action.conflict.reason, undefined);
  });

  it("distinguishes conflicts from unknown outcomes and requires explicit refresh", async () => {
    const { action, apollo, modal, calls } = setup();
    for (const failure of [{ status: 409 }, { statusCode: 409 }, { errors: [{ extensions: { code: "Conflict" } }] }]) {
      apollo.result = of({ error: failure, data: { save: true } });
      assert.equal(await action.run(editDocument, {}, data => data.save), undefined);
      assert.equal(action.conflicted, true);
      const cancel = action.confirmRefresh();
      assert.equal(modal.options.nzTitle, "数据已发生变化");
      assert.equal(modal.options.nzAutofocus, "cancel");
      await modal.close(false);
      assert.equal(await cancel, false);
      const refresh = action.confirmRefresh();
      await modal.close(true);
      assert.equal(await refresh, true);
    }
    assert.equal(calls.length, 3);
    await action.run(async () => { throw { status: 409 }; }, () => true);
    assert.equal(action.conflicted, true);
    await action.run(async () => { throw new Error("409 Conflict"); }, () => true);
    assert.equal(action.conflicted, false);
  });

  it("compares only editable fields and preserves explicit values", () => {
    const { changedFields } = setup();
    const original = { claims: ["hidden"], roles: ["a"], orgs: ["b"], avatar: "a", text: "hi", enabled: true, amount: 5 };
    const current = { roles: [], orgs: ["b"], avatar: null, text: "", enabled: false, amount: 0, absent: undefined };
    const patch = changedFields(original, current);
    assert.deepEqual({ ...patch }, { roles: [], avatar: null, text: "", enabled: false, amount: 0 });
    assert.deepEqual(original.claims, ["hidden"]);
  });

  it("rejects missing, partial, failed and transport results and permits retry", async () => {
    const { action, apollo } = setup();
    for (const result of [of({}), of({ data: { save: true }, error: new Error("rollback") }),
      of({ data: { save: false } }), throwError(() => new Error("offline"))]) {
      apollo.result = result;
      assert.equal(await action.run(editDocument, {}, data => data.save === true), undefined);
      assert.equal(action.pending(), false);
    }
    apollo.result = of({ data: { enabled: false } });
    assert.equal((await action.run(editDocument, {}, data => data.enabled === false)).enabled, false);
  });

  it("recognizes the create field under an alias and gives a verification path without list access", async () => {
    const document = parse("mutation Save($request: CreateItemRequest!) { saved: createItem(request: $request) { id } }");
    for (const language of ["zh-cn", "en-us"]) {
      const { action, apollo, calls, messages, modal } = setup();
      const labels = dict.geexI18nPacks[language].Geex;
      action.I18N = { Geex: labels };
      apollo.result = throwError(() => new Error("lost reply"));
      const save = name => action.run(document, { request: { name } }, data => !!data.saved?.id);
      assert.equal(await save("first"), undefined);
      assert.equal(messages[0], labels.mutation.checkCreate);
      assert.match(messages[0], language === "zh-cn" ? /权限/ : /permission|access/i);
      assert.equal(calls[0].context.httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), true);
      const check = save("edited");
      assert.equal(calls.length, 1);
      assert.equal(modal.options.nzTitle, language === "zh-cn" ? "新增结果未确认" : "Creation is unconfirmed");
      assert.match(modal.options.nzContent, language === "zh-cn" ? /权限/ : /permission|access/i);
      await modal.close(true);
      assert.equal(await check, undefined);
      assert.equal(calls.length, 1);
      apollo.result = of({ data: { saved: { id: "ok" } } });
      assert.equal((await save("edited")).saved.id, "ok");
      assert.equal(calls.length, 2);
    }
  });

  it("keeps edits and numbered creation attempts on their existing retry path", async () => {
    for (const [field, variables] of [
      ["createItem: editItem", { request: { id: "old" } }],
      ["createApprovalFlow", { request: { requestNo: "approval-1" } }],
      ["createApprovalFlow", { request: { associatedEntityId: "entity", associatedEntityRevision: "" } }],
      ["createPaymentRefund", { request: { refundRequestNo: "refund-1" } }],
    ]) {
      const { action, apollo, calls, messages } = setup();
      const document = parse("mutation createItem($request: Input!) { " + field + "(request: $request) { id } }");
      const context = field.includes("editItem") ? undefined : createContext.RECONCILED_CREATE;
      const send = () => action.run(document, variables, () => true, context);
      apollo.result = throwError(() => new Error("lost reply"));
      assert.equal(await send(), undefined);
      assert.equal(messages.length, 0);
      apollo.result = of({ data: { ok: true } });
      assert.equal((await send()).ok, true);
      assert.equal(calls.length, 2);
      assert.equal(calls[1].variables, variables);
      assert.equal(calls[1].context, context);
    }
  });

  it("keeps writes targeting an existing order outside ordinary creates", async () => {
    const { action, apollo, calls, messages } = setup();
    const order = parse("mutation Refund($id: ID!, $request: Refund!) { createExampleEntityRefund(id: $id, request: $request) { id } }");
    apollo.result = throwError(() => new Error("offline"));
    await action.run(order, { id: "order", request: { orderRevision: "r1" } }, Boolean);
    assert.equal(messages.length, 0);
    assert.equal(calls.length, 1);
  });

  it("checks the receipt for an ordinary create regardless of business field names", async () => {
    const item = parse("mutation Save($input: Input!) { saved: createItem(request: $input) { id } }");
    for (const input of [{ requestNo: "PO-123" }, { refundRequestNo: "R" },
      { associatedEntityId: "order", associatedEntityRevision: "" }, { nested: { requestNo: "unrelated" } }]) {
      const { action, apollo, calls, messages } = setup();
      apollo.result = throwError(() => new Error("offline"));
      await action.run(item, { input }, Boolean);
      assert.equal(messages[0], dict.geexI18nPacks["zh-cn"].Geex.mutation.checkCreate);
      assert.equal(calls[0].context.httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), true);
    }
  });

  it("checks a lost receipt before preparing permissions again, even for a page-owned form", async () => {
    for (const owned of [false, true]) {
      const { action, modal, apollo, calls } = setup();
      const layout = new EditPageLayoutComponent();
      const page = routedEditor(action, layout);
      const form = new FormGroup({});
      form.markAsDirty();
      if (!owned) page.entityForm = form;
      page.beforeOnRouted();
      layout.form.set(form);
      let previews = 0, saved = 0;
      layout.saved.emit = () => saved++;
      layout.saveAction.set(async () => {
        previews++;
        return !!await action.run(createDocument, { request: {} }, data => !!data.create?.id);
      });
      apollo.result = throwError(() => new Error("lost"));
      const first = layout.submit();
      assert.equal(previews, 1);
      await first;
      assert.equal(calls.length, 1);
      for (const ok of [false, true]) {
        const checking = layout.submit();
        assert.equal(previews, 1);
        assert.equal(action.pending(), true);
        assert.equal(layout.saving(), true);
        await layout.submit();
        await modal.close(ok);
        await checking;
        assert.equal(calls.length, 1);
        assert.equal(saved, 0);
        assert.equal(form.dirty, true);
      }
      apollo.result = of({ data: { create: { id: "second" } } });
      await layout.submit();
      assert.equal(previews, 2);
      assert.equal(calls.length, 2);
      assert.equal(saved, 1);
      assert.equal(form.pristine, true);
    }
  });

  it("checks an uncertain SDK create before re-entering the form dialog submit callback", async () => {
    const { action, modal } = setup();
    const review = { ...modal, element: { inert: false } };
    modal.confirm = options => review.confirm(options);
    let preparations = 0, writes = 0, saved = 0;
    action.openForm({ form: new FormGroup({}), submit: async () => {
      preparations++;
      return !!await action.run(async context => {
        context.forCreate();
        return ++writes === 1 ? null : { id: "second" };
      }, item => !!item.id);
    }, afterSuccess: () => saved++ });
    const save = modal.options.nzOnOk;
    const first = save();
    assert.equal(preparations, 1);
    assert.equal(await first, false);
    for (const ok of [false, true]) {
      const checking = save();
      assert.equal(preparations, 1);
      assert.equal(action.pending(), true);
      assert.equal(modal.element.inert, true);
      assert.equal(await save(), false);
      await review.close(ok);
      assert.equal(await checking, false);
      assert.equal(modal.element.inert, false);
      assert.equal(writes, 1);
      assert.equal(saved, 0);
    }
    assert.equal(await save(), true);
    assert.equal(preparations, 2);
    assert.equal(writes, 2);
    modal.afterClose.complete();
    await Promise.resolve();
    assert.equal(saved, 1);
  });

  it("isolates late failures across route reuse, replacement forms and destruction", async () => {
    for (const change of ["route", "form", "destroy"]) {
      const { action, apollo, calls, lifetime, messages } = setup();
      const page = routedEditor(action);
      page.entityForm = {};
      const response = new Subject();
      apollo.result = response;
      const save = () => action.run(createDocument, { request: {} }, data => !!data.create?.id);
      const previous = save();
      if (change === "route") page.beforeOnRouted();
      else if (change === "form") page.entityForm = {};
      else lifetime.destroyed = true;
      response.error(new Error("offline"));
      assert.equal(await previous, undefined);
      assert.deepEqual(messages, []);
      assert.equal(action.pending(), false);
      apollo.result = of({ data: { create: { id: "new" } } });
      if (change === "destroy") assert.equal(await save(), undefined);
      else assert.equal((await save()).create.id, "new");
      assert.equal(calls.length, change === "destroy" ? 1 : 2);
    }
  });

  it("scopes an SDK receipt to one opening of a reused form and leaves other callbacks alone", async () => {
    const { action, modal, messages } = setup();
    const form = { valid: true };
    let calls = 0;
    const open = () => {
      action.openForm({ form, submit: async () => !!await action.run(async context => {
        context.forCreate();
        return ++calls === 1 ? null : { id: "second" };
      }, message => !!message.id) });
      return modal.options.nzOnOk();
    };
    assert.equal(await open(), false);
    assert.equal(messages.length, 1);
    modal.afterClose.complete();
    assert.equal(await open(), true);
    assert.equal(calls, 2);
    modal.afterClose.complete();
    await action.run(async () => { throw new Error("offline"); }, Boolean);
    assert.equal(messages.length, 1);
    assert.equal(await action.run(async () => "payment", Boolean), "payment");
  });

  it("ignores a previous dialog's late creation and keeps the replacement locked during its own submit", async () => {
    const { action, modal, apollo, messages, calls } = setup();
    const document = parse("mutation Save { createItem { id } }");
    const form = { valid: true };
    const open = () => {
      modal.element = { inert: false };
      action.openForm({ form, submit: async () => !!await action.run(document, {}, data => !!data.createItem?.id) });
      return { save: modal.options.nzOnOk, closed: modal.afterClose };
    };
    const previous = open();
    const response = new Subject();
    apollo.result = response;
    const first = previous.save();
    previous.closed.next();
    previous.closed.complete();
    const next = open();
    const active = new Subject();
    apollo.result = active;
    const second = next.save();
    assert.equal(calls.length, 2);
    assert.equal(calls[0].context.httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), false);
    assert.equal(calls[1].context.httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), true);
    response.next({ data: { createItem: { id: "previous" } } });
    assert.equal(await first, false);
    assert.equal(action.pending(), true);
    assert.deepEqual(messages, []);
    active.next({ data: { createItem: { id: "active" } } });
    assert.equal(await second, true);
    assert.equal(action.pending(), false);
  });

  it("requires a separate explicit submission after checking a lost creation receipt", async () => {
    const { action, modal, apollo, messages, calls } = setup();
    const form = { name: "first" };
    const save = () => action.run(createDocument, { request: { name: form.name } }, data => !!data.create?.id);
    const result = new Subject();
    apollo.result = result;
    const first = save();
    assert.equal(await save(), undefined);
    result.error(new Error("offline"));
    assert.equal(await first, undefined);
    assert.equal(messages[0], dict.geexI18nPacks["zh-cn"].Geex.mutation.checkCreate);
    assert.equal(calls[0].context.httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), true);

    form.name = "edited";
    apollo.result = of({ data: { create: { id: "real" } } });
    for (const ok of [false, true]) {
      const checking = save();
      assert.equal(action.pending(), true);
      assert.equal(modal.options.nzAutofocus, "cancel");
      assert.equal(await save(), undefined);
      await modal.close(ok);
      assert.equal(await checking, undefined);
      assert.equal(calls.length, 1);
    }
    assert.equal((await save()).create.id, "real");
    assert.equal(calls.length, 2);
    assert.equal(calls[1].variables.request.name, "edited");
  });

  it("ties callback recovery to the actual draft, navigation and session", async () => {
    const { action, shared, navigate } = setup();
    const page = routedEditor(action);
    page.entityForm = {};
    let calls = 0;
    const save = () => action.run(async context => {
      calls++;
      assert.equal(context.forCreate().httpContext.get(createContext.CURRENT_CREATE_DRAFT)(), true);
      return calls === 1 ? null : { id: "new" };
    }, message => !!message.id);
    assert.equal(await save(), undefined);
    for (const invalidate of [navigate, () => shared.reset()]) {
      const review = save();
      assert.equal(calls, 1);
      invalidate();
      assert.equal(await review, undefined);
    }
    page.entityForm = page.entityForm;
    const review = save();
    assert.equal(calls, 1);
    page.entityForm = {};
    assert.equal(await review, undefined);
    assert.equal(action.pending(), false);
    assert.equal((await save()).id, "new");
    assert.equal(calls, 2);
  });

  it("cancels a verification when its owner is destroyed", async () => {
    const { action, apollo, lifetime, calls } = setup();
    apollo.result = throwError(() => new Error("offline"));
    const save = () => action.run(createDocument, { request: {} }, Boolean);
    await save();
    const review = save();
    lifetime.destroyed = true;
    lifetime.dispose();
    assert.equal(await review, undefined);
    assert.equal(action.pending(), false);
    assert.equal(calls.length, 1);
  });

  it("distinguishes explicit creation rejections from missing, mixed and partial results", async () => {
    const issue = code => ({ extensions: { code } });
    const errors = [issue("VALIDATION_ERROR")];
    const server = (status, body) => new ServerError("Response", {
      response: new Response(null, { status }), bodyText: JSON.stringify(body),
    });
    for (const failure of [new HttpErrorResponse({ status: 400, error: { errors } }), server(400, { errors }),
      server(404, { errors: [issue("NotFound")] }), { errors: [issue("Conflict")] },
      { status: 409 }, { status: 401 }, { status: 403 }]) {
      const { action, messages } = setup();
      assert.equal(await action.run(async context => { context.forCreate(); throw failure; }, Boolean), undefined);
      assert.equal(messages.length, 0);
      assert.equal(await action.run(async context => { context.forCreate(); return "ok"; }, Boolean), "ok");
    }
    for (const result of [of({}), of({ data: { create: {} } }),
      of({ error: { errors }, data: { create: { id: "partial" } } }),
      throwError(() => new HttpErrorResponse({ status: 0, error: { errors } })),
      throwError(() => server(500, { errors })), throwError(() => server(404, {})),
      throwError(() => ({ errors: [issue("Conflict"), issue("OTHER")] }))]) {
      const { action, apollo, modal, calls } = setup();
      const save = () => action.run(createDocument, { request: {} }, data => !!data.create?.id);
      apollo.result = result;
      assert.equal(await save(), undefined);
      assert.equal(action.conflicted, false);
      const review = save();
      assert.equal(calls.length, 1);
      await modal.close(false);
      assert.equal(await review, undefined);
    }
  });

  it("confirms module results before closing the form, including exact counts and boolean states", async () => {
    const { action, messages } = setup();
    for (const value of [null, undefined, 0, 1, 3]) {
      assert.equal(await action.run(async () => value, count => count === 2), undefined);
    }
    assert.equal(await action.run(async () => false, sent => sent === true), undefined);
    assert.equal(messages.length, 6);
    assert.equal(await action.run(async () => { throw new Error("offline"); }, () => true), undefined);
    assert.equal(action.pending(), false);
    assert.equal(await action.run(async () => false, state => state === false), false);
    let calls = 0;
    const submit = () => action.run(async () => { calls++; return 2; }, count => count === 2);
    assert.deepEqual(await Promise.all([submit(), submit()]), [2, undefined]);
    assert.equal(calls, 1);
  });

  it("holds submission until the active modal has finished checking its source", async () => {
    let listener, writes = 0;
    const { action, modal } = setup({ watch(_, options) { listener = options; return () => {}; } });
    const checking = Promise.withResolvers();
    action.openForm({
      watch: { types: ["Order"], check: () => checking.promise },
      submit: async () => { writes++; return true; },
    });
    const pending = listener.check(() => true);
    assert.equal(await modal.options.nzOnOk(), false);
    assert.equal(writes, 0);
    checking.resolve();
    await pending;
    assert.equal(await modal.options.nzOnOk(), true);
    assert.equal(writes, 1);
  });

  it("allows review of an incomplete stale draft without letting the draft submit", async () => {
    const { action, modal } = setup();
    let stale = true, touched = 0, refreshed = 0, writes = 0;
    const form = { valid: false, dirty: true, markAllAsTouched() { touched++; } };
    action.openForm({
      form, submit: async () => { writes++; return true; },
      review: { required: () => stale, refresh: async () => { refreshed++; stale = false; return false; } },
    });
    assert.equal(await modal.options.nzOnOk(), false);
    assert.deepEqual([refreshed, touched, writes], [1, 0, 0]);
    assert.equal(await modal.options.nzOnOk(), false);
    assert.deepEqual([refreshed, touched, writes], [1, 1, 0]);
    form.valid = true;
    assert.equal(await modal.options.nzOnOk(), true);
    assert.equal(writes, 1);
  });

  it("shares the compact form layout, validates before submit and guards unsaved edits", async () => {
    const { action, modal } = setup();
    let touched = false;
    const form = { valid: false, dirty: false, markAllAsTouched: () => { touched = true; } };
    action.openForm({ form, nzTitle: "Draft", nzOkText: "Send", submit: async () => true });
    const dialog = modal.options;
    assert.equal(dialog.nzClassName, "geex-form-modal");
    assert.equal(dialog.nzWidth, 520);
    assert.equal(dialog.nzCentered, true);
    assert.equal(dialog.nzMaskClosable, false);
    assert.equal(dialog.nzCloseOnNavigation, false);
    assert.equal(dialog.nzAutofocus, null, "Opening a form must not steal focus when the animation ends");
    assert.equal(dialog.nzOkText, "Send");
    assert.equal(await dialog.nzOnOk(), false);
    assert.equal(touched, true);
    assert.equal(await dialog.nzOnCancel(), undefined);
    form.dirty = true;
    const stay = dialog.nzOnCancel();
    assert.equal(modal.options.nzAutofocus, "cancel");
    await modal.close(false);
    assert.equal(await stay, false);
    form.valid = true;
    assert.equal(await dialog.nzOnOk(), true);
  });

  it("keeps the parent open until the discard prompt closes and preserves drafts on dismissal", async () => {
    const { action, modal } = setup();
    const dialog = action.openForm({ form: { dirty: true }, submit: async () => true }).options;
    let closed = false;
    const leaving = dialog.nzOnCancel().then(result => { closed = true; return result; });
    const choice = modal.options.nzOnOk();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(closed, false);
    modal.afterClose.next(choice);
    assert.equal(await leaving, undefined);

    const dismissed = dialog.nzOnCancel();
    modal.afterClose.complete();
    assert.equal(await dismissed, false);
  });

  it("locks dialog inputs and cancellation for the complete submit callback, including refresh", async () => {
    const { action, modal } = setup();
    const waiting = Promise.withResolvers();
    let calls = 0;
    action.openForm({ submit: async () => {
      calls++;
      await action.run(async () => true, Boolean);
      return waiting.promise;
    } });
    const first = modal.options.nzOnOk();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(action.pending(), false);
    assert.equal(modal.element.inert, true);
    assert.equal(await modal.options.nzOnCancel(), false);
    assert.equal(await modal.options.nzOnOk(), false);
    assert.equal(calls, 1);
    waiting.resolve(false);
    assert.equal(await first, false);
    assert.equal(modal.element.inert, false);
    assert.equal(await modal.options.nzOnCancel(), undefined);

    action.openForm({ submit: async () => { throw new Error("refresh failed"); } });
    await assert.rejects(modal.options.nzOnOk(), /refresh failed/);
    assert.equal(modal.element.inert, false);
  });

  it("defers a single success action until the confirmed dialog has closed", async () => {
    for (const save of [true, false]) {
      const { action, modal } = setup();
      const calls = [];
      const dialog = action.openForm({ submit: async () => save, afterSuccess: () => calls.push("refresh") });
      assert.equal(await dialog.options.nzOnOk(), save);
      assert.deepEqual(calls, []);
      modal.afterClose.next(save || undefined);
      modal.afterClose.complete();
      await new Promise(resolve => setImmediate(resolve));
      assert.deepEqual(calls, save ? ["refresh"] : []);
    }
  });

  it("keeps confirmed and self-closing forms inert until removed", async () => {
    const { action, modal } = setup();
    action.openForm({ submit: async () => true });
    assert.equal(await modal.options.nzOnOk(), true);
    assert.equal(modal.element.inert, true);
    assert.equal(await modal.options.nzOnOk(), false);
    assert.equal(await modal.options.nzOnCancel(), false);

    const component = setup().modal;
    await forms.submitModalForm(component, async () => { component.state = 1; });
    assert.equal(component.element.inert, true);
    const unconfirmed = setup().modal;
    await forms.submitModalForm(unconfirmed, async () => {});
    assert.equal(unconfirmed.element.inert, false);
  });

  it("releases the dialog footer for a retry without closing an unconfirmed form", async () => {
    const { action, modal } = setup();
    let attempt = 0;
    action.openForm({ submit: async () => ++attempt === 2 });
    for (const expected of [false, true]) {
      modal.options.nzOkLoading = true;
      assert.equal(await modal.options.nzOnOk(), expected);
      assert.equal(modal.options.nzOkLoading, false);
    }
  });

  it("ignores duplicate clicks while a request is pending", async () => {
    const { action, apollo, calls } = setup();
    apollo.result = new Subject();
    const submit = () => action.run(editDocument, {}, data => data.saved);
    const first = submit();
    assert.equal(action.pending(), true);
    assert.equal(await submit(), undefined);
    assert.equal(calls.length, 1);
    assert.equal(calls[0].errorPolicy, "none");
    apollo.result.next({ data: { saved: true } });
    assert.equal((await first).saved, true);
    assert.equal(action.pending(), false);
  });

  it("presents the complete record name as text in the batch confirmation", async () => {
    const { action, modal, calls } = setup();
    const pending = action.confirmBatch([{ id: "one" }], deleteDocument, () => true, "删除 <QA>&$&B?");
    assert.equal(modal.options.nzTitle, "删除 &lt;QA&gt;&amp;$&amp;B?");
    await modal.close(false);
    assert.equal(await pending, false);
    assert.equal(calls.length, 0);
  });

  it("disables cancellation once a confirmation starts its write", async () => {
    const { action, modal, apollo } = setup();
    apollo.result = new Subject();
    const result = action.confirmBatch([{ id: "one" }], deleteDocument, data => data.deleted === 1, "Delete?");
    const ok = modal.close(true);
    assert.equal(modal.options.nzOnCancel?.(), false);
    assert.equal(modal.options.nzCancelDisabled, true);
    apollo.result.next({ data: { deleted: 1 } });
    await ok;
    assert.equal(await result, true);
  });

  for (const outcome of ["success", "conflict"]) {
    it("waits for a delayed " + outcome + " even if the confirmation was destroyed", async () => {
      const { action, modal, apollo, calls } = setup();
      apollo.result = new Subject();
      let settled = false;
      const result = action.confirmBatch([{ id: "one" }], deleteDocument, data => data.deleted === 1, "Delete?")
        .finally(() => { settled = true; });
      const ok = modal.options.nzOnOk();
      modal.afterClose.next(undefined);
      modal.afterClose.complete();
      await new Promise(resolve => setImmediate(resolve));
      assert.equal(settled, false);
      assert.equal(calls.length, 1);
      if (outcome === "success") apollo.result.next({ data: { deleted: 1 } });
      else apollo.result.error({ status: 409 });
      await ok;
      assert.equal(await result, outcome === "success");
      assert.equal(action.conflicted, outcome === "conflict");
      assert.equal(calls.length, 1);
    });
  }

  it("does not infer a business rule from a column named approveStatus", async () => {
    const { action, apollo, modal, calls } = setup();
    apollo.result = of({ data: { deleted: true } });
    const pending = action.confirmBatch([{ id: "one", approveStatus: "Submitted" }, { id: "one" }],
      deleteDocument, (data, count) => data.deleted && count === 1, "Remove?");
    assert.equal(modal.options?.nzTitle, "Remove?");
    await modal.close(true);
    assert.equal(await pending, true);
    assert.deepEqual([...calls[0].variables.ids], ["one"]);
  });

  it("uses one document for single and batch, rejects invalid selection, cancellation and short counts", async () => {
    const { action, apollo, modal, calls } = setup();
    const document = deleteDocument;
    const submit = rows => action.confirmBatch(rows, document, (data, count) => data.deleted === count, "Delete?");
    for (const selection of [[], [{}], [{ id: "one" }, { id: "  " }]]) {
      assert.equal(await submit(selection), false);
    }
    const cancelled = submit([{ id: "one" }]);
    await modal.close(false);
    assert.equal(await cancelled, false);
    assert.equal(calls.length, 0);
    for (const [ids, count, ok] of [[["one"], 1, true], [["one", "two"], 1, false], [["one", "two"], 2, true]]) {
      apollo.result = of({ data: { deleted: count } });
      const pending = submit(ids.map(id => ({ id })));
      assert.equal(await submit([{ id: "other" }]), false);
      await modal.close(true);
      assert.equal(await pending, ok);
      assert.equal(calls.at(-1).mutation, document);
      assert.deepEqual([...calls.at(-1).variables.ids], ids);
    }
    apollo.result = throwError(() => new Error("offline"));
    const failed = submit([{ id: "one" }]);
    await modal.close(true);
    assert.equal(await failed, false);
  });
});

it("puts the diff and both recovery choices in one modal and never treats closing as consent", async () => {
  const { action, modal } = setup();
  const rows = [{ label: "Name", baseline: "old", latest: "theirs", draft: "mine", changed: true }];
  const first = action.reviewChanges(rows, true);
  assert.equal(modal.options.nzData.rows, rows);
  assert.equal(modal.options.nzFooter.length, 3);
  assert.equal(await action.reviewChanges(rows, true), "keep");
  modal.afterClose.complete();
  assert.equal(await first, "keep");
  const second = action.reviewChanges(rows, true);
  modal.close = result => modal.afterClose.next(result);
  modal.options.nzFooter[2].onClick();
  assert.equal(await second, "overwrite");
  const sensitive = action.reviewChanges(rows, false);
  assert.equal(modal.options.nzFooter.length, 2);
  modal.afterClose.next("overwrite");
  assert.equal(await sensitive, "keep");
});

it("shares the active comparison with no other action and invalidates it when the session changes", async () => {
  const shared = new coordinator.GeexDataChanges();
  const a = setup(shared);
  const b = setup(shared);
  const first = a.action.reviewChanges([], true);
  assert.equal(await b.action.reviewChanges([], true), "keep");
  assert.equal(b.modal.options, undefined);
  shared.reset();
  assert.equal(await first, "keep");
  const next = b.action.reviewChanges([], true);
  b.modal.afterClose.next("refresh");
  assert.equal(await next, "refresh");
});
