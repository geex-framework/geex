import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { on, once } from "node:events";
import { createServer } from "node:net";
import { resolve } from "node:path";
import { createInterface } from "node:readline";
import { chromium, firefox, webkit } from "playwright";
import { traceContext } from "./trace.mjs";

const channel = process.env.GEEX_BROWSER_ENGINE ?? "chromium";
const viewport = process.env.GEEX_BROWSER_VIEWPORT ?? "1366x900";
const [width, height] = viewport.split("x").map(Number);

export async function start(t, resources) {
  const password = randomUUID() + "Geex1!";
  const primary = await startHost(t, resources, password);
  const engine = { chromium, chrome: chromium, msedge: chromium, firefox, webkit }[channel];
  const browser = await engine.launch(channel === "chrome" || channel === "msedge" ? { channel } : {});
  resources.defer(() => browser.close());
  t.diagnostic(`${channel} ${browser.version()} ${viewport}`);
  let secondary, single;
  return {
    ...primary, browser, password,
    async singleTenant(test) {
      single ??= startHost(test, resources, password, "--single-tenant");
      const server = await single;
      assert.notEqual(server.database, primary.database);
      return { ...server, browser, password };
    },
    async peer(test) {
      secondary ??= startHost(test, resources, password, primary.database);
      const server = await secondary;
      assert.equal(server.database, primary.database);
      assert.notEqual(server.baseURL, primary.baseURL);
      return { ...server, browser, password };
    },
  };
}

async function startHost(t, resources, password, join) {
  const { GEEX_BROWSER_HOST, GEEX_BROWSER_MONGO_PORT, GEEX_BROWSER_REDIS_PORT, GEEX_BROWSER_OUTPUT } = process.env;
  for (const port of [GEEX_BROWSER_MONGO_PORT, GEEX_BROWSER_REDIS_PORT]) {
    assert.ok(/^\d+$/.test(port) && Number(port) > 0 && Number(port) <= 65535, "Set the dedicated test database ports.");
  }
  const primaryDb = process.env.GEEX_BROWSER_REDIS_DATABASE ?? "12";
  const redisDb = join === "--single-tenant" ? String((Number(primaryDb) + 1) % 16) : primaryDb;
  assert.match(redisDb, /^([0-9]|1[0-5])$/);
  assert.ok(GEEX_BROWSER_HOST && GEEX_BROWSER_OUTPUT, "Build the browser host and app first.");
  assert.ok(!Object.keys(process.env).some(key =>
    /^(GeexCoreModuleOptions__|BlobStorageModuleOptions__|BackupsModuleOptions__|Kestrel__|ASPNETCORE_|DOTNET_CONTENTROOT|PIMS_TEST_DATABASE)/i.test(key)
  ), "Run without inherited application or server overrides.");
  const probe = createServer().listen(0, "127.0.0.1");
  await once(probe, "listening");
  const { port } = probe.address();
  probe.close();
  await once(probe, "close");
  const baseURL = "https://127.0.0.1:" + port;
  const server = spawn("dotnet", [
    resolve(GEEX_BROWSER_HOST), String(port), GEEX_BROWSER_MONGO_PORT, GEEX_BROWSER_REDIS_PORT,
    resolve(GEEX_BROWSER_OUTPUT), redisDb, ...(join ? [join] : []),
  ], { windowsHide: true, env: { ...process.env, GEEX_BROWSER_PASSWORD: password, DOTNET_ENVIRONMENT: "Test" } });
  const stopped = once(server, "exit");
  const lines = createInterface({ input: server.stdout });
  resources.defer(async () => {
    server.stdin.end("\n");
    const timer = setTimeout(() => server.kill(), 15000);
    try {
      const [code] = await stopped;
      assert.equal(code, 0, "The test host did not shut down cleanly.");
    } finally {
      clearTimeout(timer);
    }
  });
  server.stderr.on("data", chunk => process.stderr.write(chunk));
  const [database, accounts] = await new Promise((accept, reject) => {
    const timer = setTimeout(() => reject(new Error("Host startup timed out.")), 90000);
    function ready(line) {
      if (!line.startsWith("READY ")) return;
      clearTimeout(timer);
      lines.off("line", ready);
      t.diagnostic(line);
      accept(line.split(" ").slice(1));
    }
    lines.on("line", ready);
    stopped.then(() => {
      clearTimeout(timer);
      reject(new Error("Host exited before the fixture was ready."));
    });
  });
  async function readRecoverySms() {
    const replies = on(lines, "line", { signal: AbortSignal.timeout(10000) });
    server.stdin.write("READ_RECOVERY_SMS\n");
    for await (const [line] of replies) {
      if (!line.startsWith("RECOVERY_SMS ")) continue;
      const code = line.slice("RECOVERY_SMS ".length);
      assert.ok(/^\d+$/.test(code), "Expected a single SMS in the recipient's virtual inbox.");
      return code;
    }
  }
  return { baseURL, database, accounts, readRecoverySms };
}

const cleanups = new WeakMap();
const queryWaiters = new WeakMap();

