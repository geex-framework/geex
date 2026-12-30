
import { strict as assert } from 'node:assert';
import { after, test } from 'node:test';
import { countCases, fromReceipts, inspect, verify, reviewDigest } from './test-practice-evidence.mjs';
import { inspectStage, inputDigest, loadStage, unresolvedHistory } from './practice-stage.mjs';
import { tapResults, vitestResults, receipt } from './practice-receipts.mjs';
import { stageSample } from './fixtures/practice-stage.mjs';
import { spawnSync, execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtempDisposableSync, mkdtempSync, readFileSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, matchesGlob } from 'node:path';

test('the practices workflow runs for changes to each direct entry point', () => {
  const workflow = readFileSync(new URL('../../.github/workflows/practices.yml', import.meta.url), 'utf8');
  const paths = [...workflow.matchAll(/^      - '([^']+)'$/gm)].map(match => match[1]);
  for (const file of [
    'framework_modules/Geex.Tests/Geex.Tests.csproj', 'frontend_libs/pnpm-lock.yaml', 'global.json',
    'framework_modules/Geex.Upgrade.Tests/UpgradeHost.cs',
    'framework_modules/Geex.MediatX/tests/MediatX.RabbitMQ.Tests/BusinessDispatchTests.cs',
    '.github/actions/test-server/action.yml', '.github/workflows/practices.yml', 'scripts/pack-nuget.ps1',
    ...['test-practices.ps1', 'invoke-practice-step.ps1', 'test-practice-evidence.mjs',
      'practice-stage.mjs', 'practice-receipts.mjs', 'fixtures/practice-stage.mjs', 'practices.md',
      'test-practice-evidence.test.mjs', 'schemas/practices-evidence.schema.json', 'test-server.ps1', 'check-server-results.ps1',
      'services.compose.yaml', 'with-test-services.ps1', 'test-packages.ps1', 'check-node-results.ps1',
      'test-npm-consumer.ps1', 'test-nuget-consumer.ps1', 'fixtures/shipping/Shipping.cs',
      'test-generated-module.ps1', 'fixtures/generated/Program.cs', 'check-consumer-build.ps1',
      'browser/browser.test.mjs', 'browser/host/BrowserHost.cs'].map(name => 'scripts/testing/' + name)
  ]) {
    assert.ok(paths.some(pattern => matchesGlob(file, pattern)), file);
  }
});

test('a successful Node exit with a skipped business scenario fails the PR check', t => {
  const root = mkdtempSync(join(tmpdir(), 'geex-tap-'));
  const source = join(root, 'scenario.mjs');
  const log = join(root, 'result.log');
  t.after(() => {
    for (const file of [source, log]) unlinkSync(file);
    rmdirSync(root);
  });
  const env = { ...process.env };
  delete env.NODE_TEST_CONTEXT;
  for (const skip of [false, true]) {
    writeFileSync(source, `import { test } from 'node:test';
      test('publish', () => {});
      test('read back', { skip: ${skip} }, () => {});`);
    const output = execFileSync(process.execPath, ['--test', '--test-reporter=tap', source], { env });
    writeFileSync(log, output);
    const result = spawnSync('pwsh', ['-NoProfile', '-File', './check-node-results.ps1', '-Log', log],
      { cwd: import.meta.dirname, encoding: 'utf8' });
    assert.ifError(result.error);
    if (skip) assert.notEqual(result.status, 0);
    else {
      assert.equal(result.status, 0, result.stderr);
      assert.equal(result.stdout.trim(), '2');
    }
  }
});

