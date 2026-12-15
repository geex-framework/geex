
import { strict as assert } from 'node:assert';
import { test } from 'node:test';
import { countCases, fromReceipts, inspect } from './test-practice-evidence.mjs';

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
