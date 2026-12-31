import { readFileSync, realpathSync, statSync } from 'node:fs';
import { dirname, isAbsolute, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { countCases, digest, digestFile, fromReceipts, readRunner, receipt } from './practice-receipts.mjs';

const schema = fileURLToPath(new URL('./schemas/practices-evidence.schema.json', import.meta.url));
const verify = (condition, ref) => { if (!condition) throw new Error(ref); };
const text = path => readFileSync(path, 'utf8').replace(/^\uFEFF/, '');
const json = path => JSON.parse(text(path));
const lines = path => text(path).trim().split(/\r?\n/).map(x => JSON.parse(x));
function file(root, ref) {
  verify(ref && !isAbsolute(ref) && !ref.includes('\\') && !ref.split('/').includes('..'), 'Invalid ref ' + ref);
  const result = realpathSync(join(root, ref)), rel = relative(root, result);
  verify(!isAbsolute(rel) && !rel.startsWith('..'), 'Outside source ' + ref);
  return result;
}

function index(root, artifacts, sourceDirs, runId) {
  const paths = new Map();
  for (const a of artifacts) {
    verify(a.runId === runId && !paths.has(a.path) && (!a.sourceDir || sourceDirs.includes(a.sourceDir)), a.path);
    const path = file(a.sourceDir ? file(dirname(root.stage), a.sourceDir) : root.dir, a.path);
    verify(a.sizeBytes > 0 && a.sizeBytes === statSync(path).size && digestFile(path) === a.sha256, a.path);
    if (a.path.endsWith('.json')) json(path);
    if (a.path.endsWith('.jsonl')) lines(path);
    if (a.mediaType === 'image/png') verify(readFileSync(path).subarray(0, 8).toString('hex') === '89504e470d0a1a0a', a.path);
    paths.set(a.path, path);
  }
  return ref => { verify(paths.has(ref), 'Unindexed ' + ref); return paths.get(ref); };
}

export function loadStage(root, includeReview = true) {
  const stage = realpathSync(root);
  const plan = json(file(stage, 'stage.json')), scopeFile = file(stage, plan.scope);
  verify(Array.isArray(plan.runIds) && plan.runIds.length && plan.runIds.every(id => /^[\w.-]+$/.test(id)) &&
    new Set(plan.runIds).size === plan.runIds.length && !plan.runIds.includes(plan.runId) &&
    [plan.plannedInstanceIds, plan.requiredSpecials, plan.adjustedSpecials, plan.sourceDirs ?? []].every(Array.isArray),
    'Invalid stage inventory');
  const scope = lines(scopeFile), scopeDigest = digestFile(scopeFile);
  const artifacts = lines(file(stage, plan.artifactIndexRef));
  const common = index({ stage, dir: stage }, artifacts, plan.sourceDirs ?? [], plan.runId);
  const review = includeReview ? json(common(plan.independentReview)) : undefined;
  if (includeReview) verify(Array.isArray(review.effectiveResults) && Array.isArray(review.specials), 'Invalid review');
  const references = new Map();
  for (const s of scope) {
    for (const ref of [s.expectedRef, s.implementationRef, s.confirmationRef]) {
      const [path, anchor] = ref.split('#');
      if (!anchor || !path.endsWith('.jsonl')) continue;
      if (!references.has(path)) references.set(path, new Set(lines(common(path)).map(x => x.instanceId)));
      verify(anchor === s.instanceId && references.get(path).has(anchor), 'Unknown scope reference ' + ref);
    }
  }
  const baselineFile = common(plan.baselineRef);
  const baselineDigest = digestFile(baselineFile);
  verify(json(baselineFile).baselineId === plan.candidateId && digestFile(common(plan.schemaRef)) === digestFile(schema),
    'Candidate identity or schema');
  const runs = plan.runIds.map(runId => {
    const dir = file(stage, runId), manifest = json(file(dir, 'manifest.json'));
    const batch = json(file(dir, manifest.planRef)), cases = lines(file(dir, 'cases.jsonl'));
    const artifacts = lines(file(dir, manifest.artifactIndexRef));
    verify(manifest.runId === runId && manifest.schemaRef === plan.schemaRef &&
      manifest.gateResultRef === 'gate-result.json' && Array.isArray(batch.suites) &&
      batch.suites.every(s => Array.isArray(s.tests) && (s.format === 'prerequisite' ? !s.tests.length : s.tests.length)),
      'Invalid batch ' + runId);
    const local = index({ stage, dir }, artifacts, [batch.sourceDir], runId);
    for (const ref of [manifest.baselineRef, manifest.testCodeRef, manifest.dependenciesRef,
      manifest.configurationRef, manifest.datasetRef]) common(ref);
    local(manifest.reportRef);
    const native = new Map(), entries = new Map(artifacts.map(a => [a.path, a]));
    for (const cmd of manifest.commands) {
      const original = local(cmd.commandRef);
      local(cmd.logRef);
      receipt(cmd, json(original), manifest.baselineId, entries.get(cmd.logRef).sha256);
      const suite = batch.suites.find(s => s.invocationId === cmd.invocationId);
      verify(suite && suite.name?.trim(), 'Unplanned ' + cmd.invocationId);
      const refs = [cmd.logRef, ...(suite.format === 'trx' ? [suite.reportRef] : [])];
      verify(refs.every(x => entries.get(x)?.sourceDir === entries.get(cmd.commandRef).sourceDir),
        'Mixed sources ' + cmd.invocationId);
      const rows = suite.format === 'prerequisite' ? [] : readRunner(cmd, suite, local);
      native.set(cmd.invocationId, { rows, receipt: entries.get(cmd.commandRef).sha256 });
    }
    return { manifest, cases, plan: batch, artifacts, native, baselineDigest: digestFile(common(manifest.baselineRef)) };
  });
  return { plan, scope, scopeDigest, baselineDigest, review, artifacts, runs };
}

export const sameSet = (a, b) => {
  const right = new Set(b);
  return right.size === b.length && new Set(a).size === a.length && a.length === b.length && a.every(x => right.has(x));
};
const ids = rows => rows.map(x => x.instanceId);
const key = (...parts) => JSON.stringify(parts);

// Bind the independent choice to the original inventory, declarations, receipts and attempt history.
export const inputDigest = ({ plan, runs, artifacts }) => digest(JSON.stringify([plan,
  artifacts.filter(x => x.path !== plan.independentReview),
  runs.map(({ manifest, plan, cases, artifacts }) => [manifest, plan, cases, artifacts])]));

export function unresolvedHistory(history, applied, commands, review, has) {
  const blockers = [];
  const check = (condition, label) => { if (!condition) blockers.push(label); };
  for (const [id, attempts] of history) {
    const final = applied.get(id)?.final;
    const byId = new Map(attempts.map(a => [a.executionId, a]));
    const chain = new Set();
    for (let parent = final?.retryOf; parent && !chain.has(parent); parent = byId.get(parent)?.retryOf) chain.add(parent);
    for (const a of attempts) {
      if (a.retryOf) check(byId.has(a.retryOf) && a.retryOf !== a.executionId &&
        Date.parse(byId.get(a.retryOf).endedAt) <= Date.parse(a.startedAt), 'Retry source ' + a.executionId);
      if (a.status === 'PASS' && a.evidenceStatus === 'COMPLETE') continue;
      const closure = review.closures?.find(x => x.failed === a.executionId);
      check(final?.status === 'PASS' && a !== final &&
        (a.status === 'FAIL' ? a.defectRefs.length : a.blockerRefs.length) && has(closure?.reasonRef) &&
        closure.retested === final.executionId && Date.parse(a.endedAt) <= Date.parse(final.startedAt) &&
        chain.has(a.executionId), 'Unresolved attempt ' + a.executionId);
    }
  }

  for (const [label, { cmd, suite }] of commands) {
    if (!cmd.exitCode) continue;
    const closed = review.commandClosures?.find(x => key(x.failed.runId, x.failed.invocationId) === label);
    const next = closed && commands.get(key(closed.retested.runId, closed.retested.invocationId));
    check(next && has(closed.reasonRef) && !next.cmd.exitCode &&
      Date.parse(cmd.endedAt) <= Date.parse(next.cmd.startedAt) && suite.format === next.suite.format &&
      suite.name === next.suite.name && sameSet(ids(suite.tests), ids(next.suite.tests)), 'Unresolved command ' + label);
  }
  return blockers;
}

function matchesAttempt(a, id, raw, declared, commands) {
  const subjects = a.invocationIds.filter(inv => declared.get(inv)?.format !== 'prerequisite');
  if (subjects.length !== 1 || a.invocationId !== a.invocationIds[0] || !a.invocationIds.every(inv => commands.has(inv))) return false;
  const inv = subjects[0], slot = key(inv, id), row = raw.get(slot);
  if (!row) return false;
  raw.delete(slot);
  if (declared.get(inv).format === 'command') {
    const linked = fromReceipts(a.invocationIds.map(name => commands.get(name)), a);
    return a.rawRunnerStatus === linked.rawRunnerStatus && a.status === linked.status &&
      a.startedAt === linked.startedAt && a.endedAt === linked.endedAt;
  }
  const cmd = commands.get(inv);
  return a.rawRunnerStatus === row.raw && (!row.executionId || row.executionId === a.executionId) &&
    (!row.startedAt || a.startedAt === row.startedAt && a.endedAt === row.endedAt) &&
    Date.parse(cmd.startedAt) <= Date.parse(a.startedAt) && Date.parse(a.startedAt) <= Date.parse(a.endedAt) &&
    Date.parse(a.endedAt) <= Date.parse(cmd.endedAt) &&
    (['Passed', 'ok', '✓'].includes(row.raw) || a.status === 'FAIL');
}

export function inspectStage(data) {
  const { plan, scope, runs, review, artifacts, scopeDigest, baselineDigest } = data;
  const errors = Array.from({ length: 10 }, () => []);
  const check = (g, ok, label) => { if (!ok) errors[g - 1].push(label); };
  const registered = new Set(artifacts.map(a => a.path));
  check(5, new Set(artifacts.map(a => a.artifactId)).size === artifacts.length && registered.size === artifacts.length,
    'Duplicate common artifact');
  const applicable = scope.filter(x => x.applicability === 'APPLICABLE' && x.requiredStages.includes('ACCEPTANCE'));
  const expected = new Map(applicable.map(x => [x.instanceId, x]));
  const runIds = runs.map(x => x.manifest.runId);
  const commands = new Map(), executions = new Set(), history = new Map(), sources = new Set();
  const selected = new Map(review.effectiveResults.map(x => [x.instanceId, x]));
  const applied = new Map(), effectiveResults = [], registrations = new Map();
  const has = ref => typeof ref === 'string' && !ref.endsWith('#') && registered.has(ref.split('#', 1)[0]);
  check(1, expected.size && sameSet(ids(scope), ids(scope)) && scope.every(s => s.scopeId === plan.scopeId &&
    s.applicabilityReason.trim() && [s.confirmationRef, s.expectedRef, s.implementationRef].every(has)) && plan.scopeDigest === scopeDigest &&
    sameSet(ids(applicable), plan.plannedInstanceIds) && sameSet(runIds, plan.runIds), 'Frozen scope or batch inventory');
  check(6, review.baselineId === plan.candidateId && review.versionMatch === true && has(review.versionRef),
    'Candidate or version evidence');
  check(7, has(plan.independentReview) && review.independent === true && review.identity?.trim() &&
    review.unresolved?.length === 0 && review.inputDigest === inputDigest(data) &&
    sameSet(ids(review.effectiveResults), ids(applicable)), 'Missing, duplicate or unreviewed selection');

  for (const run of runs) {
    const { manifest: m, cases, plan: batch, native } = run, { runId } = m;
    const refs = new Map(run.artifacts.map(a => [a.artifactId, a]));
    const paths = new Set(run.artifacts.map(a => a.path));
    const invocations = new Map(m.commands.map(c => [c.invocationId, c]));
    const declared = new Map(batch.suites.map(s => [s.invocationId, s]));
    const raw = new Map();
    const planned = [...new Set(batch.suites.flatMap(s => ids(s.tests)))];
    check(1, m.scopeId === plan.scopeId && m.scopeDigest === scopeDigest && m.scopeRef === plan.scope &&
      batch.runId === runId && (batch.scope === undefined || batch.scope === plan.scope) &&
      batch.scopeDigest === scopeDigest && sameSet(m.plannedInstanceIds, batch.plannedInstanceIds) &&
      sameSet(planned, batch.plannedInstanceIds) && planned.every(id => expected.has(id)) &&
      /(?:Z|[+-]\d\d:\d\d)$/.test(batch.frozenAt) && m.commands.every(c => Date.parse(batch.frozenAt) <= Date.parse(c.startedAt) &&
        Date.parse(m.startedAt) <= Date.parse(c.startedAt) && Date.parse(c.endedAt) <= Date.parse(m.endedAt)), 'Batch plan ' + runId);
    check(2, cases.length && sameSet(ids(cases), m.plannedInstanceIds) &&
      sameSet(m.commands.map(c => c.invocationId), batch.suites.map(s => s.invocationId)), 'Discovery ' + runId);
    check(4, Object.entries(countCases(cases)).every(([k, v]) => m.counts[k] === v), 'Counts ' + runId);
    check(5, refs.size === run.artifacts.length && paths.size === refs.size &&
      run.artifacts.every(x => x.runId === runId) && m.evidenceStatus === 'COMPLETE', 'Archive ' + runId);
    check(6, batch.candidateId === plan.candidateId && m.baselineId === plan.candidateId &&
      run.baselineDigest === baselineDigest && m.stage === 'ACCEPTANCE', 'Baseline ' + runId);
    check(7, m.independentReview === plan.independentReview && m.acceptor.identity === review.identity &&
      m.executor.identity.trim() && m.executor.identity.trim() !== review.identity.trim(), 'Reviewer ' + runId);

    for (const cmd of m.commands) {
      const suite = declared.get(cmd.invocationId), observed = native.get(cmd.invocationId);
      const label = key(runId, cmd.invocationId);
      if (!suite || !observed) { check(3, false, 'Missing receipt ' + label); continue; }
      check(3, !sources.has(observed.receipt) && (suite.format !== 'prerequisite' || !cmd.exitCode),
        'Repeated receipt or failed prerequisite ' + label);
      sources.add(observed.receipt);
      const { rows } = observed;
      check(2, (suite.format === 'prerequisite' || rows.length) && sameSet(ids(suite.tests), ids(suite.tests)) &&
        sameSet(rows.map(r => r.key), suite.tests.map(t => t.key)), 'Native discovery ' + label);
      const byKey = new Map(rows.map(r => [r.key, r]));
      for (const test of suite.tests) {
        const identity = key(suite.name, suite.format, suite.format === 'command' ? suite.name : test.key);
        if (suite.format === 'vitest') {
          const target = expected.get(test.instanceId)?.parameters;
          check(2, target?.key === test.key && target?.selector && target.selector === byKey.get(test.key)?.selector,
            'Vitest discovery differs from scope ' + test.instanceId);
        }
        const prior = registrations.get(test.instanceId);
        check(1, !prior || prior.identity === identity, 'Changed selector ' + test.instanceId);
        if (!prior) registrations.set(test.instanceId, { identity, runId });
        raw.set(key(cmd.invocationId, test.instanceId), byKey.get(test.key));
      }
      commands.set(label, { cmd, suite });
    }

    for (const c of cases) {
      const id = c.instanceId, pick = selected.get(id);
      const final = c.attempts.find(a => a.executionId === c.finalExecutionId);
      const isSelected = pick?.runId === runId;
      check(4, c.runId === runId && c.scopeRef === plan.scope + '#' + id &&
        (final ? c.status === final.status && c.evidenceStatus === final.evidenceStatus &&
          sameSet(c.artifactIds, final.artifactIds) && c.assertionSummary === final.assertionSummary :
          !c.attempts.length && !c.finalExecutionId && ['NOT_RUN', 'BLOCKED'].includes(c.status)), 'Result ' + id);
      if (!history.has(id)) history.set(id, []);
      if (isSelected) {
        check(7, final && final.executionId === pick.executionId, 'Selected execution ' + id);
        check(3, c.status === 'PASS' && final?.status === 'PASS', 'Unsuccessful ' + id);
        const evidence = c.artifactIds.map(k => refs.get(k));
        check(5, c.evidenceStatus === 'COMPLETE' && final?.assertionSummary.trim() && expected.get(id)?.evidenceRequirements
          .every(k => evidence.some(x => x?.category === k)), 'Incomplete ' + id);
        if (expected.get(id)?.testType === 'browser') check(8, has(pick.visualRef) &&
          evidence.some(x => x?.level === 'attempt' && x.mediaType === 'image/png'), 'Visual ' + id);
        if (['api', 'browser'].includes(expected.get(id)?.testType)) check(9, has(pick.liveRef), 'Live ' + id);
        if (final && final.executionId === pick.executionId) applied.set(id, { c, final });
      }
      for (const [i, a] of c.attempts.entries()) {
        const eid = a.executionId;
        history.get(id).push(a);
        check(6, a.baselineId === plan.candidateId, 'Attempt baseline ' + eid);
        check(4, !executions.has(eid) && a.attemptId === i + 1 &&
          (!i || Date.parse(c.attempts[i - 1].endedAt) <= Date.parse(a.startedAt)) &&
          matchesAttempt(a, id, raw, declared, invocations), 'Raw attempt ' + eid);
        executions.add(eid);
        check(5, a.artifactIds.every(k => {
          const item = refs.get(k);
          return item && (item.level === 'run' || item.instanceId === id && item.executionId === eid && item.attemptId === i + 1);
        }) && [...a.defectRefs, ...a.blockerRefs].every(ref => paths.has(ref) || has(ref)), 'Attempt evidence ' + eid);
      }
    }
    check(4, !raw.size, 'Unreported runner rows ' + runId);
  }

  const counted = [];
  for (const [id] of expected) {
    const chosen = applied.get(id), attempts = history.get(id) ?? [];
    const c = chosen?.c, final = chosen?.final;
    if (!c) check(3, false, 'Missing effective result ' + id);
    const status = c?.status ?? (attempts.length ? 'BLOCKED' : 'NOT_RUN');
    counted.push({ status, evidenceStatus: c?.evidenceStatus, attempts });
    const origin = c?.runId ?? registrations.get(id)?.runId;
    if (origin) effectiveResults.push({ instanceId: id, runId: origin,
      executionId: final?.executionId ?? null, status });
  }
  errors[6].push(...unresolvedHistory(history, applied, commands, review, has));

  const specials = review.specials ?? [];
  check(10, ['concurrent', 'deployment'].every(name => specials.some(s => s.name === name && s.status === 'PASS')) &&
    sameSet(plan.requiredSpecials, specials.map(s => s.name)) &&
    sameSet(plan.adjustedSpecials, specials.filter(s => s.status === 'WAIVED').map(s => s.name)) &&
    specials.every(s => s.status === 'PASS' ? has(s.evidenceRef) :
      s.status === 'WAIVED' && s.reason?.trim() && has(s.confirmationRef)) &&
    review.concurrent === true && review.deployment === true, 'Special checks');
  const failed = errors.some(e => e.length);
  const judgement = failed ? 'BLOCKED' : specials.some(x => x.status === 'WAIVED') ? 'ADJUSTED' : 'PASS';
  const counts = { ...countCases(counted), accepted: failed ? 0 : counted.length };
  return { errors, counts, effectiveResults, runIds, judgement,
    toolExitCode: failed ? 1 : 0, fullProjectAcceptance: false };
}
