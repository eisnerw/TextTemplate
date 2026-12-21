import { readSource } from './source-text.mjs';
import { mkdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { execFileSync, spawnSync } from 'node:child_process';
import ts from 'typescript';

const root = fileURLToPath(new URL('../../', import.meta.url));
const build = fileURLToPath(new URL('.build/', import.meta.url));
// Upstream eisnerw/texttemplate-editor revision preserved under reference/.
const sourceCommit = 'ccedefd87b012ff1173ee2f43323b6eb7c8bd268';
const output = path.join(build, 'src/main-generated/javascript');
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const jar = path.join(build, 'antlr-4.9.3-complete.jar');
const jarHash = 'afcd40946d3de4d81e28d7c88d467289e0587285d27adb172aecc5494a17df36';
// Honor explicit configuration; otherwise check PATH and this workspace's JDK.
const javaCandidates = process.env.JAVA ? [process.env.JAVA]
  : process.env.JAVA_HOME ? [path.join(process.env.JAVA_HOME, 'bin', 'java')]
  : ['java', '/usr/share/elasticsearch/jdk/bin/java'];
const java = javaCandidates.find(candidate => spawnSync(candidate, ['-version'], { stdio: 'ignore' }).status === 0);
if (!java) {
  console.error('Java is required to generate the Node reference parser. Set JAVA to a working java executable or JAVA_HOME to its JDK directory. Tried: ' + javaCandidates.join(', '));
  process.exit(1);
}
console.error('Using Java: ' + java);
await mkdir(output, { recursive: true });
await mkdir(path.join(build, 'grammar'), { recursive: true });
try { await readFile(jar); } catch (error) {
  if (error.code !== 'ENOENT') throw error;
  const response = await fetch('https://www.antlr.org/download/antlr-4.9.3-complete.jar');
  if (!response.ok) throw new Error('ANTLR download: ' + response.status);
  const bytes = Buffer.from(await response.arrayBuffer());
  if (sha256(bytes) !== jarHash) throw new Error('ANTLR download checksum mismatch');
  await writeFile(jar, bytes);
}
if (sha256(await readFile(jar)) !== jarHash) throw new Error('ANTLR checksum mismatch');
const sources = {};
for (const name of ['TextTemplateLexer.g4', 'TextTemplateParser.g4']) {
  const source = path.join(root, 'reference/grammar', name);
  const text = await readSource(source);
  sources['reference/grammar/' + name] = sha256(text);
  await writeFile(path.join(build, 'grammar', name), text);
}
execFileSync(java, ['-jar', jar, '-Dlanguage=JavaScript',
  '-no-listener', '-visitor', '-o', output, 'TextTemplateLexer.g4', 'TextTemplateParser.g4'],
{ cwd: path.join(build, 'grammar'), stdio: 'inherit' });
for (const [name, source] of [
  ['TextTemplateInterpreter', path.join(root, 'reference/typescript/TextTemplateInterpreter.ts')],
  ['Externals', path.join(root, 'reference/typescript/Externals.ts')],
]) {
  const text = await readSource(source);
  sources[name] = sha256(text);
  const result = ts.transpileModule(text, {
    fileName: name + '.ts',
    compilerOptions: { target: ts.ScriptTarget.ES2016, module: ts.ModuleKind.ESNext },
    reportDiagnostics: true,
  });
  if (result.diagnostics?.length) throw new Error(ts.formatDiagnosticsWithColorAndContext(result.diagnostics, {
    getCanonicalFileName: f => f, getCurrentDirectory: () => root, getNewLine: () => '\n',
  }));
  await writeFile(path.join(output, name + '.js'), result.outputText);
}
for (const name of ['data', 'templates', 'subtemplates']) {
  sources['reference/fixtures/' + name + '.json'] = sha256(await readSource(path.join(root, 'reference/fixtures', name + '.json')));
}
await copyFile(path.join(root, 'reference/LICENSE.txt'), path.join(build, 'LICENSE.legacy.txt'));
await writeFile(path.join(build, 'provenance.json'), JSON.stringify({
  sourceCommit,
  sources, antlrGenerator: '4.9.3', antlrRuntime: '4.11.0', moment: '2.29.4', typescript: ts.version,
}, null, 2) + '\n');
console.error('Built unchanged legacy interpreter and grammar in tools/node-reference/.build');
