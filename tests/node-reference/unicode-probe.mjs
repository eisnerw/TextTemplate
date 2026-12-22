import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';

// The optional C# dump is ordered by scalar, excluding the surrogate range.
const rows = process.argv[2] ? readFileSync(process.argv[2], 'utf8').split('\n') : null;
const operations = ['ToUpper', 'ToLower', 'IsStart', 'IsContinue'];
const counts = operations.map(() => 0);
const examples = [];
const hash = createHash('sha256');
const points = text => Array.from(text, c => 'U+' + c.codePointAt(0).toString(16).toUpperCase().padStart(4, '0')).join(' ');
let index = 0;
let differing = 0;
for (let code = 0; code <= 0x10ffff; code++) {
  if (code >= 0xd800 && code <= 0xdfff) continue;
  const text = String.fromCodePoint(code);
  const node = [text.toUpperCase(), text.toLowerCase(),
    /[$_\p{ID_Start}]/u.test(text) ? '1' : '0',
    /[$_\u200c\u200d\p{ID_Continue}]/u.test(text) ? '1' : '0'];
  if (!rows) {
    hash.update(node[0] + '|' + node[1] + '|' + node[2] + node[3] + '\n');
    continue;
  }
  const csharp = JSON.parse(rows[index++]);
  let changed = false;
  for (const [i, operation] of operations.entries()) {
    if (node[i] === csharp[i]) continue;
    changed = true;
    if (++counts[i] > 3) continue;
    const describe = value => i < 2 ? points(value) : String(value === '1');
    examples.push(`${points(text)} ${operation}: Node ${describe(node[i])}, C# ${describe(csharp[i])}`);
  }
  if (changed) differing++;
}

if (rows) {
  if (rows.length !== index + 1 || rows[index] !== '') throw new Error('Unexpected C# probe row count');
  console.log(`${differing} differing Unicode scalars. First three differences per operation:`);
  console.log(operations.map((name, i) => name + '=' + counts[i]).join(', '));
  console.log(examples.join('\n'));
} else {
  process.stdout.write(hash.digest('hex'));
}