test('server receipts link each TRX result to discovery without exposing output or deferred arguments', t => {
  const root = mkdtempSync(join(tmpdir(), 'geex-trx-'));
  const files = ['plan.json', 'execute.json', 'run.trx', 'summary.json', 'results.jsonl'];
  t.after(() => {
    for (const file of files) {
      try { unlinkSync(join(root, file)); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    }
    rmdirSync(root);
  });
  const names = ['Duplicate', 'Duplicate', 'Deferred'];
  writeFileSync(join(root, 'plan.json'), JSON.stringify({ suite: 'Core', tests: names }));
  for (const failed of [false, true]) {
    const rows = ['Duplicate', 'Deferred(input: private-a)', 'Duplicate', 'Deferred(input: private-b)'];
    const results = rows.map((name, i) =>
      `<UnitTestResult testName="${name}" executionId="run-${i}" testId="test-${i}" outcome="${failed && i === 3 ? 'Failed' : 'Passed'}"
        startTime="2026-01-01T11:00:00Z" endTime="2026-01-01T11:00:01Z" duration="00:00:01">
        <Output><StdOut>private-log</StdOut></Output></UnitTestResult>`).join('');
    writeFileSync(join(root, 'run.trx'), `<TestRun><Results>${results}</Results>
      <ResultSummary outcome="${failed ? 'Failed' : 'Completed'}"><Counters total="4" passed="${failed ? 3 : 4}"/></ResultSummary></TestRun>`);
    writeFileSync(join(root, 'execute.json'), JSON.stringify({ exitCode: failed ? 1 : 0 }));
    const run = spawnSync('pwsh', ['-NoProfile', '-File', './check-server-results.ps1', '-ResultsDirectory', root],
      { cwd: import.meta.dirname, encoding: 'utf8' });
    assert.ifError(run.error);
    assert.equal(run.status, failed ? 1 : 0, run.stderr);
    const raw = readFileSync(join(root, 'results.jsonl'), 'utf8');
    assert.doesNotMatch(raw, /private-/);
    const records = raw.trim().split(/\r?\n/).map(line => JSON.parse(line));
    assert.deepEqual(records.map(r => r.planIndex), [0, 2, 1, 2]);
    assert.deepEqual(records.map(r => r.executionId), ['run-0', 'run-1', 'run-2', 'run-3']);
    assert.equal(records[3].outcome, failed ? 'Failed' : 'Passed');
    assert.equal(records[3].duration, '00:00:01');
    assert.equal(JSON.parse(readFileSync(join(root, 'summary.json'))).trxSha256,
      createHash('sha256').update(readFileSync(join(root, 'run.trx'))).digest('hex'));
  }
});

test('real practice commands produce reusable receipts for both exit paths', t => {
  const root = mkdtempSync(join(tmpdir(), 'geex-practice-'));
  const records = [];
  t.after(() => {
    for (const file of ['pass.log', 'pass.json', 'fail.log', 'fail.json']) {
      try { unlinkSync(join(root, file)); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    }
    rmdirSync(root);
  });
  for (const [step, exit] of [['pass', 0], ['fail', 23]]) {
    const script = [
      '$ErrorActionPreference = "Stop"',
      '. ./invoke-practice-step.ps1',
      'Invoke-PracticeStep $env:RUN_DIR $env:STEP_NAME $env:NODE_EXE @("-e", $env:SCRIPT)'
    ];
    const code = `console.log("fixture ${step}"); process.exit(${exit})`;
    const result = spawnSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command', script.join('\n')], {
      cwd: import.meta.dirname, encoding: 'utf8',
      env: { ...process.env, RUN_DIR: root, STEP_NAME: step, NODE_EXE: process.execPath, SCRIPT: code }
    });
    assert.ifError(result.error);
    assert.equal(result.status === 0, exit === 0, result.stderr);
    const entry = JSON.parse(readFileSync(join(root, step + '.json'), 'utf8'));
    const observation = fromReceipts([entry], { status: 'PASS' });
    assert.equal(observation.rawRunnerStatus, 'exit ' + exit);
    assert.equal(observation.status, exit ? 'FAIL' : 'PASS');
    assert.equal(entry.invocationId, step);
    assert.equal(entry.name, step);
    assert.equal(entry.executable, process.execPath);
    assert.deepEqual(entry.arguments, ['-e', code]);
    assert.equal(entry.workingDirectory, import.meta.dirname);
    assert.equal(entry.outputDirectory, '.');
    assert.equal(entry.commandRef, step + '.json');
    assert.equal(entry.logRef, step + '.log');
    const log = readFileSync(join(root, entry.logRef));
    assert.equal(log.toString().trim(), 'fixture ' + step);
    assert.equal(createHash('sha256').update(log).digest('hex'), entry.sha256);
    records.push(entry);
  }
  const { $schema, $defs } = JSON.parse(readFileSync(new URL('./schemas/practices-evidence.schema.json', import.meta.url)));
  const envelope = { $schema, $defs, type: 'array', items: { $ref: '#/$defs/command' } };
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command',
    'if (!(Test-Json -Json ([Console]::In.ReadToEnd()) -Schema $env:SCHEMA)) { throw "Invalid receipt" }'], {
    input: JSON.stringify(records), env: { ...process.env, SCHEMA: JSON.stringify(envelope) }
  });
});

