import assert from 'node:assert/strict';
import { copyFile, mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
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
const repositoryReference = path.resolve(extensionRoot, '../../reference');
for (const name of ['templates/simplelist.template', 'subtemplates/doInclude.template', 'subtemplates/xformatPet.template']) {
	await copyFile(path.join(repositoryReference, name), path.join(templateRoot, name));
}

await mkdir(path.join(openedFolder, 'Extensions'));
await writeFile(path.join(openedFolder, 'Extensions', 'ExtensionRegistration.cs'), `
public static partial class TemplateExtensionRegistration
{
    static partial void Configure(TemplateExtensions extensions)
    {
        // extensions.AddMethod("CommentedOut", Invoke);
        extensions.AddMethod(@"Registered", Invoke)
            .AddMethod(method: Invoke, name: "#ExtensionSubtemplate")
            .AddAnnotation("@RegisteredAnnotation", Initialize)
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
				extensionMethods: ['FromSettings', '@Initialize']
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

	assert.deepEqual(initialized.result.capabilities.completionProvider.triggerCharacters, ['.', '@', '#']);
	assert.equal(initialized.result.capabilities.hoverProvider, true);
	assert.deepEqual(initialized.result.capabilities.signatureHelpProvider.triggerCharacters, ['(', ',']);

	const methodLines = [
		'😀 literal .Ignored() {name.Replace("a", "b").ToLower()}',
		'\t{name.Registered().FromSettings().#ExtensionSubtemplate()} {name.#sharedPet()}',
		'{name.Matches(/.RegexText()/)} {name.Match(/a/)} {name.tolower()}',
		'{name.CommentedOut()} {name.ValueOnly()} {"literal .StringText()"}',
		'{[Hi].@MissingValue("").@Initialize().@RegisteredAnnotation().@Intialize()}'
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
	}), ['Match', 'tolower', 'CommentedOut', 'ValueOnly', '@Intialize'].map(name => [`Unknown TextTemplate method '${name}'.`, name]));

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
		['#ExtensionSubtemplate', 0], ['Matches', 1], ['@MissingValue', 1],
		['@Initialize', 0], ['@RegisteredAnnotation', 0]
	]);

	async function methodRequest(method, line, character) {
		send({
			jsonrpc: '2.0', id: 8, method: 'textDocument/' + method,
			params: { textDocument: { uri: documentUri }, position: { line, character } }
		});
		const reply = await nextMessage();
		assert.equal(reply.id, 8);
		return reply.result;
	}

	const overwrite = await methodRequest('completion', 0, methodLines[0].indexOf('Replace') + 3);
	assert.deepEqual(overwrite.map(item => item.label), ['Replace']);
	assert.deepEqual(overwrite[0].textEdit, {
		range: {
			start: { line: 0, character: methodLines[0].indexOf('Replace') },
			end: { line: 0, character: methodLines[0].indexOf('Replace') + 'Replace'.length }
		},
		newText: 'Replace'
	});

	async function assertSuggestions(line, name) {
		const position = methodLines[line].indexOf(name);
		const suggestions = await methodRequest('completion', line, position + name.length);
		assert.ok(suggestions.some(item => item.label === name), name);
	}
	await assertSuggestions(1, 'Registered');
	await assertSuggestions(1, 'FromSettings');
	await assertSuggestions(1, '#ExtensionSubtemplate');
	await assertSuggestions(4, '@Initialize');
	await assertSuggestions(4, '@RegisteredAnnotation');
	assert.equal(await methodRequest('completion', 0, methodLines[0].indexOf('Ignored') + 2), null);
	assert.equal(await methodRequest('completion', 3, methodLines[3].indexOf('StringText') + 2), null);

	const replaceHover = await methodRequest('hover', 0, methodLines[0].indexOf('Replace') + 1);
	assert.match(replaceHover.contents.value, /^Replace\(pattern, replacement\)/);
	const annotationHover = await methodRequest('hover', 4, methodLines[4].indexOf('@Initialize') + 1);
	assert.equal(annotationHover.contents.value, 'Extension annotation @Initialize');
	const replaceSignature = await methodRequest('signatureHelp', 0, methodLines[0].indexOf('"b"'));
	assert.equal(replaceSignature.activeParameter, 1);
	assert.deepEqual(replaceSignature.signatures[0].parameters, [{ label: 'pattern' }, { label: 'replacement' }]);

	const editingLines = [
		'{name.Case("one,two", name.Replace("a","b"), "fallback")}',
		'{name.'
	];
	send({
		jsonrpc: '2.0', method: 'textDocument/didChange',
		params: { textDocument: { uri: documentUri, version: 5 }, contentChanges: [{ text: editingLines.join('\r\n') }] }
	});
	assert.equal((await nextMessage()).method, 'textDocument/publishDiagnostics');
	const caseSignature = await methodRequest('signatureHelp', 0, editingLines[0].indexOf('"fallback"'));
	assert.equal(caseSignature.activeParameter, 2);
	assert.match(caseSignature.signatures[0].label, /^Case\(/);
	const nestedSignature = await methodRequest('signatureHelp', 0, editingLines[0].indexOf('"b"'));
	assert.equal(nestedSignature.activeParameter, 1);
	assert.match(nestedSignature.signatures[0].label, /^Replace\(/);
	const afterDot = await methodRequest('completion', 1, editingLines[1].length);
	assert.ok(afterDot.some(item => item.label === 'ToLower'));

	const subtemplateLines = [
		'{#} {name.#} {#localOld} {"#literal"} plain #text /* {comment.} {#hidden} */',
		'Subtemplates:',
		'{#localPet:[Local pet]}'
	];
	send({
		jsonrpc: '2.0', method: 'textDocument/didChange',
		params: { textDocument: { uri: documentUri, version: 6 }, contentChanges: [{ text: subtemplateLines[0] }] }
	});
	assert.equal((await nextMessage()).method, 'textDocument/publishDiagnostics');
	for (const marker of ['{#', 'name.#']) {
		const position = subtemplateLines[0].indexOf(marker) + marker.length;
		const suggestions = await methodRequest('completion', 0, position);
		assert.ok(suggestions.some(item => item.label === '#sharedPet'));
	}
	for (const literal of ['#literal', '#text', '#hidden']) {
		assert.equal(await methodRequest('completion', 0, subtemplateLines[0].indexOf(literal) + 1), null);
	}
	assert.equal(await methodRequest('completion', 0, subtemplateLines[0].indexOf('comment.') + 'comment.'.length), null);

	const scopedLines = ['{#localOld} {name.#sharedPet()} {bad.}', ...subtemplateLines.slice(1)];
	send({
		jsonrpc: '2.0', method: 'textDocument/didChange',
		params: { textDocument: { uri: documentUri, version: 7 }, contentChanges: [{ text: scopedLines.join('\r\n') }] }
	});
	assert.equal((await nextMessage()).method, 'textDocument/publishDiagnostics');
	const localSuggestions = await methodRequest('completion', 0, '{#local'.length);
	assert.deepEqual(localSuggestions.map(item => item.label), ['#localPet']);
	assert.deepEqual(localSuggestions[0].textEdit, {
		range: { start: { line: 0, character: 1 }, end: { line: 0, character: '{#localOld'.length } },
		newText: '#localPet'
	});

	// Exercise the real include pack and the shared template that uses its export.
	const packUri = pathToFileURL(path.join(templateRoot, 'subtemplates', 'doInclude.template')).href;
	const dependentUri = pathToFileURL(path.join(templateRoot, 'subtemplates', 'xformatPet.template')).href;
	const pack = await readFile(path.join(templateRoot, 'subtemplates', 'doInclude.template'), 'utf8');
	async function openTemplate(uri, text) {
		send({
			jsonrpc: '2.0', method: 'textDocument/didOpen',
			params: { textDocument: { uri, languageId: 'texttemplate', version: 1, text } }
		});
		const result = await nextMessage();
		assert.equal(result.params.uri, uri);
		return result.params.diagnostics;
	}

	async function goToDefinition(uri, line, character) {
		send({
			jsonrpc: '2.0', id: 7, method: 'textDocument/definition',
			params: { textDocument: { uri }, position: { line, character } }
		});
		const response = await nextMessage();
		assert.equal(response.id, 7);
		return response.result;
	}

	assert.deepEqual(await openTemplate(packUri, pack), []);
	assert.deepEqual(await goToDefinition(packUri, 2, 2), []);
	const dependent = await readFile(path.join(templateRoot, 'subtemplates', 'xformatPet.template'), 'utf8');
	assert.deepEqual(await openTemplate(dependentUri, dependent), []);
	const exportLocation = [{
		uri: packUri,
		range: { start: { line: 2, character: 1 }, end: { line: 2, character: 3 } }
	}];
	assert.deepEqual(await goToDefinition(dependentUri, 0, dependent.indexOf('#a') + 1), exportLocation);

	const includeUse = "{[{#a}].@Include('#doInclude')} {#a} {#missing}";
	const scopeUri = pathToFileURL(path.join(templateRoot, 'templates', 'scope.template')).href;
	const scopeDiagnostics = await openTemplate(scopeUri, includeUse);
	assert.deepEqual(scopeDiagnostics.map(({ message }) => message), [
		"Subtemplate '#a' was not found.", "Subtemplate '#missing' was not found."
	]);
	assert.deepEqual(await goToDefinition(scopeUri, 0, includeUse.indexOf('#a') + 1), exportLocation);
	const includeLocation = await goToDefinition(scopeUri, 0, includeUse.indexOf('#doInclude') + 1);
	assert.equal(includeLocation[0].uri, packUri);
	assert.deepEqual(await goToDefinition(scopeUri, 0, includeUse.lastIndexOf('#a') + 1), []);

	const shadow = "{[{#a}].@Include('#localPack')} {#a}\nSubtemplates:\n{#a:[Outer]}\n{#localPack:[\nSubtemplates:\n{#a:[Inner]}\n]}";
	const shadowUri = pathToFileURL(path.join(templateRoot, 'templates', 'shadow.template')).href;
	assert.deepEqual(await openTemplate(shadowUri, shadow), []);
	assert.equal((await goToDefinition(shadowUri, 0, shadow.indexOf('#a') + 1))[0].range.start.line, 5);
	assert.equal((await goToDefinition(shadowUri, 0, shadow.split('\n')[0].lastIndexOf('#a') + 1))[0].range.start.line, 2);

	const simpleListUri = pathToFileURL(path.join(templateRoot, 'templates', 'simplelist.template')).href;
	const simpleList = await readFile(path.join(templateRoot, 'templates', 'simplelist.template'), 'utf8');
	assert.deepEqual(await openTemplate(simpleListUri, simpleList), []);

	for (const updatedPack of [pack.replace('#a:', '#renamed:'), pack]) {
		send({
			jsonrpc: '2.0', method: 'textDocument/didChange',
			params: { textDocument: { uri: packUri }, contentChanges: [{ text: updatedPack }] }
		});
		const refreshed = new Map();
		for (let index = 0; index < 6; index++) {
			const result = await nextMessage();
			assert.equal(result.method, 'textDocument/publishDiagnostics');
			refreshed.set(result.params.uri, result.params.diagnostics.map(({ message }) => message));
		}
		assert.deepEqual(refreshed.get(packUri), []);
		assert.deepEqual(refreshed.get(dependentUri), updatedPack === pack ? [] : ["Subtemplate '#a' was not found."]);
	}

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
