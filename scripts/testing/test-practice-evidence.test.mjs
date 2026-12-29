
import { strict as assert } from 'node:assert';
import { test } from 'node:test';
import { countCases, fromReceipts, inspect } from './test-practice-evidence.mjs';
import { spawnSync, execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtempSync, readFileSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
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
