import { execFileSync } from 'node:child_process';
import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { test } from 'node:test';
import { join, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const dist = 'frontend_libs/geex-angular/dist';
const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8' });

function checkAngularDist(directory) {
  const expected = new Map();
  for (const entry of git('ls-tree', '-r', '-z', 'HEAD', '--', dist).split('\0')) {
    if (!entry) continue;
    const [metadata, path] = entry.split('\t');
    expected.set(path, metadata.split(' ')[2]);
  }
  if (!expected.size) throw new Error('No tracked Angular distribution in HEAD');

  const errors = [];
  for (const file of readdirSync(directory, { recursive: true, withFileTypes: true })) {
    if (file.isDirectory()) continue;
    const local = join(file.parentPath, file.name);
    const path = dist + '/' + relative(directory, local).split(sep).join('/');
    const wanted = expected.get(path);
    expected.delete(path);
    if (!file.isFile() || !wanted) {
      errors.push(`Unexpected output: ${path}`);
      continue;
    }
    // Hash through the checkout's attributes so Git's text conversions apply to the rebuilt file.
    const actual = git('hash-object', '--path=' + path, local).trim();
    if (wanted !== actual) errors.push(`Changed: ${path} (${wanted} -> ${actual})`);
  }
  for (const path of expected.keys()) errors.push(`Missing: ${path}`);
  if (errors.length) throw new Error('Rebuild and commit the Angular distribution.\n' + errors.sort().join('\n'));
}

test('the rebuilt Angular distribution matches the checked-out commit', () => {
  checkAngularDist(resolve(root, dist));
});

test('Angular distribution reports changed, missing and unexpected outputs together', t => {
  const folder = mkdtempSync(join(tmpdir(), 'geex-dist-'));
  t.after(() => rmSync(folder, { recursive: true, force: true }));
  writeFileSync(join(folder, 'index.js'), 'export const stale = true;\n');
  writeFileSync(join(folder, 'extra.js'), '');
  assert.throws(() => checkAngularDist(folder), error => {
    assert.match(error.message, /Changed: frontend_libs\/geex-angular\/dist\/index\.js /);
    assert.match(error.message, /Missing: frontend_libs\/geex-angular\/dist\/index\.d\.ts\b/);
    assert.match(error.message, /Unexpected output: frontend_libs\/geex-angular\/dist\/extra\.js/);
    return true;
  });
});