function sample() {
  const command = { invocationId: 'ui', startedAt: '2026-01-01T00:00:00Z', endedAt: '2026-01-01T00:01:00Z',
    exitCode: 0, commandRef: 'run.json', logRef: 'log' };
  const attempt = fromReceipts([command], { executionId: 'run-1', attemptId: 1, baselineId: 'v1',
    status: 'PASS', evidenceStatus: 'COMPLETE', artifactIds: ['view'], defectRefs: [], assertionSummary: 'saved' });
  const cases = [{ instanceId: 'todo', runId: 'run', scopeRef: 'scope#todo', attempts: [attempt],
    finalExecutionId: 'run-1', status: 'PASS', evidenceStatus: 'COMPLETE', artifactIds: ['view'], assertionSummary: 'saved' }];
  const manifest = { commands: [command], scopeId: 'test', stage: 'ACCEPTANCE', plannedInstanceIds: ['todo'],
    counts: countCases(cases), runId: 'run', evidenceStatus: 'COMPLETE', independentReview: 'review', baselineRef: 'version',
    baselineId: 'v1', scopeRef: 'scope', executor: { identity: 'dev' }, acceptor: { identity: 'qa' } };
  const artifacts = ['run.json', 'log', 'view', 'version', 'review', 'decision'].map(path => ({
    path, artifactId: path, level: 'run', runId: 'run', category: path, mediaType: path === 'view' ? 'image/png' : 'text/plain'
  }));
  const review = { discovery: [{ expected: 1, actual: 1, skipped: 0, logRef: 'log' }], baselineId: 'v1',
    versionMatch: true, versionRef: 'version', unresolved: [], independent: true, live: ['todo'], visual: ['todo'],
    visualRef: 'view', liveRef: 'log', concurrent: true, deployment: true,
    specials: [{ status: 'WAIVED', reason: 'user', confirmationRef: 'decision' }] };
  return { manifest, scope: [{ scopeId: 'test', instanceId: 'todo', applicability: 'APPLICABLE', applicabilityReason: 'required',
    confirmationRef: 'decision', requiredStages: ['ACCEPTANCE'], testType: 'browser', evidenceRequirements: ['view'] }],
    cases, artifacts, review, plan: { candidateId: 'v1', plannedInstanceIds: ['todo'] } };
}

test('consistent adjusted scope', () => assert.deepEqual(inspect(sample(), () => true).errors.flat(), []));
test('invalid runner data is never a pass', () => {
  assert.throws(() => fromReceipts([{}], {}));
  assert.throws(() => fromReceipts([], {}));
  assert.equal(fromReceipts([{ ...sample().manifest.commands[0], exitCode: 1 }], { status: 'PASS' }).status, 'FAIL');
});
for (const [name, gate, breakEvidence] of [
  ['duplicate scope item', 1, d => d.scope.push(d.scope[0])],
  ['silently reduced plan', 1, d => d.plan.plannedInstanceIds.push('missing')],
  ['missing result', 2, d => d.cases.pop()],
  ['duplicate result', 2, d => d.cases.push(d.cases[0])],
  ['skipped test', 2, d => d.review.discovery[0].skipped++],
  ['zero discovery', 2, d => d.review.discovery[0].actual = 0],
  ['failed build', 3, d => d.manifest.commands[0].exitCode = 1],
  ['wrong totals', 4, d => d.manifest.counts.PASS++],
  ['artifact from different run', 5, d => d.artifacts[0].runId = 'old'],
  ['wrong baseline', 6, d => d.cases[0].attempts[0].baselineId = 'old'],
  ['passing retry hides failure', 7, d => {
    const attempts = d.cases[0].attempts;
    attempts[0].attemptId = 2;
    attempts.unshift({ ...attempts[0], executionId: 'failed', attemptId: 1, status: 'FAIL' });
    d.manifest.counts = countCases(d.cases);
  }],
  ['missing layout', 8, d => d.review.visual = []],
  ['unconfirmed interface', 9, d => d.review.live = []],
  ['waiver without confirmation', 10, d => d.review.specials[0].confirmationRef = 'none']
]) {
  test(name, () => {
    const data = sample();
    breakEvidence(data);
    assert.ok(inspect(data, () => true).errors[gate - 1].length);
  });
}
test('damaged artifact blocks delivery', () => assert.ok(inspect(sample(), () => false).errors[4].length));

function stagedInput(missing) {
  const scratch = mkdtempDisposableSync(join(tmpdir(), 'geex-stage-'));
  after(() => scratch.remove());
  return stageSample(scratch.path, missing);
}

