import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { randomUUID } from "node:crypto";
import { promisify } from "node:util";
import { button, reload } from "./harness.mjs";

const run = promisify(execFile);

async function event(frame, label) {
  let timer;
  try {
    return await Promise.race([frame, new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error("No backup event on " + label)), 25000);
    })]);
  } finally {
    clearTimeout(timer);
  }
}

// Keep HTTP available but hold the observer's next socket until the export finishes.
// All subscription frames, including the initial refresh, come from the real server.
export async function watchBackups(page) {
  const online = Promise.withResolvers();
  const first = Promise.withResolvers();
  const reconnected = Promise.withResolvers();
  const changed = Promise.withResolvers();
  let interrupted = false;
  await page.routeWebSocket(/\/graphql/, async client => {
    if (interrupted) await online.promise;
    const server = client.connectToServer();
    server.onMessage(frame => {
      client.send(frame);
      const id = JSON.parse(frame).payload?.data?.onBackupsChanged;
      if (id === "") (interrupted ? reconnected : first).resolve(client);
      else if (id && interrupted) changed.resolve(id);
    });
  });
  return {
    async disconnect() {
      const client = await event(first.promise, "initial subscription");
      interrupted = true;
      await client.close({ code: 1012, reason: "Connection interrupted" });
    },
    async reconnect() {
      online.resolve();
      await event(reconnected.promise, "reconnect");
    },
    change: changed.promise,
  };
}

async function restoreAccount({ database, accounts }, bytes, id) {
  assert.match(database, /^geex_browser_[a-f0-9]{32}$/);
  const source = database + "." + accounts;
  const target = "restore_" + randomUUID().replaceAll("-", "");
  const connection = ["--host", "127.0.0.1", "--port", process.env.GEEX_BROWSER_MONGO_PORT];
  const options = { windowsHide: true, timeout: 45000 };
  const restore = run("mongorestore", [
    ...connection, "--archive", "--gzip", "--stopOnError", "--nsInclude", source,
    "--nsFrom", source, "--nsTo", target + ".accounts",
  ], options);
  restore.child.stdin.end(bytes);
  await restore;
  const { stdout } = await run("mongoexport", [
    ...connection, "--db", target, "--collection", "accounts", "--fields", "_id", "--jsonArray",
  ], options);
  assert.ok(JSON.parse(stdout).some(row => (row._id.$oid ?? row._id) === id), "Restored archive must contain the signed-in operator");
}

export async function backupAndExpire(t, app, operator, observer, connection) {
  const { page, graphql } = operator;
  await observer.getByText("自动备份未启用").waitFor();
  assert.equal(await observer.getByTestId("backup-start").count(), 0);
  await connection.disconnect();
  await button(page, "立即备份").click();
  const [start] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/startBackupTracked"),
    button(page.getByRole("dialog"), "开始备份").click(),
  ]);
  assert.equal(start.status(), 200);
  const { data, errors } = await start.json();
  assert.equal(errors, undefined);
  const id = data.startBackupTracked;
  assert.ok(id);

  async function history() {
    const { backups } = await graphql(`query($id: String!) {
      backups(filter: { id: { eq: $id } }) {
        items { id databaseName status source file { fileSize url } }
      }
    }`, { id });
    assert.equal(backups.items.length, 1);
    return backups.items[0];
  }

  const download = "backup-download-" + id;
  await page.getByTestId(download).waitFor({ timeout: 60000 });
  const saved = await history();
  assert.equal(saved.status, "Succeeded");
  assert.equal(saved.source, "Manual");
  assert.equal(saved.databaseName, app.database);
  assert.equal(await observer.getByTestId(download).count(), 0);
  await connection.reconnect();
  const link = observer.getByTestId(download);
  await link.waitFor();
  assert.equal(await observer.getByTestId("backup-expire-" + id).count(), 0);
  const url = new URL(await link.getAttribute("href"), app.baseURL);
  assert.equal(url.origin, app.baseURL);
  const archive = await observer.request.get(url.href);
  assert.equal(archive.status(), 200);
  const bytes = await archive.body();
  assert.equal(bytes.length, saved.file.fileSize);
  await restoreAccount(app, bytes, operator.id);

  await page.getByTestId("backup-expire-" + id).click();
  const [expiry] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/expireBackup"),
    button(page.getByRole("dialog"), "清理归档").click(),
  ]);
  assert.equal(expiry.request().postDataJSON().variables.id, id);
  assert.equal(expiry.status(), 200);
  const result = await expiry.json();
  assert.equal(result.errors, undefined);
  assert.equal(result.data?.expireBackup, true);
  assert.equal(await event(connection.change, "expiry"), id);
  await observer.getByText("归档已清理", { exact: true }).waitFor();
  await reload(page);
  await page.getByText("归档已清理", { exact: true }).waitFor();
  assert.equal(await page.getByTestId(download).count(), 0);
  const expired = await history();
  assert.equal(expired.status, "Expired");
  assert.equal(expired.file, null);
  const removed = await observer.request.get(url.href);
  assert.equal(removed.status(), 404);
  t.diagnostic(JSON.stringify({ id, database: app.database, bytes: bytes.length, restoredAccount: operator.id,
    expireHttp: expiry.status(), expireBackup: result.data.expireBackup,
    status: expired.status, oldDownload: removed.status() }));
}
