import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import { register } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";
import vm from "node:vm";
import ts from "typescript";
import "@angular/compiler";
import { HttpClient, HttpContext, HttpContextToken, HttpErrorResponse, HttpHeaders, HttpResponse } from "@angular/common/http";
import { createEnvironmentInjector, Injector, runInInjectionContext } from "@angular/core";
import { ApolloClient, ApolloLink, InMemoryCache, gql } from "@apollo/client";
import { Apollo, ApolloBase } from "apollo-angular";
import { HttpLink } from "apollo-angular/http";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzModalService } from "ng-zorro-antd/modal";
import { Observable, defer, firstValueFrom, filter, of, retry, throwError } from "rxjs";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

globalThis.window = { addEventListener() {}, removeEventListener() {} };
globalThis.location = new URL("https://admin.example.test/todo/edit");
globalThis.history = { state: null };
register("./test-loader.mjs", import.meta.url);
const api = await import("@geexcode/geex-angular");

const attemptHeader = "X-Geex-Create-Attempt";
const saveTodo = gql`mutation Save($input: Todo!) { saved: createTodoItem(request: $input) { id } }`;
const saved = { data: { saved: { id: "new" } } };

function httpProbe(t, extraLinks = [], response = () => saved) {
  const requests = [];
  const http = new HttpClient({
    handle(request) {
      requests.push(request);
      const body = response(requests.length);
      return body instanceof HttpErrorResponse ? throwError(() => body) : of(new HttpResponse({ body }));
    },
  });
  const client = new ApolloClient(api.createGeexHttpApolloOptions({
    baseUrl: "https://api.example.test", cache: new InMemoryCache(), extraLinks,
    httpLinkInstance: api.createGeexUploadHttpLink(new HttpLink(http)),
  }));
  t.after(() => client.stop());
  return { client, requests };
}

it("keeps a create attempt across redelivery and replaces it on a new submission of the same input", async t => {
  const redeliver = new ApolloLink((operation, forward) => defer(() => forward(operation)).pipe(retry(1)));
  const { client, requests } = httpProbe(t, [redeliver], n => n === 1 ? new HttpErrorResponse({ status: 0 }) : saved);
  const context = { headers: { "X-Other": "retained" } };
  const submit = () => client.mutate({ mutation: saveTodo, variables: { input: { name: "same" } }, context });
  await submit();
  await submit();
  assert.equal(requests.length, 3);
  for (const request of requests) {
    assert.equal(request.method, "POST");
    assert.equal(request.headers.get("X-Other"), "retained");
    assert.match(request.headers.get(attemptHeader), /^[0-9a-f]{32}$/);
  }
  const [first, repeat, next] = requests.map(request => request.headers.get(attemptHeader));
  assert.equal(first, repeat);
  assert.notEqual(first, next);
  assert.deepEqual(context.headers, { "X-Other": "retained" });
});

it("adds a create attempt for direct multipart and message SDK calls without a draft", async t => {
  const { client, requests } = httpProbe(t, [api.createGeexSilentContextLink()]);
  const token = new HttpContextToken(() => false);
  const headers = new HttpHeaders().append("X-Other", "one").append("X-Other", "two");
  await client.mutate({
    mutation: gql`mutation Upload($request: Blob!) { saved: createBlobObject(request: $request) { id } }`,
    variables: { request: { file: new File(["abc"], "note.txt") } },
    context: { headers, useMultipart: true, httpContext: new HttpContext().set(token, true) },
  });
  await client.mutate({
    mutation: gql`mutation Message($request: Message!) { saved: createMessage(request: $request) { id } }`,
    variables: { request: { text: "draft" } },
  });
  const [upload, message] = requests;
  assert.ok(upload.body instanceof FormData);
  assert.equal(upload.body.get("1").name, "note.txt");
  assert.deepEqual(upload.headers.getAll("X-Other"), ["one", "two"]);
  assert.equal(headers.has(attemptHeader), false);
  assert.equal(upload.context.get(token), true);
  assert.equal(message.context.get(api.SILENT_REQUEST), true);
  assert.match(upload.headers.get(attemptHeader), /^[0-9a-f]{32}$/);
  assert.match(message.headers.get(attemptHeader), /^[0-9a-f]{32}$/);
  assert.notEqual(upload.headers.get(attemptHeader), message.headers.get(attemptHeader));
});

it("protects ordinary creates even when business fields look like reconciliation data", async t => {
  const { client, requests } = httpProbe(t);
  for (const input of [{ requestNo: "PO-123" }, { refundRequestNo: "R" },
    { associatedEntityId: "order", associatedEntityRevision: "" }]) {
    await client.mutate({
      mutation: gql`mutation Save($input: Input!) { saved: createProduct(request: $input) { id } }`,
      variables: { input },
    });
  }
  assert.equal(requests.length, 3);
  for (const request of requests) assert.match(request.headers.get(attemptHeader), /^[0-9a-f]{32}$/);
});

