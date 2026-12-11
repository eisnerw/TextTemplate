using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TextTemplate.Compiler.Parsing;
using CSharpKind = Microsoft.CodeAnalysis.CSharp.SyntaxKind;

internal static class MethodNames
{
    internal sealed record Help(string Name, string[] Parameters, string Description)
    {
        internal string Signature => Name + "(" + string.Join(", ", Parameters) + ")";
    }

    // Legacy names, including methods that still await full standalone support.
    private static readonly Help[] Builtins =
    [
        new("Align", ["width", "[alignment]", "[padding]"], "Pad text to the specified width."),
        new("Assert", ["expected", "[onMatch]", "[onMismatch]"], "Check the receiver against an expected string or pattern."),
        new("Case", ["match", "replacement", "…"], "Choose a replacement using match and replacement pairs, with an optional final default."),
        new("Compose", [], "Compose the receiver with its own bullet numbering."),
        new("Contains", ["text"], "Test whether the receiver contains the specified text."),
        new("Count", ["[predicate]"], "Count items, optionally using a predicate to choose which ones."),
        new("EncodeFor", ["format"], "Encode text for html, xml, uri, or json."),
        new("EndIndexOf", ["text"], "Return the index immediately after the first match, or -1 if absent."),
        new("EndsWith", ["suffix"], "Test whether the receiver ends with the specified text."),
        new("GreaterThan", ["value"], "Test whether the receiver is greater than the argument."),
        new("GroupBy", ["key", "itemsName", "[keyAlias]"], "Group items by a key expression. A computed key requires an alias."),
        new("IfMissing", ["[replacement]"], "Supply a replacement for a missing value."),
        new("Index", ["[position]", "[length]"], "Select an item or range by position, or get the current item's position."),
        new("IndexOf", ["text"], "Return the index of the first match, or -1 if absent."),
        new("Join", ["[separator]", "[lastSeparator]"], "Join items with a separator and an optional distinct final separator."),
        new("LastIndexOf", ["text"], "Return the index of the last match, or -1 if absent."),
        new("LessThan", ["value"], "Test whether the receiver is less than the argument."),
        new("Log", ["[value]"], "Log the receiver or the supplied value for debugging."),
        new("Matches", ["pattern", "…"], "Test whether any supplied string or regular expression matches."),
        new("OrderBy", ["key", "[direction]"], "Sort items using a key expression and an optional direction."),
        new("Replace", ["pattern", "replacement"], "Replace text matched by a string or regular expression."),
        new("StartsWith", ["prefix"], "Test whether the receiver starts with the specified text."),
        new("Substr", ["start", "[length]"], "Extract text from a zero-based start position."),
        new("ToDate", ["[format]", "[mode]"], "Interpret a value as a date and optionally format it."),
        new("ToJson", [], "Serialize the receiver to JSON."),
        new("ToLower", [], "Convert text to lowercase."),
        new("ToUpper", [], "Convert text to uppercase."),
        new("Trim", [], "Remove whitespace from both ends of text."),
        new("Where", ["predicate"], "Filter items using a predicate."),
        new("@BulletMode", ["mode"], "Select implicit or explicit bullet handling within this template."),
        new("@BulletStyle", ["styles…"], "Set the bullet style for each nesting level."),
        new("@DateFormat", ["[format]", "[mode]"], "Set or clear the default date format."),
        new("@DateTest", ["[pattern]"], "Set or clear the regular expression that identifies date fields."),
        new("@Debug", ["level"], "Set the tracing level for this template."),
        new("@DefaultIndent", ["[width]"], "Set or clear the default indentation width."),
        new("@EncodeDataFor", ["[format]"], "Set or clear encoding for substituted data values."),
        new("@Falsy", ["[pattern]"], "Set or clear the regular expression for false values."),
        new("@Include", ["subtemplate"], "Import annotations and definitions into this template's scope."),
        new("@MissingValue", ["[replacement]"], "Set the text used for missing values. Use {key} for the missing path."),
        new("@MultilineStyle", ["styles…"], "Set formatting for multiline values."),
        new("@ValueFunction", ["[name]"], "Select or clear an extension function for data lookups.")
    ];

    private static readonly Dictionary<string, Help> Intrinsics = Builtins.ToDictionary(help => help.Name, StringComparer.Ordinal);

    internal static Help? GetHelp(string name) => Intrinsics.GetValueOrDefault(name);
    internal static IEnumerable<string> Candidates(IReadOnlySet<string> extensions) =>
        Intrinsics.Keys.Concat(extensions).Distinct(StringComparer.Ordinal);

    internal enum Kind { Unknown, Intrinsic, Extension, Subtemplate }

    internal static Kind Classify(string name, IReadOnlySet<string> extensions)
    {
        if (!name.StartsWith('@') && extensions.Contains(name)) return Kind.Extension;
        if (Intrinsics.ContainsKey(name)) return Kind.Intrinsic;
        if (extensions.Contains(name)) return Kind.Extension;
        return name.StartsWith('#') ? Kind.Subtemplate : Kind.Unknown;
    }

    internal static IEnumerable<(string Name, SourceSpan Span)> Calls(
        SourceText source, IReadOnlyList<SyntaxToken> tokens)
    {
        foreach (SyntaxToken token in tokens)
        {
            if (token.Kind != "METHODNAME") continue;
            string name = token.Text[1..^1];
            int start = token.Span.Offset + 1;
            // Exclude the dot and opening parenthesis from the original span.
            yield return (name, source.OriginalSpan(start, token.Span.Length - 2));
        }
    }

    internal static HashSet<string> ReadExtensions(IEnumerable<string> configured, params string?[] roots)
    {
        var methods = new HashSet<string>(configured, StringComparer.Ordinal);
        foreach (string? root in roots.Distinct())
        {
            if (root is null) continue;
            string path = Path.Combine(root, "Extensions", "ExtensionRegistration.cs");
            try
            {
                if (!File.Exists(path)) continue;
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
                var registrations = tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Where(type => type.Identifier.ValueText == "TemplateExtensionRegistration")
                    .SelectMany(type => type.Members.OfType<MethodDeclarationSyntax>())
                    .Where(method => method.Identifier.ValueText == "Configure");
                foreach (var invocation in registrations.SelectMany(method => method.DescendantNodes().OfType<InvocationExpressionSyntax>()))
                {
                    if (invocation.Expression is not MemberAccessExpressionSyntax member
                        || member.Name.Identifier.ValueText is not ("AddMethod" or "AddAnnotation")) continue;
                    var arguments = invocation.ArgumentList.Arguments;
                    var name = arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == "name")
                        ?? arguments.FirstOrDefault(argument => argument.NameColon is null);
                    if (name?.Expression is LiteralExpressionSyntax literal && literal.Kind() == CSharpKind.StringLiteralExpression
                        && literal.Token.ValueText.StartsWith('@') == (member.Name.Identifier.ValueText == "AddAnnotation"))
                        methods.Add(literal.Token.ValueText);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not read extension registrations from '{path}': {error.Message}");
            }
        }

        return methods;
    }
}
