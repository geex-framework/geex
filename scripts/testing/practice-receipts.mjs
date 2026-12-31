import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { closeSync, openSync, readFileSync, readSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { isDeepStrictEqual, stripVTControlCharacters } from 'node:util';

export const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const nodeCheck = new URL('./check-node-results.ps1', import.meta.url);
const decode = path => readFileSync(path, 'utf8').replace(/^\uFEFF/, '');
const pwsh = args => execFileSync('pwsh', ['-NoProfile', '-NonInteractive', ...args],
  { encoding: 'utf8', maxBuffer: 32 * 1024 * 1024, stdio: ['ignore', 'pipe', 'pipe'] });
const requireMatch = (value, label) => { if (!value) throw new Error(label); };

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

// Hash packages in place without buffering a second copy.
export function digestFile(path) {
  const hash = createHash('sha256'), buffer = Buffer.allocUnsafe(65536), fd = openSync(path, 'r');
  try {
    for (let n; (n = readSync(fd, buffer)) > 0;) hash.update(buffer.subarray(0, n));
    return hash.digest('hex');
  } finally { closeSync(fd); }
}

// The application runner records the same receipt with shorter field names.
export function receipt(command, original, baselineId, logDigest) {
  const source = original.invocationId ? original : { ...original,
    invocationId: command.invocationId, startedAt: original.start, endedAt: original.end, exitCode: original.exit,
    arguments: original.args, workingDirectory: original.cwd, sha256: original.hash };
  requireMatch((original.invocationId || original.baselineId === baselineId) &&
    isDeepStrictEqual(readReceipt(command), readReceipt(source)) &&
    command.executable === source.executable && command.workingDirectory === source.workingDirectory &&
    isDeepStrictEqual(command.arguments, source.arguments) && source.sha256?.toLowerCase() === logDigest &&
    (!source.baselineId || source.baselineId === baselineId) &&
    (!original.invocationId || ['commandRef', 'logRef', 'outputDirectory', 'name'].every(k => source[k] === command[k])),
    'Receipt ' + command.invocationId);
  return source;
}

// Key includes the parent suite: identically named tests occur in different suites.
export function tapResults(text, exitCode) {
  const parents = [], rows = [], totals = new Map();
  const lines = text.split(/\r?\n/);
  for (const [index, line] of lines.entries()) {
    const summary = /^# (tests|pass|fail|cancelled|skipped|todo) (\d+)$/.exec(line);
    if (summary) {
      requireMatch(!totals.has(summary[1]), 'Repeated TAP summary');
      totals.set(summary[1], Number(summary[2]));
    }
    const match = /^( *)(# Subtest: |(?:not )?ok \d+ - )(.+)$/.exec(line);
    if (!match) continue;
    const [, space, marker, title] = match, depth = space.length / 4;
    requireMatch(Number.isInteger(depth) && depth <= parents.length, 'TAP indentation');
    parents.length = depth;
    if (marker === '# Subtest: ') { parents.push(title); continue; }
    requireMatch(!/ # (?:SKIP|TODO)\b/i.test(title), 'Skipped TAP case');
    const type = lines.slice(index + 1, index + 6).find(x => x.startsWith(space + '  type: '));
    if (/type: 'suite'/.test(type)) continue;
    requireMatch(/type: 'test'/.test(type), 'Unknown TAP row');
    rows.push({ key: digest(JSON.stringify([...parents, title])), line: index + 1,
      raw: marker.startsWith('not ') ? 'not ok' : 'ok' });
  }
  const failed = rows.filter(x => x.raw === 'not ok').length;
  requireMatch(rows.length && totals.size === 6 && totals.get('tests') === rows.length &&
    totals.get('fail') === failed && totals.get('pass') === rows.length - failed &&
    ['cancelled', 'skipped', 'todo'].every(k => totals.get(k) === 0) && !!exitCode === !!failed,
    'TAP count, skip or exit');
  return rows;
}

// Angular's verbose Vitest reporter includes the compiled file before any describe blocks.
export function vitestResults(text, exitCode) {
  const rows = [], totals = new Map(), files = new Set(), failedFiles = new Set();
  for (const [index, line] of stripVTControlCharacters(text).split(/\r?\n/).entries()) {
    const summary = /^\s*(Test Files|Tests)\s+(.+?)\s+\((\d+)\)\s*$/.exec(line);
    if (summary) {
      const [, name, detail, total] = summary;
      requireMatch(!totals.has(name), 'Repeated Vitest summary');
      const counts = { total: Number(total) };
      for (const part of detail.split(/\s*\|\s*/)) {
        const stat = /^(\d+)\s+(passed|failed)$/.exec(part);
        requireMatch(stat && !Object.hasOwn(counts, stat[2]), 'Skipped or unknown Vitest result');
        counts[stat[2]] = Number(stat[1]);
      }
      totals.set(name, counts);
      continue;
    }
    const row = /^\s*([✓×])\s+\|app\|\s+(spec-\S+\.spec\.js > .+?)\s+(\d+(?:\.\d+)?)ms\s*$/.exec(line);
    if (!row) {
      requireMatch(!/^\s*[✓×↓]\s+\|app\|/.test(line), 'Unknown Vitest row ' + (index + 1));
      continue;
    }
    const [, raw, selector, elapsed] = row, labels = selector.split(' > ');
    requireMatch(labels.every(label => label && label === label.trim()), 'Invalid Vitest selector');
    files.add(labels[0]);
    if (raw === '×') failedFiles.add(labels[0]);
    rows.push({ key: digest(JSON.stringify(labels)), selector, line: index + 1, elapsedMs: Number(elapsed), raw });
  }
  const matches = (counts, n, failed) => counts?.total === n && (counts.failed ?? 0) === failed &&
    (counts.passed ?? 0) === n - failed;
  const failed = rows.filter(r => r.raw === '×').length;
  requireMatch(rows.length && new Set(rows.map(r => r.key)).size === rows.length &&
    matches(totals.get('Tests'), rows.length, failed) && matches(totals.get('Test Files'), files.size, failedFiles.size) &&
    Number.isInteger(exitCode) && !!exitCode === !!failed, 'Vitest count, duplicate or exit');
  return rows;
}

// Read the TRX independently. Do not rewrite results.jsonl or summary.json in the archived run.
export function trxResults(file, exitCode) {
  const script = [
    "$ErrorActionPreference='Stop'",
    '[xml]$xml = Get-Content -LiteralPath $env:GEEX_STAGE_TRX -Raw',
    '$rows = @($xml.TestRun.Results.UnitTestResult | Select-Object executionId,testId,testName,outcome,startTime,endTime)',
    '$s = $xml.TestRun.ResultSummary',
    '@{ rows=$rows; outcome=$s.outcome; total=$s.Counters.total; passed=$s.Counters.passed } | ConvertTo-Json -Depth 4 -Compress'
  ];
  const report = JSON.parse(execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-Command', script.join('\n')],
    { env: { ...process.env, GEEX_STAGE_TRX: file }, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 }));
  const rows = report.rows.map(r => {
    requireMatch(r.executionId && r.testId && r.testName && ['Passed', 'Failed'].includes(r.outcome) &&
      Date.parse(r.startTime) <= Date.parse(r.endTime), 'Unknown TRX row');
    return { key: digest(JSON.stringify([r.testId, r.testName])), executionId: r.executionId,
      raw: r.outcome, startedAt: r.startTime, endedAt: r.endTime };
  });
  const failed = rows.filter(x => x.raw === 'Failed').length;
  requireMatch(rows.length && +report.total === rows.length && +report.passed === rows.length - failed &&
    !!exitCode === !!failed && (failed ? report.outcome === 'Failed' : ['Completed', 'Passed'].includes(report.outcome)),
    'TRX count, skip or exit');
  return rows;
}

export function readRunner(command, suite, file) {
  const { exitCode } = command;
  if (suite.format === 'vitest') return vitestResults(decode(file(command.logRef)), exitCode);
  if (suite.format === 'trx') return trxResults(file(suite.reportRef), exitCode);
  if (suite.format === 'tap') {
    const path = file(command.logRef), rows = tapResults(decode(path), exitCode);
    if (!exitCode) requireMatch(+pwsh(['-File', fileURLToPath(nodeCheck), '-Log', path]) === rows.length, 'TAP summary');
    return rows;
  }
  if (suite.format === 'command') return [{ key: command.invocationId }];
  throw new Error('Unknown runner ' + suite.format);
}
