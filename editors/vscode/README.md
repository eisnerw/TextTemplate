# TextTemplate for VS Code

This extension provides basic TextTemplate language support for `.template`
files. It associates the file type, applies lexical syntax coloring, and starts
the C# language server to report parser errors in open and edited documents.
F12 navigates from a subtemplate reference to its local definition or shared
subtemplate file.
Multiline subtemplate sections, local subtemplate definitions, and inline
templates can be folded.

The language server reuses `TextTemplate.Compiler` and parses the unsaved buffer
provided by VS Code. It detects a template root by finding sibling `templates/`
and `subtemplates/` directories under the workspace, including nested layouts
such as `reference/templates/`. Diagnostics appear as editor markers and in the
Problems panel.

### Template root

Use **TextTemplate: Root** in Settings or set `texttemplate.root` in
`.vscode/settings.json` to the directory containing both `templates/` and
`subtemplates/`. For example, from this repository's workspace:

```json
{
  "texttemplate.root": "reference"
}
```

Relative paths start at the workspace folder (the first folder in a multi-root
workspace). Absolute paths can point outside the workspace and work when opening
a file without a workspace. Leave the setting blank to discover the root from
the open file's parent directories within the workspace. Reload the VS Code
window after changing the setting.

F12 resolves local definitions in the current file before matching shared files
by filename. Nested local scopes are searched from the nearest scope outward.
When multiple definitions remain possible, VS Code receives all candidate
locations rather than an arbitrary choice. Open buffers override on-disk text
for navigation and diagnostics.

A literal `@Include('#name')` makes that unit's exported subtemplates available
inside the annotated expression and in subtemplates it calls. F12 on the
include name opens its definition, and F12 on an imported name opens the
definition inside the include. Names following a leading `Subtemplates:`
marker inside an include are indexed as definitions. Runtime-computed include
targets cannot be resolved by the static index.

### Method highlighting and diagnostics

Recognized calls such as `.Replace(...)`, `.Matches(...)`, `.Case(...)`,
`.ToLower()`, and `.Compose()` receive built-in function highlighting. Extension
calls receive function highlighting. Exact colors depend on the active theme.
Method names are case sensitive. Unknown names get an error under the method
name, so `.Match(...)` and `.tolower()` are flagged. Calls of the form
`.#name(...)` use subtemplate lookup unless an extension registers that name.

The server reads literal `AddMethod("name", ...)` and
`AddAnnotation("@name", ...)` calls in
`TemplateExtensionRegistration.Configure` in `Extensions/ExtensionRegistration.cs`.
It looks in the workspace folder, the detected template root, and that root's
parent. It reads the C# source without compiling or executing it. Extension
source edits are picked up the next time a template is checked or recolored.

For registrations in other locations, registrations that use computed names, or
calls that add a method through a helper, list the exact template names in
`.vscode/settings.json` and reload the window:

```json
{
  "texttemplate.extensionMethods": ["Surround", "#FormatItem", "@Initialize"]
}
```

### IntelliSense

Type a dot inside an expression or press Ctrl+Space after a partial method name
to see built-in and registered extension names. Type `@` after a dot to narrow
the list to annotations. Type `#` in a direct reference such as `{#…}` or after a
dot such as `value.#…` to suggest named subtemplates in scope. After a dot,
`#` also suggests matching registered extension methods. Choosing a method
suggestion completes its name. Type the parentheses to call it.

Hover over a built-in method to see its signature and a description. After
typing `(` or a comma, signature help highlights the current built-in
argument. Extension hovers identify the registered name. The available C#
registration and settings data describe extension names only.

## Requirements

- VS Code 1.90 or later
- Node.js 20 or later and npm
- .NET 10 SDK to build the language server
- .NET 10 runtime to run the installed extension

## Build and run from source

From this directory (`editors/vscode`):

```sh
npm ci
npm run compile
```

Open this directory in VS Code and press **F5**. The extension development host
will load the extension and launch the language server over standard input and
output. Open a `.template` file; syntax errors are reported as you edit.

The C# language server project is at
`src/TextTemplate.LanguageServer` and references the handwritten parser in
`src/TextTemplate.Compiler`.

## Package and install

Build a VS Code extension package:

```sh
npm ci
npm run package:vsix
```

This publishes the framework-dependent language server into `server/dist/`
inside the package. Install the generated `.vsix` from the VS Code Extensions
view using **Install from VSIX...**. The installed machine needs the .NET 10
runtime available as `dotnet` on `PATH`.

To install from a terminal when the `code` command is available:

```sh
code --install-extension texttemplate-0.1.0.vsix
```

To refresh an earlier local installation, package again and install the new
`texttemplate-0.1.0.vsix` from the Extensions view. Reload the VS Code window
when prompted.

The current publisher is a local-development placeholder. Set the intended
publisher before publishing to the Visual Studio Marketplace.

## MVP boundary

The language server supports initialization, full-document synchronization,
syntax and method diagnostics, semantic method coloring, IntelliSense, clearing diagnostics when
a document closes, F12 definition
requests, and parser-based folding ranges for multiline sections, definitions,
and inline templates. It does not execute templates. A later Preview command can
invoke generation and run the generated C# separately from this editor-language
service.

Run the server protocol smoke test with:

```sh
npm run test:server
```
