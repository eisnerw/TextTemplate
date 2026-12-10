using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TextTemplate.Compiler.Parsing;
using CSharpKind = Microsoft.CodeAnalysis.CSharp.SyntaxKind;

internal static class MethodNames
{
    // Names are case-sensitive. This is the legacy interpreter's callMethod catalog,
    // including annotations and methods still awaiting full standalone support.
    private static readonly HashSet<string> Intrinsics = new(StringComparer.Ordinal)
    {
        "Align", "Assert", "Case", "Compose", "Contains", "Count", "EncodeFor", "EndIndexOf",
        "EndsWith", "GreaterThan", "GroupBy", "IfMissing", "Index", "IndexOf", "Join",
        "LastIndexOf", "LessThan", "Log", "Matches", "OrderBy", "Replace", "StartsWith",
        "Substr", "ToDate", "ToJson", "ToLower", "ToUpper", "Trim", "Where",
        "@BulletMode", "@BulletStyle", "@DateFormat", "@DateTest", "@Debug", "@DefaultIndent",
        "@EncodeDataFor", "@Falsy", "@Include", "@MissingValue", "@MultilineStyle", "@ValueFunction"
    };

    internal enum Kind { Unknown, Intrinsic, Extension, Subtemplate }

    internal static Kind Classify(string name, IReadOnlySet<string> extensions)
    {
        if (!name.StartsWith('@') && extensions.Contains(name)) return Kind.Extension;
        if (Intrinsics.Contains(name)) return Kind.Intrinsic;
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