const root = stagedInput();
const valid = loadStage(root);
test('adjusted scope with one first pass, one cross-run retry and one in-run retry', () => {
  const gate = verify(root, { stage: true, write: true });
  assert.deepEqual(gate.reasons, []);
  assert.deepEqual(gate.counts, { planned:3,PASS:3,FAIL:0,BLOCKED:0,NOT_RUN:0,
    completeEvidence:3,attempts:6,historicalFailures:2,uniqueDefects:1,accepted:3 });
  assert.equal(gate.judgement, 'ADJUSTED');
  assert.equal(gate.fullProjectAcceptance, false);
  assert.equal(gate.toolExitCode, 0);
  assert.deepEqual(gate.effectiveResults.map(x=>x.executionId), ['first-a','repeat-b','ui2']);
});
for (const [name, gate, change] of [
  ['duplicate registered instance',1,x=>x.scope.push(x.scope[0])],
  ['omitted run',1,x=>x.runs.shift()],
  ['silent exclusion',1,x=>x.scope[3].confirmationRef=''],
  ['unregistered expectation',1,x=>x.scope[0].expectedRef='missing'],
  ['unregistered implementation',1,x=>x.scope[0].implementationRef='missing'],
  ['batch scope change',1,x=>x.runs[0].plan.scope='old-scope'],
  ['duplicate command',2,x=>x.runs[0].manifest.commands.push(x.runs[0].manifest.commands[0])],
  ['retest command started too early',7,x=>x.runs[1].manifest.commands[0].startedAt='2026-01-01T00:01:30Z'],
  ['retroactive plan',1,x=>x.runs[0].plan.frozenAt='2027-01-01T00:00:00Z'],
  ['missing row',2,x=>x.runs[0].cases.pop()],
  ['duplicated case inside run',2,x=>x.runs[0].cases.push(x.runs[0].cases[0])],
  ['native discovery mismatch',2,x=>x.runs[0].native.get('execute').rows.pop()],
  ['reused receipt',3,x=>x.runs[0].native.get('execute').receipt=x.runs[1].native.get('execute').receipt],
  ['attempt history lost',4,x=>x.runs[2].cases[0].attempts.shift()],
  ['relabelled raw failure',4,x=>x.runs[0].cases[1].attempts[0].status='PASS'],
  ['foreign execution',4,x=>x.runs[1].cases[1].attempts[0].executionId='first-b'],
  ['permuted TRX identities',4,x=>x.runs[0].plan.suites[0].tests.reverse().forEach((t,i)=>t.instanceId=['a','b'][i])],
  ['lost evidence',5,x=>x.runs[0].artifacts.find(a=>a.category==='readback').category='log'],
  ['wrong attempt evidence',5,x=>x.runs[2].artifacts.find(a=>a.category==='readback').attemptId=2],
  ['changed report selector across runs',1,x=>x.runs[1].plan.suites[0].tests[0].key='unexpected'],
  ['mixed candidate',6,x=>x.runs[0].manifest.baselineId='previous'],
  ['old baseline on historical failure',6,x=>x.runs[0].cases[1].attempts[0].baselineId='previous'],
  ['changed build inputs',6,x=>x.runs[1].baselineDigest='new'],
  ['missing independent selection',7,x=>x.review.effectiveResults.pop()],
  ['duplicate selection',7,x=>x.review.effectiveResults.push(x.review.effectiveResults[0])],
  ['unauthorized reviewer',7,x=>x.review.identity='runner'],
  ['wrong run for execution',7,x=>x.review.effectiveResults[1].runId='first'],
  ['in-run retry hides failure',7,x=>x.review.closures.pop()],
  ['cross-run retry hides failure',7,x=>x.review.closures.shift()],
  ['failure reason absent',7,x=>x.review.closures[0].reasonRef='missing'],
  ['unresolved command',7,x=>x.review.commandClosures.shift()],
  ['wrong suite used as retest',7,x=>x.review.commandClosures[0].retested=x.review.commandClosures[1].retested],
  ['unrelated retry',7,x=>x.runs[1].cases[1].attempts[0].retryOf='first-a'],
  ['missing retry source',7,x=>x.runs[1].cases[1].attempts[0].retryOf=null],
  ['missing visual review',8,x=>x.review.effectiveResults[2].visualRef='missing'],
  ['missing live review',9,x=>x.review.effectiveResults[2].liveRef='missing'],
  ['unconfirmed waiver',10,x=>x.review.specials[2].confirmationRef='missing'],
  ['unplanned waiver',10,x=>x.plan.adjustedSpecials=[]],
  ['silently omitted specialty',10,x=>x.review.specials.pop()]
]) test(name, () => {
  const data = structuredClone(valid);
  change(data);
  data.review.inputDigest = inputDigest(data);
  const result = inspectStage(data);
  assert.ok(result.errors[gate-1].length, JSON.stringify(result.errors));
  assert.equal(result.judgement,'BLOCKED');
  assert.equal(result.toolExitCode,1);
  assert.equal(result.counts.accepted,0);
});
test('review digest is available before the review itself',()=>{
  const pending=stagedInput('review.json');
  assert.equal(reviewDigest(pending),valid.review.inputDigest);
  assert.throws(()=>loadStage(pending), /review.json/);
});
test('stale independent review',()=>{
  const data = structuredClone(valid);
  data.runs[0].manifest.scopeSummary='changed';
  assert.ok(inspectStage(data).errors[6].length);
});
test('same leaf title with different parent suites is unambiguous',()=>{
  const body = ['warehouse','cashier'].map((name,i) => '# Subtest: '+name+'\n'+
    "    # Subtest: read back\n    ok 1 - read back\n      ---\n      type: 'test'\n      ...\n"+
    "ok "+(i+1)+" - "+name+"\n  ---\n  type: 'suite'\n  ...\n").join('');
  const rows=tapResults(body+'# tests 2\n# pass 2\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n',0);
  assert.equal(new Set(rows.map(x=>x.key)).size,2);
});
test('unreviewed attempts stay blocked and do not acquire an execution id',()=>{
  const x=structuredClone(valid);
  x.review.effectiveResults.pop();
  const result=inspectStage(x);
  assert.equal(result.counts.BLOCKED,1);
  assert.equal(result.effectiveResults.at(-1).executionId,null);
});
test('TAP duplicate rollup and unexecuted leaf',()=>{
  assert.throws(()=>tapResults('# tests 5\n# tests 5',0));
  assert.throws(()=>tapResults('ok 1 - omitted # SKIP',0));
});
test('missing archived file',()=>{
  const missing = stagedInput('readback-first-a');
  assert.throws(()=>loadStage(missing), /readback-first-a/);
});
test('receipts must bind invocation, exit and actual log bytes',()=>{
  const cmd = valid.runs[0].manifest.commands[0];
  assert.throws(()=>receipt(cmd,{...cmd,exitCode:0},'synthetic-only',cmd.sha256));
  assert.throws(()=>receipt(cmd,cmd,'synthetic-only','other'));
});
test('common version evidence changed after review',()=>{
  const x=structuredClone(valid);
  x.artifacts[0].sha256='different';
  assert.ok(inspectStage(x).errors[6].length);
});

