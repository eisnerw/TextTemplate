# Generated runtime diagnostics

Both overloads of `GeneratedTemplates.Render` accept two optional parameters
after `resolveData`. Pass an `Action<TemplateDiagnostic>` as `diagnostics` to
observe events synchronously during one render, including child contexts.
Set `reportMissing: true` to include missing lookups.

```csharp
string text = GeneratedTemplates.Render("simpledata", data,
    diagnostics: d => Console.Error.WriteLine(d),
    reportMissing: true);
```

The generated project has no logging dependency. The host can route each
event by its `Kind` and access its `Message`, `File` and `Line` separately.
The default string representation uses just the filename. Locations refer
to maintained C# code. For exceptions without an explicit location the runtime
looks for a template frame with debugging symbols. If none is available, the
event uses `GeneratedTemplates` and line zero.

| Kind | When emitted |
| --- | --- |
| `Log` | A template evaluates an explicit `.Log()` or `.Log(argument)`. |
| `Error` | A template reports an error or an exception escapes template execution. |
| `MissingValue` | An evaluated lookup returns the missing sentinel and missing reporting is enabled. |

Missing events include optional lookups in conditions and lookups later
handled by `.IfMissing()`. Explicit null is distinct from missing. Repeated
lookups may produce repeated events. Unselected branches produce no events.

The existing `reportError` callback controls continuation for recoverable errors.
The diagnostics callback observes these errors even when `reportError` is absent
and the runtime throws. Fatal exceptions still propagate. Argument validation,
input conversion and unknown template names occur before template execution.
Exceptions from a diagnostics callback propagate to the host.

## Logging values

`{name.Log()}` observes the receiver. `{name.Log("Starting")}` observes the
argument in caller scope. Both return the original receiver. With extra
arguments, only the first argument runs, followed by an error instead of an
outer log event. An extension registered as `Log` controls argument evaluation.
Without a sink, explicit operands still run and formatting is skipped.

The C# messages use plain strings, formatted dates, compact JSON for data
and an isolated preview for evaluated content. Missing values show their
replacement or identify the missing key. Node's editor formatting and prefixes
are omitted. Previewing a value in the debugger never emits events or advances
the live numbering state. Log messages can contain application data.

## Command line

The runner writes explicit log messages and errors to stderr. Add
`--report-missing` for missing events. Only rendered text goes to stdout.
An error produces a nonzero exit code. Logging and missing events alone leave
the exit code unchanged.

## Deferred tracing

Scoped `@Debug` thresholds and editor traces remain deferred. The reference
levels are errors and explicit logs (0), missing values (1), decisions (2),
context changes (3), named calls (4), values (5), methods (6), and anonymous
calls (7). The current missing lookup switch applies to the whole render.
