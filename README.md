# TextTemplate

TextTemplate translates existing TextTemplate scripts into readable, standalone
C# programs. Given the same scripts, subtemplates, and data, generated C# must
reproduce the legacy TypeScript/JavaScript interpreter's output character for
character, including whitespace, indentation, bullets, and numbering.

The generated library does not require TextTemplate assemblies, Node.js, or
ANTLR at runtime. Node runs the unchanged legacy interpreter for comparison tests.
The parser uses the existing language syntax; execution support is still being
developed. Valid but unfinished features produce runtime `NotImplementedException`
diagnostics when reached.

## Prerequisites and first-time setup

Run the commands below from the repository root. Development and validation require:

- .NET 10 SDK.
- Node.js 22 or later and npm. For full Unicode parity, use the reference build
  of Node 24.22.0 (Unicode 17.0, ICU 78.3). Other Unicode versions can change
  casing and identifier rules. Check with `node -p "process.versions"`.
  The exhaustive probe warns when Node differs on another Unicode version
  and generated C# matches the frozen baseline. C# mismatches, same-version
  differences and template A/B mismatches still fail validation.
- Python 3 for the collection comparison script.
- Java capable of running ANTLR 4.9.3 to build the Node reference evaluator.

Install the pinned Node dependencies:

```bash
npm ci --ignore-scripts --prefix tools/node-reference
```

The reference build uses the preserved grammar, interpreter, `Externals.ts`
and MIT license under `reference/`. No separate editor checkout is required.
The build downloads a checksum-pinned ANTLR tool on first use. Validation
checks the build provenance against the golden baseline before regenerating C#.

The build honors `JAVA` or `JAVA_HOME`; otherwise it checks `PATH` and the
current environment's `/usr/share/elasticsearch/jdk/bin/java`. To override discovery:

```bash
export JAVA=/usr/share/elasticsearch/jdk/bin/java
```

## Generate and run C#

```bash
dotnet run --project src/TextTemplate.Compiler -- --root reference --output Generated
dotnet build src/TextTemplate.Runner
dotnet run --no-build --project src/TextTemplate.Runner -- \
  --template externals --data-file reference/data/externals.json
```

Generation refreshes the template sources and support code under `Generated/`.
Treat that directory as disposable compiler output: regeneration overwrites edits
to emitted files. Handwritten extensions live under `Extensions/` and are included
in the generated project, compiling into the same library. Regeneration does
not overwrite those extension files.

## Generate a library for another solution

Use a dedicated output directory. The compiler writes a standalone .NET 10
library and leaves solution files unchanged.

```bash
dotnet run --project src/TextTemplate.Compiler -- --root reference \
  --output ../MySolution/DocumentTemplates \
  --project-name DocumentTemplates --namespace MyCompany.DocumentTemplates
```

Reference `DocumentTemplates.csproj` from your application, then call the public API.

```csharp
using MyCompany.DocumentTemplates;

string text = GeneratedTemplates.Render("simpledata", data);
```

The defaults are `Generated/GeneratedTemplates.csproj` and the global namespace.
The namespace also applies to single-file C# output. The project includes C#
files under the sibling `Extensions/` directory by default. Set the MSBuild
property `TemplateExtensionsDirectory` to change that location.
If you use the sample extensions with a custom namespace, add the same
namespace declaration to the handwritten partial class in
`Extensions/ExtensionRegistration.cs` (for example, `namespace MyCompany.DocumentTemplates;`).

To test this example, point the runner's project reference at the library and
import its namespace. Use an absolute project path for an external solution.

```bash
dotnet build src/TextTemplate.Runner \
  -p:TemplateProject="$PWD/../MySolution/DocumentTemplates/DocumentTemplates.csproj" \
  -p:TemplateNamespace=MyCompany.DocumentTemplates
dotnet src/TextTemplate.Runner/bin/Debug/net10.0/TextTemplate.Runner.dll \
  --template simpledata --data-file reference/data/simpledata.json
```

## Full generation and validation workflow

After first-time setup, run the complete workflow with:

```bash
python3 tools/validate.py
```