test('late transfer of a failed TRX keeps the original chronology', () => {
  const data = structuredClone(valid);
  data.runs.reverse();
  data.plan.runIds.reverse();
  data.review.inputDigest = inputDigest(data);
  const result = inspectStage(data);
  assert.deepEqual(result.errors.flat(), []);
  assert.equal(result.counts.historicalFailures, 2);
  assert.equal(result.counts.attempts, 6);
});

test('a later success does not implicitly close two failed commands with the same local id', () => {
  const data = structuredClone(valid);
  const [first, repeat] = data.runs;
  const commands = new Map();
  for (const run of [first, repeat]) commands.set(JSON.stringify([run.manifest.runId, 'execute']),
    { cmd: run.manifest.commands[0], suite: run.plan.suites[0] });
  commands.set('["again","execute"]', { cmd: { ...first.manifest.commands[0],
    startedAt: '2026-01-01T00:03:00Z', endedAt: '2026-01-01T00:04:00Z' }, suite: first.plan.suites[0] });
  const check = () => unresolvedHistory(new Map(), new Map(), commands, data.review, ref => ref === 'fix');
  assert.deepEqual(check(), ['Unresolved command ["again","execute"]']);
  data.review.commandClosures.push({ ...data.review.commandClosures[0], failed: { runId: 'again', invocationId: 'execute' } });
  assert.deepEqual(check(), []);
});

