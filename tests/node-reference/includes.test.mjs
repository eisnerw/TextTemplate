import { readSourceSync } from '../../tools/node-reference/source-text.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
const repository = fileURLToPath(new URL('../../', import.meta.url));
const cases = JSON.parse(readSourceSync(new URL('include-cases.json', import.meta.url)));
for (const item of cases) test('include characterization: ' + item.name, () => {
  const root = mkdtempSync(path.join(tmpdir(), 'texttemplate-include-'));
  try {
    mkdirSync(path.join(root, 'templates'));
    mkdirSync(path.join(root, 'subtemplates'));
    for (const [name, source] of Object.entries(item.shared))
      writeFileSync(path.join(root, 'subtemplates', name + '.template'), source);
    const result = spawnSync(process.execPath, [path.join(repository, 'tools/node-reference/cli.mjs'),
      '--template-text', item.script, '--template-root', root, '--data-file', path.join(repository, 'reference/data/nested.json')],
      { encoding: 'utf8', timeout: 15000, env: { ...process.env, TZ: 'UTC' } });
    assert.ifError(result.error);
    assert.equal(result.status, 0, result.stderr);
    assert.equal(result.stdout, item.expected);
  } finally { rmSync(root, { recursive: true, force: true }); }
});
