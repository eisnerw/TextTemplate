# Compatibility completion checklist

This is the current checklist. DESIGN.md also contains historical implementation
notes; older lists of stubs there may have been superseded. A feature is complete
only for its characterized cases, not merely because a stub was removed.

## Implemented and covered by Node/C# regression cases

- [x] Standalone, readable C# generation and handwritten C# extensions.
- [x] Existing local reference collection and structured composition.
- [x] Count predicates, Index positions/slices, and Join continuation behavior.
- [x] Computed include-name annotation scope, including definitions exported by
  an include and method calls in selected/unselected argument branches.
- [x] Practical date input additions: compact, ordinal, and week timestamps;
  characterized RFC zones/offsets; common English and slash-separated dates.
- [x] Week/year/era formatting and characterized daylight-saving behavior.
- [x] Non-string Replace searches: JavaScript coercion, first-match replacement,
  and substitution tokens. String searches retain legacy split/join behavior.
- [x] Regex forward references, legacy escapes, capture resets, escaped and
  supplementary capture names, and duplicate names in separate alternatives.
- [x] Recognized-date EncodeFor(uri/json); html/xml remain invalid operations,
  matching the legacy requirement for a string receiver.
- [x] One validation command: `python3 tools/validate.py`.

## Dates: complete within the agreed scope

Date support is complete for the characterized scalar forms. Unsupported parsing
forms, year zero, dates outside the supported calendar range, and non-scalar
inputs fail explicitly with `NotImplementedException` and a `NOTYETIMPLEMENTED`
message. These edge cases are excluded from the completion backlog; the marker
is an error, not successful rendered template output. Invalid supported inputs
continue to report invalid-date errors.

## Implementation order

1. Characterize annotation reads and calls on data, including scope and resets.
2. Check how Node handles extra data-method arguments and empty includes.
3. Implement the diagnostics callback and run full validation.

## Execution coverage still to finish

- [x] `@MissingValue(field)` for string data with `{key}` substitution, zero and
  false, nested scope, unused numeric replacements, and `@MissingValue()` reset.
- [x] Computed `@MissingValue` with inline text, field interpolation and method
  calls. When a method executes in the argument, the interpreter restores a copy
  of the annotations and keeps the previous replacement. A method in a skipped
  branch has no effect.
- [x] Dynamic `@MultilineStyle` and `@BulletStyle` with fields, mixed literal
  arguments, inline templates and method calls. Invalid styles fail validation.
  Numeric bullet styles fail only when selected for rendering.
- [x] Dynamic `@Falsy` accepts regex values from `@.falsy` and `@.dateTest`.
  Strings containing regex text fail validation. Dynamic `@BulletMode` uses
  the first argument, ignoring case. Dynamic `@DefaultIndent` uses JavaScript
  integer parsing, including hexadecimal prefixes, and accepts widths 1–25.
  See `tests/node-reference/annotation-cases.json` for scope and error cases.
- [x] `@MissingValue` with a named subtemplate, `@.missingValue` or literal zero.
  Both `@MissingValue` and `@Include` use the first argument but evaluate extra
  arguments. An extra method call preserves the prior annotations while included
  definitions remain visible.
- [x] Ordinary method chains on local and shared include units. Apply annotations
  in order, export direct definitions and execute methods even when the result
  is discarded. See `tests/node-reference/dynamic-include-cases.json`.
- [x] `Case` requires at least three arguments for scalar receivers. With no
  match, odd argument counts use the final argument and even counts retain
  the receiver. Missing receivers bypass validation. One or two arguments
  report an error and retain the receiver when the host continues. Zero
  arguments stop rendering with the same diagnostic, omitting Node's internal
  TypeError stack trace. See `tests/node-reference/switch-cases.json`.
- [x] Scalar, null, empty and mixed-array contexts with explicit `_` iteration.
- [x] Implicit JSON for objects and structured collections, comma-separated
  scalar arrays and explicit `.ToJson()` for data values.
- [x] Structural equality and inequality for objects and collections.
- [x] Reject structured ordering and template-source serialization when reached.
  See `structured-errors-cases.json` for the separate Node and C# expectations.
- [x] Audit generic emitter fallbacks against grammar productions and methods.

## Fallback audit

A fresh generation of the active reference collection produced no calls to
`Unsupported`. The only external method names were `test` and `Anded`. Unknown
methods and annotations still require host registration. Subtemplate sections
are handled during definition registration. Inline method calls remain deferred
because the attempted syntax failed in Node (see DESIGN.md).

The following valid Node inputs still reach fallback paths in C#. The probes
used `{"a":{"x":1},"b":[1]}`.

- [ ] Support annotation reads outside annotation arguments. Node renders
  `{@.bulletMode}` as `implicit` and `{@}` and `{@foo}` as empty text.
  Review editor-only source and token inspection separately.
- [ ] Characterize annotations on data receivers. Node renders
  `{a.@MissingValue('x')}` and `{a.@Include()}` as empty text.
  Check zero-argument includes on template receivers separately.
- [ ] Resolve extra arguments to data `.ToJson()`. Node renders
  `{a.ToJson('x')}` as a pretty-printed object containing `x` with value 1.
  Check argument evaluation before extending the no-argument C# method.

## Design work

- [ ] Log and @Debug: implement the proposed host-supplied callback in
  [DIAGNOSTICS.md](DIAGNOSTICS.md). Keep
  rendered output separate; specify levels, scope, deferred evaluation, and
  diagnostic location using maintained C# sources. Debug inspection must remain
  side-effect-free. Do not claim editor debug traces are already reproduced.

## Approved compatibility exceptions

Ordering an object or array and requesting inline or named template source via
`.ToJson()` raise runtime errors at the generated C# location. Node can return
a coerced comparison result or expose original template text.

[Structural equality](DESIGN.md#structural-equality) compares objects by key
and value, and arrays by position. Node can coerce different records to the
same string. `equality-cases.json` records the separate expected results.

[Default data rendering](DESIGN.md#default-data-rendering) preserves object and
array structure where Node produced blank lines or empty text. Nonempty arrays
of one scalar type render as comma-separated values. The no-argument data
method `.ToJson()` produces compact JSON, including for scalar arrays. Separate
Node and C# results appear in `render-data-cases.json` and affected list and
index fixtures.

[C# value contexts](DESIGN.md#c-value-contexts) expose scalars and collections
through `_`. Empty arrays and empty strings open a context, as does explicit
null. Missing keys select the fallback. In `context-values-cases.json` and
affected list and group cases, `expected` and `exitCode` retain the Node result.
The separate `csharp` and optional `csharpExitCode` fields specify the approved
C# behavior. An empty root array is one context with zero elements in `_`.

Generated C# keeps transitive `@Include` visibility. When A includes B and B
includes C, A can use a subtemplate defined by C. Node reports the subtemplate
as missing in the `transitive-include-visibility` regression case. This difference
is accepted. Existing name collision rules remain unchanged.

## Intentionally deferred

- Inline-template calls: the attempted argument-taking form fails in legacy.
  Use named templates; revisit only with a working legacy example or an explicit
  language-extension decision.

## Completion criteria

- All working, in-scope legacy features have independent Node/C# A/B coverage.
- No valid in-scope path reaches an unfinished runtime stub.
- The full validation command passes for the active reference collection.
- Generated code remains understandable and independently compilable, and public
  documentation lists intentional exclusions and behavioral quirks accurately.