test('a single scenario retains each step of its multi-command receipt', () => {
  const data = structuredClone(valid);
  const batch = data.runs[2];
  const attempts = batch.cases[0].attempts;
  const commands = batch.manifest.commands;
  for (const [i, suite] of batch.plan.suites.entries()) {
    const id = suite.invocationId;
    suite.format = 'command';
    suite.tests[0].key = id;
    batch.native.get(id).rows = [{ key: id }];
    Object.assign(attempts[i], fromReceipts([commands[i]], attempts[i]));
  }
  const prepare = { ...commands[1], invocationId: 'prepare', startedAt: '2026-01-01T00:12:05Z', endedAt: '2026-01-01T00:12:55Z' };
  commands.push(prepare);
  batch.plan.suites.push({ name:'prepare', invocationId:'prepare', format:'prerequisite', tests:[] });
  batch.native.set('prepare', { rows: [], receipt: 'prepare' });
  Object.assign(attempts[1], fromReceipts([prepare, commands[1]], attempts[1]));
  data.review.inputDigest = inputDigest(data);
  assert.deepEqual(inspectStage(data).errors.flat(), []);
  attempts[1].invocationIds.shift();
  assert.ok(inspectStage(data).errors[3].length);
});

const component = 'spec-app-feature-edit.spec.js > Settings > close > preserves "含引号\\"及换行\\n"';
function verbose(rows, files, tests) {
  return [...rows, ' Test Files  ' + files, '      Tests  ' + tests].join('\n');
}

test('Vitest uses compiled file, complete parents and exact title after removing ANSI', () => {
  const titles = ['spec-login.spec.js > retries', 'spec-other.spec.js > retries', component];
  const log = verbose(['stderr | ' + component, ...titles.map(x => ' \x1b[32m✓\x1b[0m |app| ' + x + ' 2.5ms')],
    '3 passed (3)', '3 passed (3)');
  const rows = vitestResults(log, 0);
  assert.deepEqual(rows.map(x => x.selector), titles);
  assert.equal(new Set(rows.map(x => x.key)).size, 3);
  assert.equal(rows[2].line, 4);
  assert.equal(rows[2].elapsedMs, 2.5);
  assert.equal(rows[2].key, createHash('sha256').update(JSON.stringify(component.split(' > '))).digest('hex'));
});

test('a nonzero Vitest invocation preserves the successful sibling', () => {
  const log = verbose([' ✓ |app| spec-list.spec.js > reads 1ms', ' × |app| spec-list.spec.js > saves 9ms'],
    '1 failed (1)', '1 failed | 1 passed (2)');
  assert.deepEqual(vitestResults(log, 1).map(x => x.raw), ['✓', '×']);
  assert.throws(() => vitestResults(log, 0), /Vitest/);
});

for (const [name, lines, files, tests, exit] of [
  ['duplicate result', ['✓', '✓'], '1 passed (1)', '2 passed (2)', 0],
  ['skipped test', ['↓'], '1 passed (1)', '1 skipped (1)', 0],
  ['partial report', ['✓'], '1 passed (1)', '2 passed (2)', 0],
  ['unreported failure', ['✓'], '1 passed (1)', '1 passed (1)', 1],
  ['missing test file', ['✓'], '2 passed (2)', '1 passed (1)', 0],
  ['missing summary', ['✓'], '1 passed (1)', '', 0]
]) test('Vitest rejects ' + name, () => {
  const log = verbose(lines.map(mark => mark + ' |app| ' + component + ' 1ms'), files, tests);
  assert.throws(() => vitestResults(log, exit), /Vitest/);
});

test('Vitest discovery stays bound to the original compiled filename through a retry', () => {
  const data = structuredClone(valid);
  const run = data.runs[2];
  const subject = data.scope.find(x => x.instanceId === 'ui');
  subject.testType = 'regression';
  function results(selector) {
    for (const [i, suite] of run.plan.suites.entries()) {
      const raw = i ? '✓' : '×', total = i ? '1 passed (1)' : '1 failed (1)';
      const rows = vitestResults(verbose([raw + ' |app| ' + selector + ' 5ms'], total, total), i ? 0 : 1);
      suite.format = 'vitest';
      suite.tests[0].key = rows[0].key;
      run.native.get(suite.invocationId).rows = rows;
      run.cases[0].attempts[i].rawRunnerStatus = raw;
    }
    data.review.inputDigest = inputDigest(data);
  }
  results(component);
  subject.parameters = { format: 'vitest', selector: component, key: run.plan.suites[0].tests[0].key };
  assert.deepEqual(inspectStage(data).errors.flat(), []);
  results(component.replace('spec-app-feature-edit', 'spec-edit'));
  assert.ok(inspectStage(data).errors[1].length);
});