it("keeps explicitly reconciled requests, existing targets and reads outside the create attempt protocol", async t => {
  const { client, requests } = httpProbe(t);
  for (const [field, input] of [
    ["createApprovalFlow", { requestNo: "flow-1" }],
    ["createPaymentRefund", { refundRequestNo: "refund-1" }],
    ["createApprovalFlow", { associatedEntityId: "order", associatedEntityRevision: "" }],
    ["editTodoItem", { id: "old" }],
  ]) {
    await client.mutate({
      mutation: gql`mutation createItem($input: Input!) { saved: ${field}(request: $input) { id } }`,
      variables: { input },
      context: field === "editTodoItem" ? undefined : api.RECONCILED_CREATE,
    });
  }
  await client.mutate({ mutation: gql`mutation Pay { saved: createExampleEntityPayment(id: "order") { id } }` });
  await client.query({ query: gql`query Read { saved: createPreview { id } }` });
  assert.equal(requests.length, 6);
  for (const request of requests) assert.equal(request.headers.has(attemptHeader), false);
});

it("lets the draft alone report CreateResultUnconfirmed and waits for a separate explicit submission", async t => {
  const notifications = [], warnings = [], reviews = [];
  const link = api.createGeexGraphqlErrorLink({ handleGraphQLErrors: info => notifications.push(info) });
  const unconfirmed = { errors: [{ message: "Check the original", extensions: { code: "CreateResultUnconfirmed" } }] };
  const { client, requests } = httpProbe(t, [link], n => n === 2 ? saved : unconfirmed);
  const injector = createEnvironmentInjector([
    { provide: Apollo, useValue: new ApolloBase(undefined, {}, client) },
    { provide: api.GEEX_I18N, useValue: { Geex: { mutation: { checkCreate: "verify" } } } },
    { provide: api.GeexDataChanges, useValue: { beginReview: () => () => true } },
    { provide: NzMessageService, useValue: { warning: text => warnings.push(text) } },
    { provide: NzModalService, useValue: { confirm: options => { reviews.push(options); return { afterClose: of(true) }; } } },
  ], Injector.NULL);
  t.after(() => injector.destroy());
  const action = runInInjectionContext(injector, () => new api.GeexMutation());
  const variables = { input: { name: "todo" } };
  const submit = () => action.run(saveTodo, variables, data => !!data.saved?.id);
  assert.equal(await submit(), undefined);
  assert.deepEqual(warnings, ["verify"]);
  assert.equal(notifications.length, 0);
  assert.equal(await submit(), undefined);
  assert.equal(reviews.length, 1);
  assert.equal(requests.length, 1);
  assert.equal((await submit()).saved.id, "new");
  assert.notEqual(requests[0].headers.get(attemptHeader), requests[1].headers.get(attemptHeader));
  await assert.rejects(client.mutate({ mutation: saveTodo, variables }), /Check the original/);
  assert.equal(notifications.length, 1);
});

function loadDefaultOptions(file) {
  const source = ts.createSourceFile(file, fs.readFileSync(file, "utf8"), ts.ScriptTarget.Latest, true);
  const declaration = source.statements.find(statement => ts.isVariableStatement(statement) &&
    statement.declarationList.declarations.some(item => item.name.getText(source) === "geexApolloDefaultOptions"));
  assert.ok(declaration, `Apollo defaults are missing in ${file}`);
  const code = ts.transpileModule(declaration.getText(source).replace(/^export\s+/, "") +
    "\nglobalThis.options = geexApolloDefaultOptions;", { compilerOptions: { target: ts.ScriptTarget.ES2022 } }).outputText;
  return vm.runInNewContext(code + "\noptions;");
}

it("binds each subscription upgrade to its tab without putting credentials in the URL", async () => {
  const { withTenantQuery } = await import("./http/tenant-query.ts");
  const file = path.join(__dirname, "provide-geex-apollo.ts");
  const { outputText } = ts.transpileModule(fs.readFileSync(file, "utf8"), {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
  });
  const exports = {};
  let client;
  vm.runInNewContext(outputText, { exports, URL, require: () => ({
    withTenantQuery, InjectionToken: class {}, HttpContextToken: class {}, GraphQLWsLink: class {},
    createClient: options => { client = options; },
  }) });
  let tenant = "";
  const connect = url => exports.createGeexWsApolloOptions({
    baseUrl: "https://api.test", cache: {}, url,
    connectionParams: async () => ({ __tenant: tenant, Authorization: "Bearer test" }),
  });
  const upgrade = async () => new URL(typeof client.url === "function" ? await client.url() : client.url);
  connect();
  assert.equal((await upgrade()).href, "wss://api.test/graphql?__tenant=");
  assert.equal((await client.connectionParams()).Authorization, "Bearer test");
  tenant = "west";
  assert.equal((await upgrade()).href, "wss://api.test/graphql?__tenant=west");
  assert.equal((await client.connectionParams()).__tenant, "west");
  connect("wss://api.test/custom?__tenant=north");
  assert.equal((await upgrade()).href, "wss://api.test/custom?__tenant=north");
  connect("/custom?name=abc");
  assert.equal(await client.url(), "/custom?name=abc&__tenant=west");
});

