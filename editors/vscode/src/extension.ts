import * as fs from 'node:fs';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { LanguageClient, TransportKind, type LanguageClientOptions, type ServerOptions } from 'vscode-languageclient/node';

let client: LanguageClient | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<void> {
	const outputChannel = vscode.window.createOutputChannel('TextTemplate Language Server');
	context.subscriptions.push(
		outputChannel,
		vscode.commands.registerCommand('texttemplate.showLanguageServerOutput', () => outputChannel.show())
	);
	outputChannel.appendLine('TextTemplate extension activated. Starting the language server.');

	const serverModule = context.asAbsolutePath(path.join('server', 'dist', 'TextTemplate.LanguageServer.dll'));
	if (!fs.existsSync(serverModule)) {
		outputChannel.appendLine(`Language server DLL was not found at ${serverModule}`);
		void vscode.window.showErrorMessage('TextTemplate language server is not built. Run "npm run compile" in the extension folder.');
		return;
	}

	const serverOptions: ServerOptions = {
		run: { command: 'dotnet', args: [serverModule], transport: TransportKind.stdio },
		debug: { command: 'dotnet', args: [serverModule], transport: TransportKind.stdio }
	};
	const configuration = vscode.workspace.getConfiguration('texttemplate');
	const clientOptions: LanguageClientOptions = {
		outputChannel,
		middleware: {
			provideDefinition(document, position, token, next) {
				outputChannel.appendLine(`Go to Definition requested for ${document.uri.toString()} at line ${position.line + 1}, column ${position.character + 1}.`);
				return next(document, position, token);
			}
		},
		initializationOptions: {
			templateRoot: configuration.get<string>('root', ''),
			extensionMethods: configuration.get<string[]>('extensionMethods', [])
		},
		documentSelector: [
			{ scheme: 'file', language: 'texttemplate' },
			{ scheme: 'untitled', language: 'texttemplate' }
		]
	};

	client = new LanguageClient('texttemplate', 'TextTemplate Language Server', serverOptions, clientOptions);
	context.subscriptions.push(client);
	await client.start();
	outputChannel.appendLine('TextTemplate language server initialized.');
}

export async function deactivate(): Promise<void> {
	await client?.stop();
	client = undefined;
}
