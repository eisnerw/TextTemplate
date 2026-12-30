# TextTemplate — Design and Implementation Plan

## 1. Purpose

TextTemplate is an existing template language whose scripts must continue to work unchanged. This project replaces runtime interpretation with a **source generator** that produces ordinary C# code. The generated code must accept equivalent input data and produce the **same output** as the established TextTemplate evaluator across a broad corpus of scripts and data.

The initial goal is **compatibility, not language redesign**. Future changes to grammar and semantics may be considered after a dependable A/B test suite exists.

The [approved compatibility exceptions](COMPLETION.md#approved-compatibility-exceptions) cover transitive include visibility, C# value contexts, default data rendering and structural equality.

### C# value contexts

For an explicit context such as `{v:[...]}`, the generated field read preserves
empty strings and arrays. A missing key selects the fallback. A present null,
number, boolean or ordinary string enters a child context with its value at `_`.
JSON object and array strings and resource references still resolve first.
The context inherits annotations and local definitions. The parent remains
available through `^` and the caller resumes unchanged after the body.

Objects retain their properties. Nonempty arrays consisting entirely of records
retain implicit iteration and the existing singleton behavior. Other input
arrays, including empty and mixed arrays, enter a single collection context.
The binding `_` retains the array, so `_.Count()` counts its elements. Opening
`_` as a context iterates the elements. Each scalar becomes a value context,
each record keeps its fields, and an item can reach the collection via `^`
and its owner via `^.^`. Inspecting the collection as JSON omits synthetic
element wrappers and parent links.

The same normalization applies to initial JSON data and resolved resources.
Ordinary reads and list method receivers retain their existing rules. A rendered
list is already content. It does not introduce a new scalar context.
The grammar and the reference interpreter remain unchanged.

### Default data rendering

The [rendering rules](README.md#rendering-data-in-generated-c) apply at the
output boundary. Output reads preserve array shape even for zero or one element.
Ordinary method receivers retain legacy lookup rules. Explicitly rendered
sequences retain their layout, including when passed as context input.
The serializer traverses stored values and ordered data fields only. It omits
parent links, unwraps synthetic value contexts and retains real `_` fields.
Rendering fails on unsupported or cyclic data. Debugger inspection can instead
provide an explanatory fallback or preview already evaluated content.

The no-argument `.ToJson()` on a data value serializes the value itself. Node
sometimes returns a dictionary keyed by the original expression. C# keeps
expressions in comments only. Calls on inline or named templates that would
expose original template source remain outside this implementation.

### Structural equality

For `=`, `==` and `!=`, field lookups retain JSON arrays and objects intact.
This preserves empty and singleton arrays and the native types of nested values.
Computed data uses the same data-only projection as `.ToJson()`, excluding
parent links and runtime state. `JsonElement.DeepEquals` compares the values
recursively, ignoring object key order and preserving array order. A structured
value differs from a scalar, null or a missing field. Existing scalar comparisons
and ordering operators are unchanged.

## 2. Existing source material

The preserved original repository is `../texttemplate-editor` (`https://github.com/eisnerw/texttemplate-editor`). Useful paths include:

| Reference | Path |
| --- | --- |
| Lexer grammar | `src/main/antlr/TextTemplateLexer.g4` |
| Parser grammar | `src/main/antlr/TextTemplateParser.g4` |
| TypeScript interpreter | `src/main/typescript/TextTemplateInterpreter.ts` |
| Parser integration | `src/main/typescript/ParserFacade.ts` |
| Data fixtures | `nodeserver/data.json` |
| Template fixtures | `nodeserver/templates.json` |
| Subtemplate fixtures | `nodeserver/subtemplates.json` |
| Existing parser tests | `src/test/javascript/` |

Develop the new C# implementation directly from the **existing TypeScript interpreter and helper code**, including `Externals.ts`. Translate the algorithms needed for generated template logic and emitted helpers, validating their behavior against the Node.js reference runner. Legacy C# source recovery, a `legacy-csharp/` directory, and a `TextTemplate.Legacy` project are not part of the plan.

Treat the original TypeScript sources and grammar as a fixed reference snapshot. Record the source commit, but do not create synchronization machinery.

## 3. Functional contract

Given a template script `T`, subtemplate definitions `S`, and input data `D`, the new compiler generates C# sources `G(T, S)`; compiling and executing those sources with `D` should produce the same observable result as the unchanged TypeScript evaluator:

```text
TypeScriptEvaluate(T, S, D) == Execute(CompileCSharp(Generate(T, S)), D)
```

Equality initially means **exact output characters**, including indentation, spaces, tabs, line endings, punctuation, and numbering. Valid-script behavior is the initial compatibility requirement. For malformed input, report a reasonable diagnostic with its original source location and stop publication; ANTLR error wording and recovery need not be reproduced. Early releases use texttemplate-editor as the template design studio.

The **authoritative A-side evaluator is the original TypeScript interpreter running under Node.js**. The A/B harness must record its source revision, inputs, and execution context so that comparisons remain reproducible. Preserve JavaScript behavior explicitly where C# defaults differ, including truthiness, missing/null values, coercion, ordering, and formatting.

## 4. Source-generation boundary

### Build time

1. Parse existing TextTemplate scripts using a handwritten C# lexer and parser, with the unchanged ANTLR grammar as the syntax specification. ANTLR remains a test oracle, not a C# runtime dependency.
2. Translate the TypeScript implementation’s observed semantics into template-specific C# expressions/statements and supporting types.
3. Emit readable, deterministic C# source files and any necessary helper source.

### Runtime

The compiled generated program:

- receives the input data and necessary context;
- evaluates compiled template-specific logic;
- builds structured composition results as required;
- renders the final text;
- **does not depend on any TextTemplate project DLL** and does not re-parse TextTemplate scripts.

Normal .NET library dependencies are permitted; any external runtime dependency should be deliberate, documented, and minimal. The default design is to **emit helper source code**, not require a TextTemplate runtime NuGet package.

## 5. Semantics that must be preserved

These areas are known to be important, but their precise algorithms must be verified against the reference:

- Context selection and contextual evaluation (including context changes within a template).
- Embedded expressions, method invocation, and method chaining.
- Predicates, logical operations, relational operations, conditional expansion and arrows.
- Named and inline subtemplates, including subtemplate invocation and scoping.
- Special `@` annotation functions; **scope and execution precedence relative to ordinary methods matter**.
- Hierarchical **tab-based indentation**, line breaks, bulleting, numbering, and formatting.
- Non-streaming composition: intermediate structured fragments/tree may be necessary before final rendering.
- Escaping, empty/missing/null values, conversion, ordering, and error reporting.

Do not optimize away observable behavior. Where the legacy interpreter appears inconsistent, capture the actual result with a regression test before proposing a correction.

## 6. Suggested project layout

```text
TextTemplate/
├── AGENTS.md
├── DESIGN.md
├── src/
│   ├── TextTemplate.Compiler/   # parser integration, semantic analysis, C# emitter
│   └── TextTemplate.Core/       # development-time abstractions/composition prototypes
├── tests/
│   └── TextTemplate.Tests/      # fixtures and A/B harness
└── reference/
    ├── grammar/                # versioned copies of original grammars
    ├── fixtures/               # input/templates/subtemplates
    └── typescript/             # unchanged reference interpreter and host sources
```

This is an initial organization, not a mandate for unnecessary abstractions. **TextTemplate.Core may inform helper implementations, but generated applications must compile without referencing it.**

## 7. A/B testing design

The named values in `reference/fixtures/data.json` are also available individually
as `reference/data/NAME.json`. The original collection remains unchanged. Both
the generated CLI and the Node runner accept `--data-file FILE` containing the
input value itself. The generated CLI loads that file at runtime, independently
of the chosen template name; it does not infer associated data or embed the data
during generation. This input option does not resolve template resource URLs or
change the execution features currently supported by generated C#.

Each fixture should specify:

- Script or script identifier.
- Input data (including the shape and type assumptions).
- Named subtemplate definitions, if applicable.
- Execution options/context, if any.
- Reference evaluator and observed output or error.

Test runner procedure:

1. Execute the unchanged TypeScript interpreter through the Node.js reference runner and capture its exact output.
2. Generate C# in a clean temporary output folder.
3. Compile the generated code as a standalone .NET project **without TextTemplate assembly references**.
4. Execute generated code using equivalent data.
5. Compare results and report first mismatch, escaped whitespace, and relevant input identifiers.
6. Preserve passing cases in CI and rerun the corpus after each compiler change.

Use broad fixtures from `data.json`, `templates.json`, and `subtemplates.json`, augmented by focused tests for indentation, annotation ordering, predicates, context scoping, formatting, and error paths. If repeatability requires stable culture, timezone, or input ordering, control those conditions in **both** executions and record them.

## 8. Incremental milestones

### Milestone 0 — Inventory and baseline

- Inventory the fixed original repository and record its Git commit.
- Inspect grammar, interpreter API, original fixtures, callback handling, and existing Node server routes.
- Preserve unchanged reference copies as appropriate.

### Milestone 1 — Standalone Node.js reference runner (**first Codex assignment**)

- Invoke the existing `TextTemplateInterpreter.interpret(input, callback, options)` directly from Node.js.
- Replace browser worker / `ParserFacade` AJAX hosting with a small filesystem-backed callback adapter. Handle `result`, `url`, and `status` messages; preserve callback timing and failure semantics.
- Examine only the callback-relevant part of `ParserFacade.ts`; Monaco editor support is out of scope.
- Use the lookup semantics of the existing `nodeserver` routes and original `templates.json`, `subtemplates.json`, and `data.json` fixtures. Check associated-template data, array joining, absent keys, and any shared-subtemplate preprocessing for observable effects.
- Provide CLI input for a template identifier or template text, data, and fixture location. Write exact rendered output to stdout, diagnostics to stderr, and fail with nonzero exit status on errors.
- Run real fixtures; record deterministic golden outputs along with inputs and source revision. Do not modify the interpreter, original grammar, or reference repository. Do not implement C# generation in this milestone.

### Milestone 2 — C# parsing

- Implement a handwritten C# lexer and recursive-descent parser against the unchanged grammar.
- Build typed C# syntax records with original source spans and optional JSON export.
- Parse the entire root directory’s templates/ and subtemplates/ collections into a deterministic map keyed by relative source path, retaining inline definitions and references.
- Complete syntax validation before emitting the JSON document; any syntax failure produces diagnostics and no new output. Named calls retain runtime scope lookup; missing names are not syntax failures.
- Compare tokens and normalized tree structure against the original JavaScript ANTLR parser, including the real fixture corpus.
- See [the compiler guide](src/TextTemplate.Compiler/README.md) for commands, JSON schema, and tests.

### Milestone 3 — Minimal standalone generation

- Generate standalone C# by default; retain the comprehensive parse-tree map through `--format json`.
- Emit explicit runtime `NotImplementedException` stubs for unfinished features rather than rejecting valid templates during generation. Report the feature and template source location when reached; unexecuted branches remain harmless.
- Compile the entire reference collection and compare supported execution cases against Node.
- Compile, execute, and compare exact text output against the Node reference.
- Prove the output project has **no TextTemplate assembly dependency**.

### Milestone 4 — Evaluation semantics

- Add tokens, contexts, methods, predicates, and subtemplates incrementally.
- Translate proven TypeScript helper algorithms into emitted C# source when appropriate, preserving their JavaScript semantics and provenance.
- Expand A/B cases with each feature.

### Milestone 5 — Hierarchical composition

- Translate the TypeScript interpreter’s structured, non-streaming composition and rendering behavior into C#.
- Validate tabs, newlines, bullets, nesting, numbering, annotations, and precedence against edge cases.

### Milestone 6 — Broad compatibility

- Run the full template/data corpus; classify remaining mismatches.
- Resolve disputed behavior by inspecting the TypeScript implementation and adding focused cases to the Node.js reference suite.
- Document intentionally unsupported scenarios rather than hiding failures.

### Milestone 7 — Editor integration

- Revisit Monaco only after the compiler and compatibility suite are reliable.
- Integrate with a .NET backend as needed, and consider language improvements later.

## 9. Open design questions

Do not resolve these by assumption:

1. Which JavaScript behaviors require explicit compatibility helpers in C# to preserve the TypeScript interpreter’s results?
2. The initial generated API is `GeneratedTemplates.Render(name, JsonElement? data)` with a `--template` / `--data-file` CLI. Should a later API also support typed objects?
3. Which TypeScript composition routines should become emitted C# helpers, and which should become template-specific generated logic?
4. What are the exact scoping rules and evaluation order for `@` annotations?
5. How are hierarchy, tabs, bullets, and numbered lists represented before rendering?
6. How should the harness compare errors and other nondeterministic effects?
7. How should computed subtemplate references be bound before executable generation? The .NET 10 parser itself has no ANTLR runtime dependency.

## 10. Working principles

- Treat the original scripts as a stable compatibility surface.
- Preserve the reference repository unchanged.
- Prefer evidence from execution and tests over inferred semantics.
- Generate inspectable C# to make debugging straightforward in CodeServer.
- Keep every A/B test independently reproducible.
- Distinguish build-time tooling from generated runtime code.
- Avoid pushing or deleting remote branches without explicit user approval.

## 11. Editable generated C# layout and readability contract

The output is ordinary C# intended for human maintenance. Readability is an explicit
acceptance criterion alongside character-for-character compatibility. Generated code
must reflect template operations rather than the individual nodes of the parser tree.

```text
Generated/
    GeneratedTemplates.cs           # Public dispatch and construction
    Program.cs                      # Console host
    GeneratedTemplates.csproj        # Standalone project
    Templates/
        Wikipedia.cs                # One top-level template per file
        Simple.cs
    Includes/
        DoInclude.cs                # One literal @Include source unit per file
        Common.cs                   # Other shared units grouped together
    Support/
        TemplateUnit.cs             # Short instance helpers: Get, Line, InContext
        EvaluationContext.cs        # Compatibility and structured composition
```

Inline definitions stay in their owner's class as private methods; local functions
are appropriate for deferred operations inside a method. A single partial class was
an early possibility, not a requirement. Separate instance classes provide independent
member scopes while sharing small helpers through `TemplateUnit`. Grouped shared units
retain independent classes so their private definitions cannot leak into each other.
Literal `@Include` references determine dedicated include files; computed includes
cannot yet be identified statically. Their execution remains explicitly unfinished.

Preserve template-defined names such as `formatPet`, `getWiki`, and `wikiapi`. Do not
add `Template_`, `Subtemplate_`, `Define_`, syntax-kind names or source coordinates.
Use meaningful names for anonymous context bodies, and put source locations in
comments/diagnostics instead. Method and deferred-operation comments show the
original template fragment first, preserving its layout, followed by the source
location. These comments are documentation only, never runtime interpretation
input. Sanitize invalid identifier characters, escape C#
keywords, and allocate `_2`, `_3`, etc. only for actual collisions. Track class member
names separately from each method's locals/functions; bind each definition to its
allocated name. Class/file names also avoid case-insensitive collisions.

Small expressions and literals stay inline. They do not get methods merely because
they are parser nodes. Template content should resemble this generated method:

```csharp
private object? formatPet()
{
    var type = Get("type");
    var name = Get("name");

    return Line($"a {type} named {name}");
}
```

`Line` accepts a custom interpolated-string handler which retains object-valued holes
and nested fragments. It adds no newline and performs no early string conversion.
Multiline content uses raw interpolated strings so its whitespace remains visible.
Local assignments preserve left-to-right evaluation of content holes. Branches,
logical short-circuiting and unfinished-call operands remain deferred; extracting a
local must never move evaluation out of its original execution scope. Nested
unfinished operations use short local functions with locations in their diagnostics,
instead of deeply nested diagnostic wrappers. Their receiver/arguments remain visible
for future implementation, but are not executed by a stub.

Child contexts inherit data and local definitions without mutating the caller. They
share a recursion-depth counter; named definitions execute against the invocation
context. Runtime name resolution is retained where caller scope can affect binding.
Literal shared includes, literal missing-value annotations, scalar named-method
arguments, and scalar Join are now supported as described below. Full bullet hierarchy
and other unfinished features still have runtime stubs.

C# generation defaults to `Generated/`. Generated sources and their project may be
checked in. This repository treats `Generated/` as disposable compiler output;
automatic backups are not required. Regeneration overwrites matching files, including manual edits; obsolete
files remain on disk but are excluded from the project's explicit compile list. Syntax
validation completes before publication. Individual writes are atomic, but a directory
update is not transactional on I/O failure. The deterministic `GenerationResult.Files`
map and combined `.cs` output are both supported. Tests compile both independently
of TextTemplate assemblies, compare execution with Node, and check the readability
contract (including keywords, name collisions, scope isolation and editable output).

### 11.1 Typed fluent output for manual maintenance

Agreed direction (2026-10-26): generated C# should support conversion once followed
by ordinary manual maintenance. The current emitter is the migration starting point;
the API below is a design target, not a claim about implemented functionality.
Section 11's existing `Line` and helper examples describe the current implementation.

**Authoring surface.** Introduce meaningful types for template values, data, structured
content, and evaluation context. Prefer a typed fluent API to nested static calls,
repeated lambdas constructing template instances, and pervasive `object?`. Keep dynamic
payloads inside compatibility support where needed. Fluent methods retain TextTemplate
semantics, including missing values, JavaScript conversions, grouping, and ordering;
they are not automatic replacements with LINQ or ordinary C# string operations.
Choose exact names and signatures during the first implementation slice.

A method receiver is the value before the dot in a template method invocation.
Its collection semantics differ from rendering each item: the existing Receiver helper
collects intermediate values as Arguments, whereas Each filters missing output and
constructs a rendered list. The public authoring API should express this distinction
through operations and types without requiring routine use of the word receiver.
Do not collapse these two paths merely to shorten generated code.

Prefer fluent chains in execution order. Introduce intermediate variables at meaningful
stages or useful breakpoint locations, not for every syntax node. Use ordinary if/else
for complex branches and local functions for substantial deferred bodies. Preserve
left-to-right execution, short-circuiting, argument timing, annotation ordering, and
resource-loading replay. Callbacks remain explicit where evaluation must be deferred.
Do not eagerly evaluate a chain or cache its results unless legacy semantics allow it.

**Context and registration.** Context-aware helpers expose field access, subtemplate
calls, truth testing, and rendering against named current items. Internally they retain
parent data, scoped definitions, annotations, and recursion accounting. Registration
helpers hide binding/import adapter construction; registration belongs after template
logic or in a companion partial-class file. A bound method on the registration instance
is not sufficient when a definition must execute in the invocation context. Use direct
C# calls only where binding is demonstrably fixed; otherwise preserve scoped resolution.
Keep named subtemplates recognizable and small anonymous fragments near their owner.
Place the entry point and main body first, then named operations in source order.
Retain original fragment/location comments without repeating the entire source on
multiple entry wrappers.

**Structured content.** Retain the interpolated-string handler and hierarchical content
until rendering. Consider Content instead of Line because the helper adds no newline
and can contain multiple lines. A rename must account for generated-name collisions.
Do not replace content with prematurely flattened strings or StringBuilder output.

**Debugger and ToString.** Data objects should return compact JSON for their logical
values, excluding parent links and other internal plumbing. Prefer this same JSON in
hover displays, with optional bounded previews for large values. Expanding an object
must still expose useful data. Use explanatory text only where faithful JSON cannot
be produced (for example unsupported values, cycles, or unrepresentable missing values).
Do not silently equate missing and null or truncate the underlying data ToString JSON.
Serialization must not mutate data, evaluate deferred values, or perform resource I/O.
Implement debugger displays/proxies as needed; verify actual hover behavior separately
from automated serialization tests. Preserve TemplateContent.ToString rendering behavior,
and preview already-evaluated content in an isolated context for debugger displays.
Validate content graphs before previewing; reject cycles and callbacks, and never
mutate the live rendering or numbering state. Data retains a JSON-first DebugView.
Use DebuggerStepThrough selectively for mechanical adapters, leaving template operations
and deliberate investigation of support code accessible.

**Implementation sequence and acceptance.**

1. Prototype a coherent typed authoring API and representative generated shapes for
   Simple (formatting/context), Tests (calls/arguments), and Birthdays (data pipelines).
   Route the API through existing compatibility algorithms; avoid a second evaluator.
2. Update emission for those operations, including scoped calls, fluent pipelines,
   deferred branches, naming, and registration separation. Compile the resulting
   standalone projects and compare exact output against the unchanged Node oracle.
3. Add JSON-first data display and typed debugger views with tests for nested data,
   parent exclusion, missing/null distinctions, and side-effect-free inspection.
4. Extend the same approach to remaining operations, regenerate Generated/, and run
   the relevant full regression suite. Review the three representative source files
   for manual editability as well as test success.

Each slice must preserve standalone deployment and existing supported behavior.
Keep naming/layout regressions, add behavioral tests for new helper boundaries, and
validate a representative manual edit without regenerating. Record remaining migration
work explicitly; passing parity alone does not establish readability acceptance.

### 11.2 First fluent implementation

The emitter now generates `TemplateValue` chains for supported method calls, filtering,
grouping, ordering, and context rendering. It retains the existing evaluation algorithms
behind a generated facade. Template locals and dynamic operation methods use
`TemplateValue`; proven scalar and content types remain narrower. Compatibility values
are unwrapped at adapter boundaries and by the structured interpolation handler.
Arguments remain deferred until the original Invoke boundary. Small scalar selectors
are emitted inline; complex branches use deferred local functions with if statements.

Template classes are partial: editable operations live in Templates/ or Includes/,
while binding/include adapters live in Registration/. A generic TemplateUnit factory
and RegisterEach helpers execute definitions in their caller context. Entry/main methods
come first, followed by operations in source order. JSON inspection reads stored data
without following parents or running evaluation. Content retains its existing ToString
contract and has a separate safe debugger display.

See [EDITING_GENERATED.md](EDITING_GENERATED.md) for the current API and manual workflow.
The initial acceptance cases are Simple, Tests, and Birthdays, including all three
birthday grouping modes, the pets-present Simple branch, and editing/rebuilding a named
C# operation without regeneration. Since emission rules are general, other generated
units also use the new layout and must pass the existing regression suite.

This is an incremental facade, not a complete replacement of dynamic runtime values.
Some Case/stub bodies still expose object values; data/context implementation types
remain EvaluationContext.Data and EvaluationContext. Resource probe/replay metadata
is still explicit in pipelines. Additional context API and anonymous-helper naming
refinements can follow without changing the verified evaluation algorithms.

### 11.3 Known compatibility gap found during fluent boundary testing

**Resolved:** the original case below is now enabled, with additional cases in
`include-scope-cases.json`. The following description records the original failure.

The newly characterized input in
`tests/node-reference/computed-include-annotation-gap-cases.json` renders empty text
under the unchanged Node interpreter, but `inside` under both the pre-fluent generator
(commit `d1f0bca4d9261db15d72b88cdf28dcefb33dfe10`) and the fluent generator:

```text
{[{absent}].@Include('#STYLE'.ToLower())}
Subtemplates:
{#style:[].@MissingValue('inside')}
```

This is a preexisting annotation-scope mismatch for a computed include argument
containing a method invocation. The interpreter saves/restores annotation objects
around nested invocations; a faithful fix needs separate characterization of that
interaction. The A/B suite originally recorded this exact expected Node output as an explicitly
skipped regression; it now passes without changing that expected output. Include arguments containing calls
that export definitions are separately exercised by the fluent tests and pass.
Do not change the golden output to match C# when addressing this gap.

## 12. Includes and the simpledata singleton-data path

Source inspection uses `invokeMethods`, `visitNamedSubtemplate`, `callMethod`, and
`processSubtemplates` in the preserved TypeScript interpreter. Characterization
cases in `tests/node-reference/include-cases.json` freeze the observed results;
the independent Node tests and C# A/B tests run the same inputs.

- Literal `@Include('#name')` imports a shared unit before evaluating its receiver.
  Exported definitions and annotation values are inherited by that receiver's child
  context and do not replace the surrounding caller's bindings.
- Annotations in a method chain execute in source order, before ordinary methods
  or the receiver. A later missing-value annotation overrides an earlier include's
  replacement, while a later include can override the earlier replacement.
- Include loading preprocesses a leading `Subtemplates:` section. The emitter
  projects the already parsed leading marker/definition nodes into a section,
  matching the legacy include preprocessing without changing lexer/parser syntax.
- `@MissingValue('text')` attaches the replacement to a missing value at lookup;
  `{key}` substitutions use the original lookup path. Predicate truth remains false.
- Named methods evaluate with `$0` as the receiver and `$1`, `$2`, etc. as scalar
  arguments in a child data context. `^` refers to the caller's data.
- Legacy `Join` leaves scalar input unchanged. List joining is described below.

The exact `simpledata` / `reference/data/nested.json` invocation and escaped-name
variant are compared against Node. Singleton arrays use the established legacy
collapse behavior; multi-element lists are now supported as described below. Computed/local
include targets, nonliteral annotation arguments, unsupported include layouts,
and additional include annotations still fail explicitly when executed. These
limits must not be mistaken for general annotation or list parity.


## 13. List contexts and joining

The unchanged interpreter's `TemplateData`, `visitMethodableTemplateSpec`,
`invokeMethods`, `Join`, and `doCompose` are the behavioral sources. The list
characterizations in `tests/node-reference/list-cases.json` record exact outputs
against reference commit `ccedefd87b012ff1173ee2f43323b6eb7c8bd268`; Node and
standalone C# tests execute the same inputs independently.

- Data lists retain item order and parent links: an item's parent is its containing
  list, whose parent is the enclosing dictionary. Singleton arrays collapse.
  Empty array properties are absent, so context fallbacks and missing annotations
  apply to the property name.
- Inline and named templates evaluate in each item context, inheriting local
  definitions and annotations. Missing rendered items are omitted; a single
  surviving result collapses and no surviving result becomes missing `list`.
  A root template itself is not repeated for root-array input.
- Rendered lists remain structured until final composition, including nested lists
  and legacy indentation. They are distinct from data lists and method argument
  lists. Debug summaries preview all three without traversing parents.
- Method receivers evaluate once per item before the method chain runs. The chain
  receives an argument list; named methods store it in `$0`, allowing the fixture's
  `#anded()` to call `$0.Join(...)`. Parent-prefixed receivers bypass this mapping.
- `Join` filters missing/false/empty items, defaults to comma-space, and accepts
  an optional final separator. String data lists also support joining; arbitrary
  object data formatting remains unfinished.
- When every item is missing, a multi-item method argument list joins to an empty
  string, preserving surrounding text. A singleton data array collapses before
  evaluation, so its missing scalar receiver propagates through the same method
  chain and suppresses the surrounding line. The `all-missing-named-join-1` and
  `all-missing-named-join-3` cases freeze this legacy distinction.

The end-to-end regression now includes `simpledata` with `nested`, `escapeTest`,
and the three-pet `simpledata` dataset. This is incremental list support, not full
language parity: filtering, grouping, bullets, general data formatting, and
additional methods/annotations retain their existing deferred failure behavior.

### Built-in string methods

The first string-method batch translates `callMethod` in the unchanged TypeScript
interpreter at `ccedefd87b012ff1173ee2f43323b6eb7c8bd268`. Implementations are emitted
from `Generation/StandaloneBuiltins.cs.txt` into `Support/Builtins.cs`.
The `builtin-*` cases in `tests/node-reference/list-cases.json` record Node results
and are also compiled and executed independently by the C# A/B harness.

- `Trim` uses ECMAScript whitespace, including BOM but excluding U+0085.
- Searches are ordinal and index UTF-16 code units. `EndIndexOf` returns the end
  of the first match, or -1 when absent.
- String `Replace` uses split/join semantics: every occurrence is replaced,
  replacement dollar signs are literal, and an empty search inserts separators
  between UTF-16 units without leading/trailing separators. A missing replacement
  is coerced to the legacy `[object Object]` string.
- `Substr` accepts JavaScript `parseInt` prefixes, including hex and trailing text;
  negative starts count from the end, and negative lengths produce empty text.
- Missing receivers propagate; a list receiver passed to a search remains
  distinct from a scalar string. Exact runtime error diagnostics need further characterization; regex support is described below.

### Node casing and comparisons

`ToUpper` and `ToLower` match the reference Node 24.22.0 (Unicode 17.0, ICU 78.3)
using captured scalar mappings and Unicode property ranges. The explicit
`tools/unicode/capture-node-casing.mjs` command regenerates the frozen data; normal
compilation and generated deployment need no Node runtime or host Unicode data.
`Support/NodeCasing.cs` contains the emitted tables and conversion code, including
expansions, supplementary characters, and the contextual final-sigma rule.
An independent standalone-C#/Node probe compares casing hashes over every Unicode
scalar; template A/B cases cover contextual casing, method chains, missing values,
and invalid receivers. A future Node upgrade requires deliberate recharacterization.

`GreaterThan` and `LessThan` use the same comparison helper as relational operators.
Numeric recognition uses ASCII digits and JavaScript whitespace. Numeric-looking
values compare their `parseInt` results (so 2.9 and 2.1 compare equal, while .5
becomes NaN). Other values compare ordinal UTF-16 strings, without locale collation.
This also corrects .NET regex/whitespace differences in the existing relational
operators; BOM, U+0085, non-ASCII digits, and supplementary characters have Node
regressions. Existing missing-value relational semantics remain unchanged.

### Regex execution

The frozen grammar permits regex literals with `g`, `i`, `m`, and `s` only.
`visitRegex` and `callMethod` in the unchanged TypeScript interpreter identify
`Replace`, `Matches`, `Assert`, `@Falsy`, and `@DateTest` as consumers. This batch
implements the first four; `@DateTest` also constructs Moment date values and
remains deferred with date parsing/formatting. No syntax has been changed.

`StandaloneRegex.cs.txt` emits a standalone `TemplateRegex` adapter. .NET performs
matching after translation of JavaScript character classes, dot, anchors, and
case folding. Non-Unicode ignore-case matching canonicalizes UTF-16 units without
expanding characters or folding non-ASCII characters into ASCII. Captures and
replacement prefixes/suffixes always use original-input indexes/text.

Regex replacement implements first/global matching, zero-width progress, `$$`,
`$&`, prefix/suffix tokens, numbered captures with JavaScript digit fallback, and
named captures. `test` retains global `lastIndex`; global replacement resets it.
`@Falsy` shares regex state through inherited contexts, respects annotation scope,
and supports clearing. Regex arguments to named template methods are omitted,
matching the interpreter's argument-binding behavior.

`regex-cases.json` contains independently captured Node template results.
`regex-engine-cases.json` drives independent Node/C# probes of test/replace/test
state and raw CR/LF input. Invalid patterns fail with their original source
location. Valid but unfinished forms throw `NotImplementedException` at execution:
repeated groups with nested captures (capture reset differs from .NET), forward
or octal backreferences, Unicode/duplicate capture names, and certain legacy
character-class/control escapes. Unselected branches retain deferred execution.
These checks establish the characterized subset, not full ECMAScript regex parity.

### Local named data resources

Generated programs accept `--data-root DIRECTORY` (also the optional third argument
of `GeneratedTemplates.Render`). A `/data/NAME` context loads `NAME.json`, preserving
the current context as its parent. Node characterization covers list loading, URL
encoding, parent lookup, and missing resources in `resource-cases.json`. Missing
resources fail before stdout publication; Node reports an error and also returns
error text, which is intentionally suppressed by the generated host's error policy.
HTTP and other resource namespaces remain unfinished. No runtime interpreter or
TextTemplate assembly is required.

`@MultilineStyle` validates literal style arguments and inherits them into child
contexts; an empty argument list clears the setting. Multiline field values retain
those styles until composition knows their insertion point. Rendering supports
`Indented`, `IndentAllButFirst`, `Padded`, `Tabbed`, `Trimmed`, and `Offset`, including
combinations. It preserves the legacy four-space indentation, first-output-line
exception, ECMAScript trimming, trailing blank-line removal, and padding newline.
Literal template text and internal `$n` strings are not styled again. Dynamic style
arguments remain a TODO.
Exact Node/C# comparisons are recorded in `multiline-cases.json`.

Bullets retain their newline, indentation, and following spaces as structured
markers. Final rendering assigns levels by indentation and tracks counters through
nested lists and returns to earlier levels. `@BulletStyle` supports literal styles,
numeric/alphabetic/Roman counters, initializers such as `1:10` and `i:iv`, compound
styles such as `1.1`, padding, and per-level style fallback. `@BulletMode` supports
implicit and explicit reset behavior; `@DefaultIndent` controls automatic list
indentation. Changing bullet styles resolves that scope before restoring the caller's
styles, matching Node. A missing line can still establish a bullet level.
Characterization cases are in `bullet-cases.json`; the unfiltered outline fixture
isolates layout from the unfinished `Where` filter. Dynamic annotation arguments
remain TODOs. The complete outline fixture now matches Node (see collection parity below).

`IfMissing` returns its first argument for Missing, empty string, zero, or false;
other values pass through. Explicit null receivers remain null, matching the
legacy call dispatch. No arguments yields missing output on fallback; extra
arguments are ignored. Characterized against Node in `ifmissing-cases.json`.

`Count()` returns a numeric list size (rendered as decimal text), zero for Missing,
and one for scalar or dictionary receivers. Explicit null passes through. Argument
lists count truthy, non-missing items. `Count(predicate)` remains unimplemented.
Node comparisons are recorded in `count-cases.json`.

Named template methods accept object/list receivers as `$0` and object/list
arguments as `$1`, `$2`, etc. These retain their existing data parent links; the
method call context is a child of the caller. Node comparisons cover field lookup,
list counts and iteration, arguments, and parent access (`named-data-cases.json`).

`Where` evaluates a deferred predicate in each data item context, propagates caller
`$` bindings, preserves missing results and scalar pass-through, and replays the
filter after loading a resource context. `where-cases.json` characterizes these
behaviors. Dynamic style arguments and conditional `Count` remain unfinished.

`Case(match, result, ..., default)` compiles to a C# switch with lazy guarded
cases and result branches. Matching preserves legacy ordinal string equality and
integer-parsed numeric equality. An even argument count omits the default and preserves the receiver when no case
matches. TODO: characterize too-short argument forms; these remain runtime stubs. Node cases: `switch-cases.json`.

`@Include` accepts computed names, including `[{'#style'}{$1}]`. Compiled import
bindings resolve local definitions before shared units and retain their annotations
and exported definitions within the caller's annotated scope. Include bodies run
without publishing their text. Dynamic selection retains all available shared units
in selected-template builds; no runtime template parsing is used. Included units
with unsupported non-annotation call chains still have explicit runtime stubs.
`dynamic-include-cases.json` checks local/shared dispatch, exports, scope, and all five
style choices from an unfiltered copy of the bullets template.

`Compose()` renders structured content immediately, resolves bullet numbering, and
then resets the bullet counter state, matching the interpreter. Missing and null
receivers propagate unchanged. Node comparisons are in `compose-cases.json`.

### Align compatibility

`Align` is emitted as a built-in helper, translated from `callMethod` in the
unchanged interpreter at `ccedefd87b012ff1173ee2f43323b6eb7c8bd268`.
`tests/node-reference/align-cases.json` freezes Node outputs and is exercised by
both the Node characterization tests and standalone C# A/B tests. Width uses
JavaScript `parseInt` semantics, including hexadecimal prefixes and trailing
text. Default alignment is left; empty padding becomes a space. Center alignment
appends before prepending, retaining the suffix of partial left padding. Width
counts UTF-16 code units; already-long receivers are never truncated. Invalid
arguments fail execution (the generated CLI suppresses output on failure).
The startup template now passes Align; full startup parity is not yet established.

### GroupBy compatibility

`GroupBy` emits a deferred key selector and builds structured data in the generated
context helper. The translation follows `callMethod` and `TemplateData` in the
unchanged interpreter at `ccedefd87b012ff1173ee2f43323b6eb7c8bd268`.
`tests/node-reference/group-cases.json` records the Node outputs and inputs for
standalone C# A/B regression tests. Keys use JavaScript string conversion and
UTF-16 ordinal sorting; rows within a group retain input order. Missing keys
become `[object Object]`, while null keys become `null`. Singleton results and
member lists collapse to dictionaries. Cloned records acquire group/list parent
links. `$` arguments are temporarily copied into each row and then deleted,
including overwritten row properties, matching the legacy behavior.

The second argument names the members; exactly three total arguments enable the
key alias. With two arguments the key must be a simple identifier. Extra arguments
retain the reference's unusual fallback to the key expression text. URL receivers
pass through when used alone. For URL/JSON context expressions, compiled method
chains are reapplied to the loaded data before rendering, matching visitContextToken. The reference's inherited-object-key
quirks are retained for characterized prototype names. Unfinished key expressions
stay deferred until a row needs them. Startup advances past GroupBy; full startup parity remains unfinished.

### Date annotations (initial compatibility subset)

`@DateTest` matches the complete lookup key after missing/empty detection. A match
creates a structured date value; rendering snapshots `@DateFormat` at lookup time.
Regex objects retain state across lookups (including global/sticky patterns), and
annotation settings inherit into child contexts without leaking back out. Calling
`@DateTest()` clears recognition. `@DateFormat()` clears format and mode, while a
single format argument retains an inherited mode. Only exact `GMT` selects UTC;
default localized rendering still uses local time. Date objects coerce to
`[object Object]` in ordinary methods/comparisons. Named-method receivers retain
the date object, but named-method arguments receive its original input value.

The emitted `TemplateDate` helper covers ISO calendar dates/timestamps, numeric
Unix milliseconds, English Moment calendar/time tokens and localized format
aliases. Node A/B cases in `tests/node-reference/date-cases.json` cover UTC and
America/New_York with the reference's en-US locale. Other input forms, year zero,
week/era format tokens, offsets beyond 14 hours, and ambiguous/nonexistent local
times remain explicit source-located execution stubs. This is not a complete
Moment replacement; `ToDate` uses the same bounded date parser. The helper translates the
interpreter's date wrapping/composition behavior; its adapted Moment 2.29.4 token
regex carries Moment's MIT notice in emitted source.

Startup passes the date annotations; full startup parity remains unfinished.

### OrderBy compatibility

`OrderBy` emits a deferred per-row key selector and shares the interpreter-derived
key collection algorithm with `GroupBy`. The unchanged interpreter at
`ccedefd87b012ff1173ee2f43323b6eb7c8bd268` supplies the expected outputs in
`tests/node-reference/order-cases.json`. Keys sort as UTF-16 strings, including
numeric keys (`1`, `10`, `2`); tied rows retain input order. Ascending is the
default. Direction strings are uppercased and have the first `ASC`/`DESC`
occurrence replaced by `A`/`D`; whitespace is not trimmed. `D` reverses the keys,
not the rows within each key. `U` keeps the first row per key in ascending key
order. Result records are cloned with new parent links and singleton collapse.

Coverage includes missing/null/empty keys, formula and template selectors,
subtemplate `$` arguments, scalar lists, parent receivers, chained ordering,
grouped data, prototype-name quirks, and method replay after loading URL/JSON
contexts. Date-object keys retain ordinary JavaScript object coercion rather
than being implicitly sorted by timestamp. Invalid arguments stop generated
output publication; unfinished selectors remain deferred until reached.

Startup passes OrderBy; full startup parity remains unfinished.


### ToDate compatibility (initial subset)

`ToDate` returns text using the existing emitted date parser and Moment-compatible
format tokens. The unchanged Node interpreter at
`ccedefd87b012ff1173ee2f43323b6eb7c8bd268` supplies the 23 regression cases in
`tests/node-reference/todate-cases.json`, including UTC and America/New_York.
Without arguments it uses the inherited `@DateFormat`, or en-US local calendar
formatting. With arguments, the first selects the format; only an exact second
argument `GMT` selects UTC. The inherited annotation's GMT mode is ignored.
Extra arguments are ignored, and falsy explicit formats use Moment's default.

Recognized date wrappers are rebuilt from their calendar fields as local time
before conversion, preserving the interpreter's `moment.toObject()` behavior.
Missing/null values propagate. Invalid supported calendar inputs and booleans
produce `Invalid Date` with locale formatting and `Invalid date` with Moment
formatting: the interpreter checks the `isValid` function instead of calling it.
Unknown non-ISO input forms, structured input, ambiguous local times, and the
previously documented unsupported format tokens remain source-located stubs.
Unselected branches do not execute date conversion. Generic stub regression tests
now use the still-unimplemented `ToJson` method.

The subsequent collection parity work below establishes exact startup output,
including filtering, encoding, dates, and nested list layout.


### EncodeFor and EncodeDataFor compatibility

`EncodeFor` implements `html`, `xml`, `uri`, and `json` for string/structured-text
receivers. `@EncodeDataFor` applies the same encoders to string lookups, inherits
into child contexts, and restores the caller's setting after the scope ends.
Literal template text is unchanged; `$0`, `$1`, etc. bypass lookup encoding because
method arguments are already prepared. CR removal precedes lookup encoding.
The URI method uses `encodeURIComponent` behavior; the annotation uses `encodeURI`
behavior, retaining reserved punctuation. URI encoding rejects unpaired surrogates.
JSON encoding preserves JavaScript string escaping, including Unicode and controls.

The source is the unchanged interpreter at
`ccedefd87b012ff1173ee2f43323b6eb7c8bd268`; Node characterization and standalone C#
comparisons use `tests/node-reference/encoding-cases.json`. Tests cover Unicode
boundaries, all modes, repeated encoding, nested scopes, dynamic mode arguments,
named method arguments, missing values, invalid arguments, and startup's exact
encoding example. Preserve these legacy quirks: HTML leaves ordinary spaces alone
and numeric-encodes only U+00A0 through U+9999 plus its explicit punctuation set;
XML replaces equals with `undefined` and leaves double quotes unchanged.
The dispatch guard rejects `@EncodeDataFor()` before reaching its clearing branch.
Recognized date receivers for `EncodeFor` remain explicit source-located stubs.

The regenerated startup command now exits successfully. Full startup output parity
is not claimed: `Where` still returns its receiver without filtering, so startup
renders additional records. Implement and characterize filtering next.

### Complete reference collection parity (2026-10-25)

`python3 tools/parity/compare.py --output /tmp/texttemplate-parity` generates a
standalone executable and compares all 13 unchanged file templates using identical
initial data and UTC. Ten local templates match byte for byte: birthdays, bullets,
docs, events, outline, simple, simpledata, simplelist, startup, and tests. The three
HTTP-dependent templates (elastic, web, wikipedia) fail resource resolution in both
offline hosts and are explicitly reported as unavailable, not passing renders.
See `tools/parity/README.md` and the frozen `collection-golden/manifest.json` for
input hashes, interpreter provenance, output sizes, and the reproducible contract.

Corrections established by these comparisons:

- `Where` evaluates per item, carries caller `$` bindings, clones selected data,
  respects list falsy annotations, and replays on loaded resource contexts.
- Date wrappers support upper/lower casing through the formatted date string.
- The legacy `parseTemplate` leading-comment workaround removes only a leading
  text group consisting of exactly one newline; ordinary leading text is retained.
  The grammar and syntax tree remain unchanged; generation reproduces this behavior.
- Plain indentation supersedes inherited bullets at nested array boundaries,
  rather than before every output fragment.
- Annotation-only calls on ordinary template receivers compose each list item to
  an argument value, as `invokeMethods` does. This boundary matters for nested lists
  in startup; flattening elsewhere still loses required structure.
- `Matches`/`Assert` resolve bullet markers for comparison. Receiver comparison
  restores the previous bullet state; argument comparison follows the legacy state
  behavior. Successful assertions without replacement return the original value.

`where-cases.json` keeps focused Node outputs, and the collection regression builds
without TextTemplate runtime references and compares live Node output and frozen
goldens. Exact success on these fixtures does not establish all-language parity;
previously documented stubs (including `Count(predicate)`) remain.

The existing Node transport tests previously assumed `reference/templates` still
equaled the original JSON scripts. Four comparisons failed that assumption (simple
and simpledata variants). Those tests now materialize the frozen JSON templates and
subtemplates into temporary files before comparing loading modes. Original JSON
goldens and reference files are unchanged; the new collection goldens cover the
actual current file scripts independently.

### Generated diagnostic locations (2026-10-26)

Original template paths, coordinates, and fragments appear only in comments. Fluent
ToDate/EncodeFor calls obtain C# caller locations automatically; regex, annotation,
and unsupported-operation diagnostics use the C# call site. Grouping retains inferred
data keys and computed-key markers for legacy validation, not copied selector source.
This supersedes earlier requirements to embed original locations in runtime errors.

### 11.4 Handwritten C# extensions

The generated syntax remains frozen: method names do not require parser registration.
`TemplateExtensions` supplies case-sensitive runtime method and value-function maps.
Handwritten `Extensions/Externals.cs` and a partial registration class compile into
the executable; the emitter generates only the support API. The project links the
sibling Extensions directory (overridable with `TemplateExtensionsDirectory`).
Single-file generation exposes the same API. There are no runtime TextTemplate
assembly dependencies and extension sources are outside disposable Generated/.

Ordinary external methods precede built-ins and named subtemplate methods. Arguments
are individually deferred in the caller scope; the extension controls whether and
how often to evaluate them. Fluent built-ins retain their readable names and check
registration inside their support methods. Unknown methods retain runtime stubs
when unregistered, without eagerly evaluating their operands. Case branches and
list selectors keep their existing deferred behavior. Annotation-method overrides
are not implemented and registration rejects `@` names explicitly.

`ExtensionCall`, `ExtensionArguments`, `ExtensionContext`, `TemplateValue`, and
`ValueLookup` expose typed operations rather than syntax trees or visitors. Normal
lookup bypass for value functions is explicit and does not mutate annotation state.
Functions inherit into child contexts; clearing and restoration follow the verified
Node behavior. Registry snapshots are per render, not process-global. Inspection
must not evaluate argument delegates or perform lookup.

The examples preserve legacy JavaScript casing/coercion and recoverable errors:
CLI diagnostics identify maintained C# source, stdout retains the returned fallback,
and exit status is nonzero. Embedded callers can collect diagnostics with a callback;
without one, reported errors throw. Argument-count validation for new C# extensions
can simply throw; the legacy example deliberately evaluates all arguments first.

The original Externals template and seventeen additional Node-characterized cases cover
method/value-function combination, dynamic names, annotation ordering, nested paths,
missing values, inherited list contexts, boolean values, Unicode casing, regex arguments, invalid counts, unknown functions,
and extra annotation arguments. Separate C# tests exercise runtime registration,
overrides and selective/repeated evaluation without modifying the Node oracle.
Custom `@name` annotations use `AddAnnotation` and reserve intrinsic names.
Generated code dispatches them in annotation order before the receiver, including
when an annotated unit is imported. The callback controls deferred argument
evaluation and can configure missing-value text or the value function for the
annotated scope. Missing registrations fail only when reached.

See Extensions/README.md for the authoring and deployment contract.


### Count(predicate) compatibility increment (2026-10-27)

`Count(predicate)` is now implemented; this supersedes earlier notes listing it as
a stub. The unchanged Node interpreter was characterized first in 23 focused cases.
The new `countpredicate` reference template provides a readable demonstration and
its exact Node output is frozen with source/input hashes and oracle provenance.

The implementation reuses Where's filtering and context handling, then applies
Count's separate predicate-result rules: zero for missing matches, list length for
multiple matches, otherwise one. Explicit null remains null. Scalar and argument
receivers are not filtered, and argument receivers count as one in this form.
Legacy singleton collapse and the list-only application of @Falsy are preserved.
Caller `$` bindings reach predicates through the existing filtering implementation.

Arguments are evaluated in caller scope before filtering (including extra
arguments), then the predicate is evaluated in each relevant item context. External
Count registrations still run first and control their own deferred arguments.
Characterizations include invalid caller/extra argument evaluation: both hosts fail,
but Node retains partial output whereas C# aborts rendering under its existing
built-in error policy. These cases are failure-status checks, not rendered-output
parity claims. Successful cases compare exact text.

ToJson remains a separate design decision. The legacy implementation sometimes
returns original inline or named template source as JSON data, and uses source
expressions as object keys. Full compatibility for those forms conflicts with the
current rule that original template source appears only in generated comments.
Do not silently embed that source or replace the legacy output with different JSON;
resolve the contract before implementing those forms.

### Index, Join, date and regex compatibility increment (2026-10-27)

The new `indexing`, `joining`, `dateforms`, and `regexforms` reference templates
have exact Node outputs, input hashes, and oracle provenance under
`tests/node-reference/golden/`. Focused cases live in `index-cases.json`,
`join-extended-cases.json`, `date-extended-cases.json`, and
`regex-extended-cases.json`. The interpreter and grammar remain unchanged.

- `Index()` traverses parents to find the nearest list and uses item identity for
  its one-based position. Slicing uses JavaScript `parseInt` and `slice`, including
  negative starts and lengths. New slice contexts preserve the legacy parent and
  singleton behavior. A dictionary is returned by `Index(2)`, not `Index(1)`; this
  off-by-one behavior is intentional compatibility. Empty slices return null, and
  a null context produces no body output. Invalid arguments report through the
  host callback and return null.
- `Join` validates scalar lists (truthy `_` fields), preserves scalar receivers,
  and uses JavaScript string coercion for separators. Extra arguments report an
  error but joining continues; invalid data reports an error and retains raw-data
  layout. A shallow rendering wrapper prevents scalar interpolation in this error
  path without mutating the receiver. Subsequent methods can still consume its
  data. Both Index and Join use the normal deferred extension dispatch, so custom
  registrations take precedence and can avoid evaluating arguments.
- Dates now support English Sunday-based and ISO week numbers/week-years,
  ordinals, CE era tokens, ISO ordinal/week/basic calendar dates, and the
  characterized RFC GMT form. Explicit offsets beyond .NET's 14-hour constructor
  limit are applied as UTC arithmetic. Local overlaps select the earlier instant;
  gaps use the offset before the transition, matching JavaScript rollover. Tests
  include New York, Berlin, and Lord Howe's half-hour transition.
- Regex translation counts captures before resolving numeric references, separates
  references from Annex B octal escapes, and makes unmatched references empty.
  Legacy class ranges containing class escapes become unions with a literal
  hyphen. Control escapes and BMP Unicode capture names are supported. Balancing
  groups clear nested captures on each quantified-group entry, retaining .NET's
  backtracking restoration while matching JavaScript capture resets. Tests cover
  alternatives, repeated optional captures, bounds, and backtracking.

Runtime diagnostic cases explicitly marked `preserveErrorOutput` compare both
exit status and exact continuation output. Invalid regex syntax still prevents
C# output publication: its test compares failure status and separately freezes
Node's partial output, not error-output parity.

This supersedes earlier stub lists for the forms above. Remaining date stubs cover
year zero, non-scalar inputs, and uncharacterized parsing forms; duplicate and
escaped/supplementary regex capture names are also unfinished. Inline-template
calls remain deferred because the attempted form does not work in the legacy
interpreter; named templates provide the substitute. Log/@Debug await the logging
design, and ToJson retains the source-metadata conflict described above. Other
existing stubs (including HTTP resources and recognized-date EncodeFor) are not
claimed as implemented by this increment.


### Include scope and remaining practical forms (2026-10-27)

Computed include names preserve a legacy annotation-object identity effect.
`invokeMethods` restores a copy of the annotations after a nested invocation.
When this happens while evaluating an Include argument, Include subsequently
mutates the detached original object: definitions export, but its annotation
changes do not reach the caller. Shared invocation tracking records actual method
execution, not merely syntax containing calls, so an unselected argument branch
has no effect. The Include overload evaluates its name lazily, imports definitions,
and restores active annotation fields when the name evaluation detached them.

Non-string Replace searches now follow JS replace: coerce the search, replace
only the first match, and expand $$, $&, $`, and $'. String searches still use the
legacy split/join behavior, including literal replacement dollars.

Date parsing adds compact times to basic/ordinal/week ISO dates, RFC numeric and
characterized named zones with weekday validation, and common English/slash dates.
The fallback forms retain Node's February-30 rollover and two-digit-year pivot;
ISO dates retain their separate validity rules. Date EncodeFor(uri) sees an object
string, while EncodeFor(json) serializes the date wrapper and strips its braces.
These behaviors are intentional compatibility, not formatting recommendations.
HTML/XML date encoding is an invalid string operation, not an unfinished feature.

Regex capture names now decode Unicode escapes and accept supplementary letters.
Duplicate names are accepted only where their captures occupy different branches
of a shared disjunction. Each name retains its numeric capture alternatives for
backreferences and replacement; overlapping duplicate names fail compilation.
This supersedes the earlier capture-name stub list. New names, date parsing,
date encoding, replacement, and include-scope cases are frozen under
`tests/node-reference/`, with runnable reference templates and provenance snapshots.

The current remaining work is tracked in COMPLETION.md. Log/@Debug, ToJson, and
external-resource hosting remain separate design items, not silently substituted
implementations. The new tools/validate.py runs generation, builds, both test
suites, and collection comparison; offline exceptions require its explicit flag.

Capture-name identifier properties are frozen from the same Node 24.22.0 / Unicode
17.0 oracle as casing, using tools/unicode/capture-node-identifiers.mjs. Generated
NodeIdentifiers.cs performs range lookups independently of .NET's Unicode version.
The standalone Unicode probe compares identifier-start/continue classification and
casing against Node for every Unicode scalar value.
