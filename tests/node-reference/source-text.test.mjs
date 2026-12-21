import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { sourceText } from '../../tools/node-reference/source-text.mjs';

test('UTF-8 BOM and CRLF transfers preserve the pinned reference text', () => {
  const original = readFileSync(new URL('../../reference/typescript/Externals.ts', import.meta.url));
  const lf = sourceText(original);
  for (const bom of ['', '\uFEFF']) {
    for (const newline of ['\n', '\r\n']) {
      assert.equal(sourceText(Buffer.from(bom + lf.replaceAll('\n', newline))), lf);
    }
  }
});

test('source normalization preserves significant whitespace and rejects invalid UTF-8', () => {
  const text = ' \tCafé\rX\n\uFEFF\\r\\n ';
  assert.equal(sourceText(Buffer.from(text)), text);
  assert.equal(sourceText(Buffer.from(text + '\r\n')), text + '\n');
  assert.throws(() => sourceText(Buffer.from([0xff])), TypeError);
});