This builds the Node oracle, regenerates and builds `Generated/`, runs both test
suites, and compares every reference template. Reports go to `artifacts/validation`
(or `--output DIRECTORY`). Mismatches and test failures fail the run.

To resume after the Node tests, run `python tools/validate.py --start-at csharp`.
This runs the C# and A/B regressions followed by the collection comparison.
Use `--start-at compare` for the comparison alone. Both reuse the local Node
build after checking its recorded provenance and build it if missing. Run the
full workflow after changing reference sources or dependencies.

The equivalent individual steps are:

```bash
# Build the unchanged JavaScript reference interpreter and ANTLR-generated parser.
npm run build --prefix tools/node-reference

# Refresh and build the C# sources used for development.
dotnet run --project src/TextTemplate.Compiler -- --root reference --output Generated
dotnet build src/TextTemplate.Runner

# Run Node reference regressions.
npm test --prefix tools/node-reference

# Run the complete C# suite, including independent Node/C# A/B cases.
dotnet test tests/TextTemplate.Tests --nologo

# Save the detailed comparison report for every reference template.
python3 tools/parity/compare.py --output /tmp/texttemplate-parity
```

The C# tests include focused language cases, standalone compilation, generated-code
readability, and extension behavior. A/B tests compare identical inputs against
the unchanged Node interpreter; they do not share semantic evaluation code.

`compare.py` generates and compiles a separate temporary C# project, including the
handwritten extensions. It runs every `reference/templates/*.template` in both
hosts under UTC with explicit matching input data. It compares raw stdout bytes
without whitespace or newline normalization. This script does **not** refresh the
workspace's `Generated/` directory; that is why generation is a separate step above.

The test harness passes the requested time zone to Node through `TZ` and to
generated C# through `TEXTTEMPLATE_TIMEZONE`. Outside validation, generated C#
defaults to New York time (`America/New_York`, including daylight saving) when
`TEXTTEMPLATE_TIMEZONE` is unset or empty. Set it to another .NET time zone
ID such as `UTC` to override the default.

The output directory contains `report.json`, each host's exact output, and separate
stderr diagnostics. The report records exit codes, byte counts, the first output
mismatch, input and extension hashes, and Node oracle provenance.

The active collection contains 20 templates. The web-only demos `elastic`, `web`,
and `wikipedia` are archived under `reference/templates/Unimplemented/` and excluded
from normal generation and comparison. They are outside the standalone scope.

