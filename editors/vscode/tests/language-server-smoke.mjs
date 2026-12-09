import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rm, writeFile } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const extensionRoot = process.cwd();
const serverPath = path.join(extensionRoot, 'server', 'dist', 'TextTemplate.LanguageServer.dll');
const workspaceRoot = await mkdtemp(path.join(os.tmpdir(), 'texttemplate-lsp-'));
const templateRoot = path.join(workspaceRoot, 'reference');
const configuredRoot = process.argv.includes('--configured-root');
const openedFolder = configuredRoot ? path.join(workspaceRoot, 'project') : workspaceRoot;
await mkdir(openedFolder, { recursive: true });
await mkdir(path.join(templateRoot, 'templates'), { recursive: true });
await mkdir(path.join(templateRoot, 'subtemplates'), { recursive: true });
await writeFile(path.join(templateRoot, 'subtemplates', 'sharedPet.template'), '[Shared pet]');
await mkdir(path.join(openedFolder, 'Extensions'));
await writeFile(path.join(openedFolder, 'Extensions', 'ExtensionRegistration.cs'), `
public static partial class TemplateExtensionRegistration
{
    static partial void Configure(TemplateExtensions extensions)
    {
        // extensions.AddMethod("CommentedOut", Invoke);
        extensions.AddMethod(@"Registered", Invoke)
            .AddMethod(method: Invoke, name: "#ExtensionSubtemplate")
            .AddValueFunction("ValueOnly", Lookup);
    }
}
`);
const processHandle = spawn('dotnet', [serverPath], { stdio: ['pipe', 'pipe', 'pipe'] });
let stdout = Buffer.alloc(0);
let stderr = '';
const queuedMessages = [];
const pendingReaders = [];

processHandle.stderr.setEncoding('utf8');
processHandle.stderr.on('data', chunk => { stderr += chunk; });
processHandle.stdout.on('data', chunk => {
	stdout = Buffer.concat([stdout, chunk]);
	try {
		readMessages();
	} catch (error) {
		for (const reader of pendingReaders.splice(0)) {
			clearTimeout(reader.timer);
			reader.reject(error);
		}
	}
});

function readMessages() {
	while (true) {
		const separator = stdout.indexOf('\r\n\r\n');
		if (separator < 0) return;
		const header = stdout.subarray(0, separator).toString('ascii');
		const length = Number(header.match(/Content-Length:\s*(\d+)/i)?.[1]);
		if (!Number.isInteger(length)) throw new Error(`Invalid LSP header: ${header}`);
		const bodyStart = separator + 4;
		if (stdout.length < bodyStart + length) return;
		const message = JSON.parse(stdout.subarray(bodyStart, bodyStart + length).toString('utf8'));
		stdout = stdout.subarray(bodyStart + length);
		const reader = pendingReaders.shift();
		if (reader) {
			clearTimeout(reader.timer);
			reader.resolve(message);
		} else {
			queuedMessages.push(message);
		}
	}
}

function nextMessage() {
	if (queuedMessages.length) return Promise.resolve(queuedMessages.shift());
	return new Promise((resolve, reject) => {
		const reader = { resolve, reject, timer: undefined };
		reader.timer = setTimeout(() => {
			const index = pendingReaders.indexOf(reader);
			if (index >= 0) pendingReaders.splice(index, 1);
			reject(new Error(`Timed out waiting for language server output. stderr: ${stderr}`));
		}, 5000);
		pendingReaders.push(reader);
	});
}

function send(message) {
	const body = Buffer.from(JSON.stringify(message), 'utf8');
	const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, 'ascii');
	processHandle.stdin.write(Buffer.concat([header, body]));
}