// A mutation and the subscription it triggers can each start a read in the old document.
// Track each tab independently. Long-lived subscriptions do not use the HTTP operation routes.
function observeQueries(t, page, origin) {
  const pending = new Set();
  let lastCompletion = -Infinity;
  // A document replacement can leave old reads without a terminal event. SPA navigation keeps the same reads.
  page.on("response", response => {
    const request = response.request();
    if (!request.isNavigationRequest() || request.frame() !== page.mainFrame() ||
        response.status() !== 200 || !response.headers()["content-type"]?.startsWith("text/html")) return;
    if (pending.size) t.diagnostic("Previous document requests: " + [...pending].map(operation).join(","));
    pending.clear();
    lastCompletion = -Infinity;
  });
  page.on("request", request => {
    const url = new URL(request.url());
    if (url.origin === origin && url.pathname.startsWith("/graphql/")) pending.add(request);
  });
  const finish = request => {
    if (pending.delete(request)) lastCompletion = performance.now();
  };
  page.on("requestfinished", finish);
  page.on("requestfailed", finish);
  queryWaiters.set(page, () => t.waitFor(() => {
    assert.equal(pending.size, 0, "GraphQL operations still in flight");
    assert.ok(performance.now() - lastCompletion >= 500, "GraphQL reads still active");
  }, { timeout: 15000 }));
}

export function waitForQueries(page) {
  return queryWaiters.get(page)();
}

export async function reload(page) {
  await waitForQueries(page);
  // A driver reload can discard history.state in Firefox. Use the browser's own reload.
  await Promise.all([
    page.waitForEvent("load"),
    page.evaluate(() => { setTimeout(() => location.reload(), 0); }),
  ]);
}

export async function revisit(page, url) {
  await waitForQueries(page);
  await page.goto(url);
}

const injected = new WeakSet();

// Attach the exception to the exact request so a real failure on retry remains visible.
export function failRequest(route, response = "failed") {
  injected.add(route.request());
  return typeof response === "string" ? route.abort(response) : route.fulfill(response);
}

function operation(request) {
  return new URL(request.url()).pathname.match(/^\/graphql\/(\w+)$/)?.[1] ?? request.resourceType();
}

export async function openPage(t, app, secrets) {
  const context = await app.browser.newContext({
    baseURL: app.baseURL, locale: "zh-CN", viewport: { width, height }, screen: { width, height },
    ignoreHTTPSErrors: true,
  });
  context.setDefaultTimeout(15000);
  context.on("page", page => observeQueries(t, page, app.baseURL));
  const save = await traceContext(context, t.name, app.password, secrets);
  const errors = new Set();
  const closing = new WeakSet();
  const diagnostics = { browser: channel, viewport, consoleErrors: 0, pageErrors: 0, failedRequests: 0, events: [] };
  context.on("requestfailed", request => {
    diagnostics.failedRequests++;
    diagnostics.events.push({ kind: "requestfailed", operation: operation(request), injected: injected.has(request) });
  });
  context.on("response", response => {
    const status = response.status();
    if (status < 400) return;
    const request = response.request();
    diagnostics.events.push({ kind: "http", operation: operation(request), status, injected: injected.has(request) });
    if (status >= 500 && !injected.has(request)) errors.add(`${operation(request)} HTTP ${status}`);
  });
  context.on("weberror", event => {
    diagnostics.pageErrors++;
    errors.add(event.error().message);
  });
  context.on("console", event => {
    if (event.type() !== "error") return;
    diagnostics.consoleErrors++;
    const codeOnly = event.text().match(/\bNG\d{4,}\b|net::ERR_[A-Z_]+|\b[45]\d\d\b/)?.[0];
    diagnostics.events.push({ kind: "console", code: codeOnly ?? null });
    const code = event.text().match(/\bNG\d{4,}\b|^ERROR .+/)?.[0];
    if (!code) return;
    // A runaway change detection loop also blocks the trace recorder.
    if (!errors.has(code)) {
      t.diagnostic("Angular error " + code);
      errors.add(code);
      return;
    }
    const page = event.page();
    if (page && !page.isClosed() && !closing.has(page)) {
      closing.add(page);
      void page.close({ reason: "Repeated Angular error " + code }).catch(() => {});
    }
  });
  if (!cleanups.has(t)) {
    const pages = [];
    cleanups.set(t, pages);
    t.after(async () => {
      const results = await Promise.allSettled(pages.map(dispose => dispose()));
      const errors = results.filter(result => result.status === "rejected").map(result => result.reason);
      if (errors.length) throw new AggregateError(errors, errors.map(e => e.message).join(", "));
    });
  }
  cleanups.get(t).push(async () => {
    try {
      await save?.(diagnostics);
    } finally {
      await context.close();
    }
    assert.deepEqual([...errors], []);
  });
  await context.route(url => url.origin !== app.baseURL, route => route.abort());
  return context.newPage();
}

export function button(page, name) {
  return page.getByRole("button", { name, exact: true });
}

export function row(page, title) {
  return page.getByRole("row").filter({ has: page.getByText(title, { exact: true }) });
}

// Let the service commit. Drop only the response returning to the browser.
export async function loseReceipt(page, path, submit) {
  let accepted;
  await page.route("**" + path + "*", async route => {
    accepted = await route.fetch();
    await failRequest(route);
  }, { times: 1 });
  await Promise.all([
    page.waitForEvent("requestfailed", r => new URL(r.url()).pathname === path),
    submit.click(),
  ]);
  assert.equal(accepted.status(), 200);
  const { data, errors } = await accepted.json();
  assert.equal(errors, undefined);
  return data;
}
