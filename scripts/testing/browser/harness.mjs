import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { on, once } from "node:events";
import { createServer } from "node:net";
import { resolve } from "node:path";
import { createInterface } from "node:readline";
import { chromium } from "playwright";
import { traceContext } from "./trace.mjs";

export async function start(t, resources) {
  const password = randomUUID() + "Geex1!";
  const primary = await startHost(t, resources, password);
  const browser = await chromium.launch();
  resources.defer(() => browser.close());
  t.diagnostic("Chromium " + browser.version());
  let secondary;
  return {
    ...primary, browser, password,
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
  const redisDb = process.env.GEEX_BROWSER_REDIS_DATABASE ?? "12";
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

export async function openPage(t, app, secrets) {
  const context = await app.browser.newContext({
    baseURL: app.baseURL, locale: "zh-CN", viewport: { width: 1366, height: 900 },
    ignoreHTTPSErrors: true,
  });
  context.setDefaultTimeout(15000);
  const save = await traceContext(context, t.name, app.password, secrets);
  const errors = new Set();
  const closing = new WeakSet();
  context.on("weberror", event => errors.add(event.error().message));
  context.on("console", event => {
    if (event.type() !== "error") return;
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
      await save?.();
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
    await route.abort("failed");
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