try {
	send({
		jsonrpc: '2.0', id: 1, method: 'initialize',
		params: {
			rootUri: pathToFileURL(openedFolder).href,
			initializationOptions: {
				templateRoot: configuredRoot ? path.relative(openedFolder, templateRoot) : '',
				extensionMethods: ['FromSettings']
			}
		}
	});
	const initialized = await nextMessage();
	assert.equal(initialized.id, 1);
	assert.deepEqual(initialized.result.capabilities.textDocumentSync, { openClose: true, change: 1 });
	assert.equal(initialized.result.capabilities.definitionProvider, true);
	assert.equal(initialized.result.capabilities.foldingRangeProvider, true);
	send({ jsonrpc: '2.0', method: 'initialized', params: {} });

	const documentUri = pathToFileURL(path.join(templateRoot, 'templates', 'sample.template')).href
		.replace(/^(file:\/\/\/[a-z]):(?=\/)/i, '$1%3A');
	send({
		jsonrpc: '2.0',
		method: 'textDocument/didOpen',
		params: { textDocument: { uri: documentUri, languageId: 'texttemplate', version: 1, text: 'Hello {name' } }
	});
	const invalidResult = await nextMessage();
	assert.equal(invalidResult.method, 'textDocument/publishDiagnostics');
	assert.equal(invalidResult.params.uri, documentUri);
	assert.equal(invalidResult.params.diagnostics.length, 1);
	assert.equal(invalidResult.params.diagnostics[0].source, 'TextTemplate');
	assert.match(invalidResult.params.diagnostics[0].message, /Expected RBRACE/);

	const validTemplate = 'Call {#sharedPet} and {#localPet}\nSubtemplates:\n{#localPet:[\nLocal\npet\n]\n}';
	send({
		jsonrpc: '2.0',
		method: 'textDocument/didChange',
		params: {
			textDocument: { uri: documentUri, version: 2 },
			contentChanges: [{ text: validTemplate.replace('#sharedPet', '#missingPet') }]
		}
	});
	const unresolvedResult = await nextMessage();
	assert.equal(unresolvedResult.method, 'textDocument/publishDiagnostics');
	assert.equal(unresolvedResult.params.diagnostics.length, 1);
	assert.equal(unresolvedResult.params.diagnostics[0].severity, 1);
	assert.equal(unresolvedResult.params.diagnostics[0].message, "Subtemplate '#missingPet' was not found.");
	assert.deepEqual(unresolvedResult.params.diagnostics[0].range.start, { line: 0, character: 6 });

	send({
		jsonrpc: '2.0',
		method: 'textDocument/didChange',
		params: { textDocument: { uri: documentUri, version: 3 }, contentChanges: [{ text: validTemplate }] }
	});
	const validResult = await nextMessage();
	assert.equal(validResult.params.diagnostics.length, 0);

	send({
		jsonrpc: '2.0',
		id: 3,
		method: 'textDocument/definition',
		params: { textDocument: { uri: documentUri }, position: { line: 0, character: 9 } }
	});
	const sharedDefinition = await nextMessage();
	assert.equal(sharedDefinition.id, 3);
	assert.equal(sharedDefinition.result.length, 1);
	assert.equal(sharedDefinition.result[0].uri, pathToFileURL(path.join(templateRoot, 'subtemplates', 'sharedPet.template')).href);

	const localNameOffset = validTemplate.indexOf('#localPet') + 3;
	send({
		jsonrpc: '2.0',
		id: 4,
		method: 'textDocument/definition',
		params: { textDocument: { uri: documentUri }, position: { line: 0, character: localNameOffset } }
	});
	const localDefinition = await nextMessage();
	assert.equal(localDefinition.id, 4);
	assert.equal(localDefinition.result.length, 1);
	assert.equal(localDefinition.result[0].uri, documentUri);
	assert.equal(localDefinition.result[0].range.start.line, 2);
	assert.equal(localDefinition.result[0].range.start.character, 1);

	send({
		jsonrpc: '2.0',
		id: 5,
		method: 'textDocument/foldingRange',
		params: { textDocument: { uri: documentUri } }
	});
	const foldingResult = await nextMessage();
	assert.equal(foldingResult.id, 5);
	assert.ok(foldingResult.result.length >= 3);
	assert.ok(foldingResult.result.every(range => range.kind === 'region' && range.endLine > range.startLine));
	assert.ok(foldingResult.result.some(range => range.startLine === 0 && range.endLine === 6));
	assert.ok(foldingResult.result.some(range => range.startLine === 2 && range.endLine === 6));
	assert.ok(foldingResult.result.some(range => range.startLine === 2 && range.endLine === 5));

	const methodLines = [
		'😀 literal .Ignored() {name.Replace("a", "b").ToLower()}',
		'\t{name.Registered().FromSettings().#ExtensionSubtemplate()} {name.#sharedPet()}',
		'{name.Matches(/.RegexText()/)} {name.Match(/a/)} {name.tolower()}',
		'{name.CommentedOut()} {name.ValueOnly()} {"literal .StringText()"}',
		'{[Hi].@MissingValue("")}'
	];
	send({
		jsonrpc: '2.0',
		method: 'textDocument/didChange',
		params: { textDocument: { uri: documentUri, version: 4 }, contentChanges: [{ text: methodLines.join('\r\n') }] }
	});
	const methodDiagnostics = await nextMessage();
	assert.equal(methodDiagnostics.method, 'textDocument/publishDiagnostics');
	assert.deepEqual(methodDiagnostics.params.diagnostics.map(({ severity, message, range }) => {
		assert.equal(severity, 1);
		assert.equal(range.end.line, range.start.line);
		return [message, methodLines[range.start.line].slice(range.start.character, range.end.character)];
	}), ['Match', 'tolower', 'CommentedOut', 'ValueOnly'].map(name => [`Unknown TextTemplate method '${name}'.`, name]));

	send({
		jsonrpc: '2.0',
		id: 6,
		method: 'textDocument/semanticTokens/full',
		params: { textDocument: { uri: documentUri } }
	});
	const methodTokens = await nextMessage();
	assert.equal(methodTokens.id, 6);
	assert.deepEqual(initialized.result.capabilities.semanticTokensProvider, {
		legend: { tokenTypes: ['function'], tokenModifiers: ['defaultLibrary'] },
		full: true
	});
	const decoded = [];
	let line = 0;
	let start = 0;
	const data = methodTokens.result.data;
	for (let index = 0; index < data.length; index += 5) {
		const [deltaLine, deltaStart, length, type, modifiers] = data.slice(index, index + 5);
		line += deltaLine;
		start = deltaLine === 0 ? start + deltaStart : deltaStart;
		assert.equal(type, 0);
		decoded.push([methodLines[line].slice(start, start + length), modifiers]);
	}
	assert.deepEqual(decoded, [
		['Replace', 1], ['ToLower', 1], ['Registered', 0], ['FromSettings', 0],
		['#ExtensionSubtemplate', 0], ['Matches', 1], ['@MissingValue', 1]
	]);

	send({ jsonrpc: '2.0', id: 2, method: 'shutdown', params: null });
	assert.equal((await nextMessage()).id, 2);
	send({ jsonrpc: '2.0', method: 'exit', params: null });
	const exitCode = await new Promise((resolve, reject) => {
		processHandle.once('error', reject);
		processHandle.once('exit', resolve);
	});
	assert.equal(exitCode, 0, stderr);
	console.log('Language-server smoke test passed.');
} finally {
	if (processHandle.exitCode === null) processHandle.kill();
	await rm(workspaceRoot, { recursive: true, force: true });
}
