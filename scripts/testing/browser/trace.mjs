import { createHash } from "node:crypto";
import { mkdtemp, mkdir, readFile, unlink, writeFile } from "node:fs/promises";
import { join } from "node:path";
import JSZip from "jszip";

const hidden = "[redacted]";
const secret = /^(authorization|cookie|set-cookie|password|access_token|refresh_token|id_token|id_token_hint|code_verifier|client_secret|userLoginLinkToken|captchaKey|captchaCode)$/i;
const authRequest = /^\/(idsvr\/(authorize|token|endsession)|graphql\/(authenticate|cancelAuthentication|resolveLogin|prepareWechatLink|linkLogin|unlinkLogin|previewUserImport|importUsers|createTenant|generateCaptcha|resetPasswordBySms))\/?$/;

// Trace resources store HTTP bodies separately from the request metadata.
async function redact(zip, password, secrets = []) {
  const bodies = new Set();
  const sanitize = (key, value) => {
    if (secret.test(key)) return hidden;
    if (typeof value === "string") return secrets.reduce((text, literal) => text.replaceAll(literal, hidden), value)
      .replaceAll(password, hidden)
      .replace(/((?:authorization|cookie|set-cookie):\s*)[^\r\n]+/gi, "$1" + hidden)
      .replace(/(\.AspNetCore\.\w+=)[^;\s]+/gi, "$1" + hidden)
      .replace(/([?&](?:code|access_token|refresh_token|id_token_hint|code_challenge|userLoginLinkToken|state)=)[^&#\s"']{12,}/gi, "$1" + hidden)
      .replace(/\beyJ[\w-]+\.[\w-]+\.[\w.-]+/g, hidden);
    if (!value || typeof value !== "object") return value;
    if (value.name && secret.test(value.name) && "value" in value) value.value = hidden;
    if (value.cookies) value.cookies = [];
    const { request, response } = value;
    // Keep the download result in the trace without embedding a database archive.
    if (/^application\/(?:x-)?gzip$/.test(response?.content?.mimeType) && response.content._sha1) {
      bodies.add("resources/" + response.content._sha1);
    }
    if (request?.url && authRequest.test(new URL(request.url).pathname)) {
      for (const payload of [request.postData, response?.content]) {
        if (payload?._sha1) bodies.add("resources/" + payload._sha1);
        if (payload?.text) payload.text = hidden;
      }
      for (const param of request.queryString ?? []) param.value = hidden;
    }
    return value;
  };
  for (const entry of zip.file(/\.(trace|network)$/)) {
    const records = (await entry.async("string")).trimEnd().split("\n").filter(Boolean);
    zip.file(entry.name, records.map(line => JSON.stringify(JSON.parse(line, sanitize))).join("\n") + "\n");
  }
  for (const name of bodies) if (zip.file(name)) zip.file(name, JSON.stringify(hidden));
}

export async function traceContext(context, testName, password, secrets) {
  const root = process.env.GEEX_BROWSER_EVIDENCE;
  if (!root) return;
  await mkdir(root, { recursive: true });
  const dir = await mkdtemp(join(root, "context-"));
  // Visible one-time codes cannot be removed from recorded pixels after the fact.
  await context.tracing.start({ screenshots: !secrets, snapshots: true, title: testName });
  const startedAt = new Date().toISOString();
  return async diagnostics => {
    const path = join(dir, "trace.zip");
    const pending = join(dir, "trace.pending");
    let raw;
    try {
      await context.tracing.stop({ path: pending });
      raw = await readFile(pending);
    } finally {
      await unlink(pending).catch(error => {
        if (error.code !== "ENOENT") throw error;
      });
    }
    const zip = await JSZip.loadAsync(raw);
    await redact(zip, password, secrets);
    const bytes = await zip.generateAsync({ type: "nodebuffer", compression: "DEFLATE" });
    await writeFile(path, bytes);
    await writeFile(join(dir, "test.txt"), testName + "\n");
    const record = {
      test: testName, startedAt, finishedAt: new Date().toISOString(),
      version: context.browser().version(), ...diagnostics,
      traceSha256: createHash("sha256").update(bytes).digest("hex"),
    };
    await writeFile(join(dir, "diagnostics.json"), JSON.stringify(record, null, 2) + "\n");
  };
}
