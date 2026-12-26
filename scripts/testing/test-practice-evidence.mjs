import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { readFileSync, realpathSync, statSync, writeFileSync } from 'node:fs';
import { dirname, isAbsolute, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const source = fileURLToPath(import.meta.url);
const schema = join(dirname(source), 'schemas/practices-evidence.schema.json');
const hash = data => createHash('sha256').update(data).digest('hex');
const digest = file => hash(readFileSync(file));
const sameSet = (a, b) => new Set(a).size === a.length && a.length === b.length &&
  new Set(b).size === b.length && a.every(x => b.includes(x));

export function readReceipt(entry) {
  const { invocationId, startedAt, endedAt, exitCode } = entry;
  if (!invocationId || !Number.isInteger(exitCode) || !(Date.parse(endedAt) >= Date.parse(startedAt))) {
    throw new Error('Invalid runner receipt ' + invocationId);
  }
  return { invocationId, startedAt, endedAt, exitCode };
}

// A single scenario can span a build, a contract check and several independent test suites.
export function fromReceipts(receipts, observation) {
  const commands = receipts.map(readReceipt);
  if (!commands.length) throw new Error('No invocation');
  const failed = commands.find(x => x.exitCode !== 0);
  return {
    ...observation,
    invocationId: commands[0].invocationId,
    invocationIds: commands.map(x => x.invocationId),
    startedAt: commands.reduce((a, b) => Date.parse(a.startedAt) < Date.parse(b.startedAt) ? a : b).startedAt,
    endedAt: commands.reduce((a, b) => Date.parse(a.endedAt) > Date.parse(b.endedAt) ? a : b).endedAt,
    rawRunnerStatus: failed ? 'exit ' + failed.exitCode : 'exit 0',
    status: failed ? 'FAIL' : observation.status
  };
}

export function countCases(cases) {
  const attempts = cases.flatMap(x => x.attempts);
  return {
    planned: cases.length,
    ...Object.fromEntries(['PASS', 'FAIL', 'BLOCKED', 'NOT_RUN'].map(s => [s, cases.filter(x => x.status === s).length])),
    completeEvidence: cases.filter(x => x.evidenceStatus === 'COMPLETE').length,
    attempts: attempts.length,
    historicalFailures: attempts.filter(x => x.status === 'FAIL').length,
    uniqueDefects: new Set(attempts.flatMap(x => x.defectRefs)).size
  };
}

export function inspect({ manifest: m, plan, scope, cases, artifacts, review }, fileOK) {
  const errors = Array.from({ length: 10 }, () => []);
  const check = (i, value, message) => { if (!value) errors[i - 1].push(message); };
  const ids = rows => rows.map(x => x.instanceId);
  const indexed = new Map(artifacts.map(a => [a.artifactId, a]));
  const commands = new Map(m.commands.map(x => [x.invocationId, x]));
  const applicable = scope.filter(x => x.applicability === 'APPLICABLE' && x.requiredStages.includes(m.stage));
  const counts = countCases(cases);
  const executions = cases.flatMap(c => c.attempts.map(x => x.executionId));
  const registered = path => artifacts.some(x => x.path === path);
  check(1, sameSet(ids(scope), ids(scope)) && scope.every(x => x.scopeId === m.scopeId &&
    x.applicabilityReason?.trim() && x.confirmationRef?.trim()), 'Scope identity or rationale');
  check(1, sameSet(ids(applicable), m.plannedInstanceIds) && sameSet(plan.plannedInstanceIds, m.plannedInstanceIds), 'Frozen scope');
  check(2, cases.length && sameSet(ids(cases), m.plannedInstanceIds), 'Discovery differs from plan');
  check(2, commands.size === m.commands.length && m.commands.length && review.discovery?.length &&
    review.discovery.every(x => x.expected > 0 && x.expected === x.actual && x.skipped === 0 && registered(x.logRef)), 'Suite inventory');
  check(3, m.commands.every(x => x.exitCode === 0 && registered(x.logRef) && registered(x.commandRef) &&
    Date.parse(x.startedAt) <= Date.parse(x.endedAt)), 'Runner failure or missing receipt');
  check(4, new Set(executions).size === executions.length &&
    Object.entries(counts).every(([k, v]) => m.counts[k] === v), 'Execution identity or counters');
  check(5, indexed.size === artifacts.length && artifacts.length && m.evidenceStatus === 'COMPLETE' &&
    registered(m.independentReview), 'Evidence index');
  for (const item of artifacts) {
    check(5, item.runId === m.runId && fileOK(item), item.path);
  }
  check(6, plan.candidateId === m.baselineId && review.baselineId === m.baselineId &&
    review.versionMatch === true && registered(m.baselineRef) && registered(review.versionRef), 'Candidate identity');
  check(7, review.unresolved?.length === 0 && review.independent === true &&
    m.executor.identity !== m.acceptor.identity, 'Independent review or unresolved findings');
  for (const c of cases) {
    const final = c.attempts.find(x => x.executionId === c.finalExecutionId);
    const subject = scope.find(x => x.instanceId === c.instanceId);
    check(3, c.status === 'PASS' && final && c.runId === m.runId && c.scopeRef === m.scopeRef + '#' + c.instanceId, c.instanceId);
    check(4, final && final.status === c.status && final.rawRunnerStatus === 'exit 0' &&
      sameSet(c.artifactIds, final.artifactIds) && c.assertionSummary === final.assertionSummary, c.instanceId);
    check(5, final && c.evidenceStatus === 'COMPLETE' && final.evidenceStatus === 'COMPLETE' &&
      c.artifactIds.length && subject?.evidenceRequirements.every(k => c.artifactIds.some(id => indexed.get(id)?.category === k)), c.instanceId);
    check(6, final && final.baselineId === m.baselineId, c.instanceId);
    for (const [i, a] of c.attempts.entries()) {
      const inv = a.invocationIds.map(id => commands.get(id));
      check(4, a.attemptId === i + 1 && a.invocationId === a.invocationIds[0] && inv.every(Boolean) &&
        (a.status !== 'PASS' || inv.every(x => x.exitCode === 0)) && Date.parse(a.startedAt) <= Date.parse(a.endedAt), a.executionId);
      check(5, a.artifactIds.every(id => {
        const item = indexed.get(id);
        return item && (item.level === 'run' || (item.instanceId === c.instanceId && item.executionId === a.executionId && item.attemptId === a.attemptId));
      }), a.executionId);
      if (a !== final) check(7, a.defectRefs.length && a.defectRefs.every(registered) &&
        review.closures?.some(x => x.failed === a.executionId && x.retested === c.finalExecutionId && registered(x.reasonRef)),
        'Unresolved retry ' + a.executionId);
    }
    if (subject?.testType === 'browser') check(8, review.visual?.includes(c.instanceId) &&
      c.artifactIds.some(id => indexed.get(id)?.mediaType === 'image/png'), c.instanceId);
    if (['browser', 'api'].includes(subject?.testType)) check(9, review.live?.includes(c.instanceId), c.instanceId);
  }
  check(8, registered(review.visualRef), 'Layout evidence');
  check(9, registered(review.liveRef), 'Host evidence');
  check(10, review.concurrent === true && review.deployment === true && review.specials?.length &&
    review.specials.every(x => x.status === 'PASS' ? registered(x.evidenceRef) :
      x.status === 'WAIVED' && x.reason?.trim() && registered(x.confirmationRef)), 'Special checks');
  return { errors, counts };
}

function validateFormat(records) {
  const def = JSON.parse(readFileSync(schema, 'utf8'));
  const envelope = { $schema: def.$schema, $defs: def.$defs, type: 'array', items: { oneOf: def.oneOf } };
  const validate = [
    '$ErrorActionPreference = "Stop"',
    '$pair = [Console]::In.ReadToEnd() | ConvertFrom-Json -AsHashtable',
    'if (!(Test-Json -Json $pair.data -Schema $pair.schema)) { throw "Evidence schema" }'
  ];
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command', validate.join('\n')], {
    input: JSON.stringify({ schema: JSON.stringify(envelope), data: JSON.stringify(records) })
  });
}