The previously skipped computed-include annotation-scope case is now enabled and
covered by additional regressions; see [DESIGN.md section 11.3](DESIGN.md#113-known-compatibility-gap-found-during-fluent-boundary-testing).
Passing the available tests does not establish parity for every language feature.

## Pass data directly from C#

Pass the initial data as the second argument to `GeneratedTemplates.Render`.
These calls use the same data without a file or a manual conversion.

```csharp
string json = """{"firstName":"John","lastName":"Smith"}""";
string fromJson = GeneratedTemplates.Render("simpledata", json);

var person = new { firstName = "John", lastName = "Smith" };
string fromObject = GeneratedTemplates.Render("simpledata", person);
```

The overload checks the runtime type, so a JSON string stored in an `object`
variable still parses as JSON. Invalid JSON throws `JsonException`. You can
also pass a POCO, dictionary, collection, `JsonDocument` or `JsonElement`.
The caller owns any document passed in. Omitting `data` or passing `null`
leaves the initial context empty. Object property names follow the default
`System.Text.Json` rules. Use `[JsonPropertyName("firstName")]` to map a
property named `FirstName` to the case-sensitive template key `firstName`.

## Scalar and collection contexts in generated C#

Given `{"currency":"$","price":42,"colors":["red","blue"]}`, these expressions
illustrate the C# context rules.

| Template | Result |
| --- | --- |
| `{price:[{^.currency}{_}]}` | `$42` |
| `{colors:[Count: {_.Count()}]}` | `Count: 2` |
| `{colors:[{_:[Color: {_}]}]}` | `Color: red` and `Color: blue` on separate lines |

A missing field selects the fallback in `{v:[present],[absent]}`. Explicit null,
zero, false, empty strings and empty arrays all select `present`. A nonempty
array of objects still iterates automatically. For scalar or mixed arrays,
use `{colors:[{_:[{_}]}]}` to iterate explicitly. A record in a mixed array
keeps its named fields. JSON strings beginning with `{` or `[` and supported
resource paths still resolve before rendering.

These rules intentionally differ from Node. See [C# value contexts](DESIGN.md#c-value-contexts).

## Rendering data in generated C#

A field can be printed directly, formatted with a template, or serialized with
`.ToJson()`. For example, given this input

```json
{"person":{"name":"Ada","age":30},"colors":["red","blue"]}
```

| Template | Output |
| --- | --- |
| `{person}` | `{"name":"Ada","age":30}` |
| `{person:[{name} is {age}]}` | `Ada is 30` |
| `{colors}` | `red, blue` |
| `{colors.ToJson()}` | `["red","blue"]` |

Nonempty arrays of strings, numbers or booleans of a single type use a comma
and space between values. Objects and all other arrays use compact JSON.
This includes empty arrays, nested arrays, arrays with nulls and mixed types.
Direct null and missing fields retain their usual line and replacement rules.
A present null passed to `.ToJson()` becomes the text `null`. The built-in
method evaluates extra arguments from left to right and ignores their values.

JSON includes the data fields in order, including any real `_` property.
Synthetic value contexts serialize their underlying values. Parent links and
runtime state are omitted. Explicit formatting still controls layout and bullets.
Calling `.ToJson()` on an inline or named template raises a runtime error
because the generated program keeps template source only in comments.

## Annotation receivers

Apply annotations to inline or named templates. For example,
`{[{name}].@MissingValue('unknown')}` supplies a replacement when `name` is
missing. On a data value, `{name.@MissingValue('unknown')}` skips the annotation
and its arguments. Other methods in the chain still run.

On a template, `@Include()` requires a subtemplate name. Omitting the name
raises an error only if execution reaches the include.

## Comparing objects and arrays

The generated C# uses structural equality for `=`, `==` and `!=`. For example,
`{a=b=>[same],[different]}` compares the contents of the two fields.

| `a` | `b` | Result |
| --- | --- | --- |
| `{"x":1,"y":2}` | `{"y":2,"x":1}` | same |
| `[1,2]` | `[2,1]` | different |
| `{"x":null}` | `{}` | different |
| `[1]` | `["1"]` | different |

Object keys are case-sensitive. Arrays must have the same length and element
order. These rules apply recursively. Standalone scalar comparisons retain
their existing coercion rules. The operators
`<`, `>`, `<=` and `>=` raise a runtime error if either operand is an object
or array, including empty and singleton arrays. Compare scalar fields instead.

## Resolve data from a C# host

Pass a synchronous `resolveData` callback to `GeneratedTemplates.Render` to
supply data for URL contexts without writing files. For example, the
`birthdays` template requests `/data/famousBirthdays` from a subtemplate.

```csharp
var birthdays = new[] {
    new { fname = "Ada", lname = "Lovelace", dob = "1815-12-10", isAlive = "0" },
    new { fname = "Alan", lname = "Turing", dob = "1912-06-23", isAlive = "0" }
};

string text = GeneratedTemplates.Render("birthdays",
    resolveData: url => url == "/data/famousBirthdays" ? birthdays : null);
```

The callback receives the original URL. It can return a different type for each
URL, including JSON object or array text, a `JsonDocument`, a `JsonElement`,
a POCO, a dictionary or a collection. Objects use the default `System.Text.Json`
property names, so match the template's key casing or use `[JsonPropertyName]`.
The host retains ownership of any returned document. You can combine initial
data and a resolver in one call, for example
`GeneratedTemplates.Render("example", person, resolveData: ResolveData)`.

Only evaluated contexts request data. Each render caches responses by exact
URL across child contexts. A null return delegates to the existing
`/data/<name>` file lookup when `dataRoot` is set. Without a fallback it raises
an error. The host can also throw to reject a request. The runtime makes no
HTTP requests. Match known URLs explicitly before calling external services.

## Run a single example in JavaScript

After building the reference evaluator:

```bash
node tools/node-reference/cli.mjs \
  --template externals --template-root reference \
  --data-file reference/data/externals.json
```

This demonstrates a custom method, a value function, and annotation scope. The
matching C# command is in the generation section above. Both hosts write rendered
text to stdout and diagnostics to stderr.

## Debugging a render

Use `{name.Log()}` to inspect a value or `{name.Log("Starting")}` to log a
message. Both return the original value. The runner sends logs to stderr.
Add `--report-missing` to see missing lookups, including optional fields.

```csharp
string text = GeneratedTemplates.Render("simpledata", data,
    diagnostics: d => Console.Error.WriteLine(d),
    reportMissing: true);
```

See [runtime diagnostics](DIAGNOSTICS.md) for event kinds, source locations
and error handling.

## Predicate counting example

`Count(predicate)` is exercised by a dedicated reference script, including list
filtering, singleton data, missing values, and caller arguments:

```bash
node tools/node-reference/cli.mjs --template countpredicate --template-root reference --data-file reference/data/countpredicate.json
dotnet run --project src/TextTemplate.Runner -- --template countpredicate --data-file reference/data/countpredicate.json
```

Focused Node cases are in `tests/node-reference/count-predicate-cases.json` and are
also consumed by the C# A/B tests. Other unfinished features remain documented in
[DESIGN.md](DESIGN.md).

## Index, Join, date and regex examples

Four additional reference templates exercise the implemented forms: `indexing`,
`joining`, `dateforms`, and `regexforms`. For example:

```bash
node tools/node-reference/cli.mjs --template indexing --template-root reference --data-file reference/data/indexing.json
dotnet run --project src/TextTemplate.Runner -- --template indexing --data-file reference/data/indexing.json
```

Substitute another example name in both the template and data arguments. Regenerate
`Generated/` first after changing the compiler. The focused A/B regressions are:

```bash
dotnet test tests/TextTemplate.Tests --filter 'DisplayName~index|DisplayName~join-extended|DisplayName~date-extended|DisplayName~regex-extended'
```

`Index()` reports an item's one-based position; `Index(start, count)` slices data.
The examples also cover Join separators, week-based dates, ISO ordinal/week/basic
inputs, and JavaScript regex escapes and capture behavior. Legacy quirks are retained,
including singleton collapse and the dictionary `Index(2)` behavior.

Additional examples are `dateparsing`, `regexnames`, `includescopes`, and
`replacevalues`; each has a matching file in `reference/data/`. They demonstrate
expanded date inputs and date encoding, capture-name forms, computed include
scope, and non-string replacement operands.

See [COMPLETION.md](COMPLETION.md) for the current implementation checklist,
remaining execution gaps, and the deferred tracing and resource-hosting
decisions. This increment does not remove every runtime stub.

## Repository guide

| Location | Purpose |
| --- | --- |
| `reference/templates/`, `reference/subtemplates/`, `reference/data/` | Template collection, shared definitions, and input data |
| `reference/grammar/`, `reference/typescript/`, `reference/fixtures/` | Preserved legacy grammar, interpreter sources, and original JSON fixtures |
| `src/TextTemplate.Compiler/` | Handwritten parser and standalone C# emitter |
| `Generated/` | Generated template logic, registration, support code, and library project |
| `src/TextTemplate.Runner/` | Console host for testing generated libraries |
| `Extensions/` | Handwritten C# method/value-function implementations and registration |
| `tools/node-reference/` | Build and CLI host for the legacy Node evaluator |
| `tools/parity/` | Reference-collection A/B comparison and reporting |
| `tests/` | C# tests, Node tests, characterized cases, and frozen outputs |

Further documentation:

- [Compiler commands and supported behavior](src/TextTemplate.Compiler/README.md)
- [Node evaluator setup and CLI contract](tools/node-reference/README.md)
- [Collection comparison and reports](tools/parity/README.md)
- [Writing and registering C# extensions](Extensions/README.md)
- [JavaScript Externals walkthrough](tools/node-reference/EXTERNALS.md)
- [Design, milestones, and known compatibility gaps](DESIGN.md)
- [Reference provenance](reference/README.md)