const query = gql`query CachePolicyProbe { value }`;
function createClient(defaultOptions) {
  let requests = 0;
  const cache = new InMemoryCache();
  const client = new ApolloClient({ cache, defaultOptions, link: new ApolloLink(() => new Observable(observer => {
    requests++;
    observer.next({ data: { value: "network" } });
    observer.complete();
  })) });
  return { client, cache, requests: () => requests };
}

for (const [label, file] of [
  ["source", path.join(__dirname, "provide-geex-apollo.ts")],
  ["built package", path.join(__dirname, "../dist/fesm2022/geexcode-geex-angular.mjs")],
]) {
  describe(`Apollo cache behavior (${label})`, () => {
    it("default query fetches fresh data without changing the global cache", async () => {
      const probe = createClient(loadDefaultOptions(file));
      probe.cache.writeQuery({ query, data: { value: "cached" } });
      const before = probe.cache.extract();
      assert.equal((await probe.client.query({ query })).data.value, "network");
      assert.equal((await probe.client.query({ query })).data.value, "network");
      assert.equal(probe.requests(), 2);
      assert.deepEqual(probe.cache.extract(), before);
      probe.client.stop();
    });

    it("watchQuery retains cache-first behavior", async () => {
      const probe = createClient(loadDefaultOptions(file));
      probe.cache.writeQuery({ query, data: { value: "cached" } });
      const result = await firstValueFrom(probe.client.watchQuery({ query }).pipe(filter(value => !value.loading)));
      assert.equal(result.data.value, "cached");
      assert.equal(probe.requests(), 0);
      probe.client.stop();
    });

    it("explicit fetchPolicy overrides the query default", async () => {
      const probe = createClient(loadDefaultOptions(file));
      await probe.client.query({ query, fetchPolicy: "network-only" });
      assert.equal(probe.cache.readQuery({ query }).value, "network");
      await probe.client.query({ query, fetchPolicy: "cache-first" });
      assert.equal(probe.requests(), 1);
      probe.client.stop();
    });
  });
}

describe("provide-geex-apollo", () => {
  it("exports headless Geex Apollo cache and http option factories", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-apollo.ts"), "utf8");
    assert.match(source, /export function createGeexInMemoryCache/);
    assert.match(source, /export function createGeexUriLink/);
    assert.match(source, /export function createGeexHttpApolloOptions/);
    assert.match(source, /geexApolloDefaultOptions/);
    assert.match(source, /export function geexDefaultTypePolicies/);
    assert.match(source, /export function createGeexGraphqlErrorLink/);
    assert.match(source, /export function createGeexSilentContextLink/);
    assert.match(source, /export function createGeexWsApolloOptions/);
    assert.match(source, /export function createGeexUploadHttpLink/);
    assert.match(source, /useMultipart: true,\s+extractFiles:/);
    assert.match(source, /export function provideGeexApollo/);
    assert.match(source, /extract-files\/extractFiles\.mjs/);
    assert.match(source, /enableUpload/);
    assert.match(source, /createGeexUploadHttpLink\(httpLink\)/);
  });

  it("keeps feature type policies out of core", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-apollo.ts"), "utf8");
    assert.match(source, /Setting:\s*\{/);
    assert.doesNotMatch(source, /User:\s*\{/);
    assert.doesNotMatch(source, /Org:\s*\{/);
    assert.match(source, /GEEX_APOLLO_TYPE_POLICY_CONTRIBUTIONS/);
    assert.match(source, /provideGeexApolloTypePolicies/);
  });

  it("re-exports apollo helpers from package entry", () => {
    const api = fs.readFileSync(path.join(__dirname, "public-api.ts"), "utf8");
    assert.match(api, /provide-geex-apollo/);
  });

  it("exports IdentityClaims from package entry", () => {
    const api = fs.readFileSync(path.join(__dirname, "public-api.ts"), "utf8");
    assert.match(api, /identity-claims/);
  });
});

for (const [label, file] of [
  ["source", path.join(__dirname, "provide-geex-apollo.ts")],
  ["built package", path.join(__dirname, "../dist/fesm2022/geexcode-geex-angular.mjs")],
]) {
  it(`${label} rejects a mutation with partial data and GraphQL errors`, async () => {
    const defaultOptions = loadDefaultOptions(file);
    assert.equal(defaultOptions.query.errorPolicy, "ignore");
    assert.equal(defaultOptions.watchQuery.errorPolicy, "ignore");
    const client = new ApolloClient({
      cache: new InMemoryCache(), defaultOptions,
      link: new ApolloLink(() => new Observable(observer => {
        observer.next({ data: { save: true }, errors: [{ message: "rollback" }] });
        observer.complete();
      })),
    });
    await assert.rejects(client.mutate({ mutation: gql`mutation Save { save }` }), /rollback/);
  });
}