function verify(root) {
  const startedAt = new Date().toISOString();
  const resolveFile = ref => {
    const file = realpathSync(join(root, ref));
    const path = relative(root, file);
    if (isAbsolute(path) || path.startsWith('..')) throw new Error('Outside run ' + ref);
    return file;
  };
  const load = ref => readFileSync(resolveFile(ref), 'utf8').replace(/^\uFEFF/, '');
  const json = ref => JSON.parse(load(ref));
  const lines = ref => load(ref).trim().split(/\r?\n/).map(line => JSON.parse(line));
  const m = json('manifest.json'), plan = json(m.planRef);
  const scope = lines(m.scopeRef), artifacts = lines(m.artifactIndexRef), cases = lines('cases.jsonl');
  const review = json(m.independentReview);
  const { errors, counts } = inspect({ manifest: m, plan, scope, cases, artifacts, review }, item => {
    try {
      const file = resolveFile(item.path);
      if (!item.sizeBytes || statSync(file).size !== item.sizeBytes || digest(file) !== item.sha256) return false;
      if (item.path.endsWith('.jsonl')) lines(item.path);
      if (item.path.endsWith('.json')) json(item.path);
      return true;
    } catch { return false; }
  });
  if (hash(load(m.scopeRef)) !== m.scopeDigest || !sameSet(lines(plan.scope).map(x => x.instanceId), scope.map(x => x.instanceId)) ||
      digest(resolveFile(plan.scope)) !== plan.scopeDigest) {
    errors[0].push('Scope digest or original registration');
  }
  if (json(m.baselineRef).baselineId !== m.baselineId || digest(resolveFile(m.schemaRef)) !== digest(schema)) {
    errors[5].push('Baseline or schema');
  }
  const gateNames = ['Scope', 'Discovery', 'Execution', 'Reconciliation', 'Artifacts', 'Version',
    'Defects', 'Visual', 'Live', 'Specials'];
  const adjusted = review.specials.some(x => x.status === 'WAIVED');
  const gates = errors.map((e, i) => ({
    gateId: 'G-' + String(i + 1).padStart(2, '0'),
    judgement: e.length ? 'BLOCKED' : i === 9 && adjusted ? 'ADJUSTED' : 'PASS',
    reason: e.length ? e.join(', ') : i === 9 ? JSON.stringify(review.specials) : gateNames[i]
  }));
  const failed = errors.some(x => x.length);
  const result = {
    recordType: 'gate', schemaRef: m.schemaRef, scopeId: m.scopeId, baselineId: m.baselineId, runIds: [m.runId],
    checkScope: m.scopeRef, judgement: failed ? 'BLOCKED' : adjusted ? 'ADJUSTED' : 'PASS', counts,
    effectiveResults: cases.map(({ instanceId, runId, status, finalExecutionId: executionId }) => ({ instanceId, runId, status, executionId })),
    gates, reasons: errors.flat(), confirmationRef: m.planRef, artifactRefs: [m.artifactIndexRef, m.independentReview],
    checker: { name: 'test-practice-evidence.mjs', executor: process.version, sourceHash: digest(source), independentReview: m.acceptor.identity },
    startedAt, endedAt: new Date().toISOString(), toolExitCode: failed ? 1 : 0, fullProjectAcceptance: false
  };
  validateFormat([m, ...scope, ...artifacts, ...cases, result]);
  console.log(result.judgement, counts);
  for (const gate of gates.filter(x => x.judgement === 'BLOCKED')) console.error(gate.gateId, gate.reason);
  if (process.argv.includes('--write')) {
    if (m.gateResultRef !== 'gate-result.json') throw new Error('Unexpected gate path');
    writeFileSync(join(root, m.gateResultRef), JSON.stringify(result, null, 2) + '\n', { flag: 'wx' });
  }
  return result.toolExitCode;
}

if (resolve(process.argv[1]) === source) {
  process.exitCode = verify(realpathSync(process.argv[2]));
}
