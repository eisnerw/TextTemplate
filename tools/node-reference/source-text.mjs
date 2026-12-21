import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { readFileSync } from 'node:fs';

// Only for transferred UTF-8 source files and LF-based fixtures. Never apply
// to rendered output, binary downloads, or strings supplied by the caller.
export function sourceText(bytes) {
  return new TextDecoder('utf-8', { fatal: true }).decode(bytes).replaceAll('\r\n', '\n');
}

export async function readSource(file) {
  return sourceText(await readFile(file));
}

export function readSourceSync(file) {
  return sourceText(readFileSync(file));
}

export function sourceHash(file) {
  return createHash('sha256').update(readSourceSync(file)).digest('hex');
}
