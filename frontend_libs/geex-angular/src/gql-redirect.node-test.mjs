import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import plugin from '@geexcode/geex-angular/esbuild/gql-redirect.plugin';

function fixture(t) {
  const root = mkdtempSync(join(tmpdir(), 'geex-gql-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const tsconfigPath = join(root, 'tsconfig.json');
  writeFileSync(tsconfigPath, "{ compilerOptions: { paths: { '@api/*': ['missing/*', './*'] } } }");
  writeFileSync(join(root, '.graphqlrc.yml'), 'documents: "*.gql"\n');
  let resolve;
  plugin({ tsconfigPath }).setup({
    onResolve({ filter }, handler) {
      resolve = path => filter.test(path) && handler({ path, resolveDir: root });
    },
  });
  return { root, resolve };
}

test('published resolver loads generated operations via relative imports and TypeScript aliases', t => {
  const { root, resolve } = fixture(t);
  const path = join(root, 'users.gql.ts');
  writeFileSync(path, 'export const users = 1;');
  assert.deepEqual(resolve('./users.gql'), { path });
  assert.deepEqual(resolve('@api/users.gql'), { path });
  assert.equal(resolve('./users.gql.ts'), false);
});

test('missing operations recommend explicit generation and preserve host configuration', t => {
  const warn = t.mock.method(console, 'warn', () => {});
  const { root, resolve } = fixture(t);
  assert.equal(resolve('@api/roles.gql'), null);
  assert.match(warn.mock.calls[0].arguments[0], /roles\.gql\.ts.*pnpm exec geex check --write/);
  assert.equal(readFileSync(join(root, '.graphqlrc.yml'), 'utf8'), 'documents: "*.gql"\n');
});
