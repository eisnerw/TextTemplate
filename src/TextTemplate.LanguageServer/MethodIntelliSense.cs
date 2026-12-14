using TextTemplate.Compiler.Parsing;

internal sealed class MethodIntelliSense(string text, bool shared, IReadOnlySet<string> extensions)
{
    internal (int Start, int End, string Prefix, bool IsMethod)? CompletionAt(int offset)
    {
        int start = offset;
        while (start > 0 && IsNamePart(text[start - 1])) start--;
        if (start > 0 && text[start - 1] is '@' or '#') start--;
        bool isMethod = start > 0 && text[start - 1] == '.';

        int end = offset;
        if (end == start && end < text.Length && text[end] is '@' or '#') end++;
        while (end < text.Length && IsNamePart(text[end])) end++;

        // Insert a temporary call in the prefix so the lexer can recognize the
        // method position even when the user has only typed the dot.
        string prefix = text[start..offset];
        if ((isMethod || prefix.StartsWith('#')) && IsInComment(offset - 1)) return null;
        if (!isMethod)
        {
            if (!prefix.StartsWith('#')) return null;
            var reference = Lex(text[..start] + "#CompletionProbe");
            return reference is { Length: >= 3 } && reference[^3].Kind == "POUND"
                && reference[^3].Span.Offset == start && reference[^2].Kind == "IDENTIFIER"
                ? (start, end, prefix, false) : null;
        }

        string marker = prefix.StartsWith('@') || prefix.StartsWith('#') ? prefix[..1] : "";
        var tokens = Lex(text[..start] + marker + "CompletionProbe(");
        if (tokens is null || tokens.Length < 3 || tokens[^2].Kind != "METHODNAME"
            || tokens[^2].Span.Offset != start - 1
            || tokens[^3].Kind is not ("IDENTIFIER" or "RP" or "RBRACKET" or "QUOTE" or "APOSTROPHE"
                or "NESTED_QUOTE" or "NESTED_APOSTROPHE"))
            return null;

        return (start, end, prefix, true);
    }

    internal IEnumerable<string> Completions(string prefix) =>
        MethodNames.Candidates(extensions)
            .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase);

    internal (string Name, SourceSpan Span)? MethodAt(int offset)
    {
        var source = new SourceText("", text);
        var tokens = Lex(text);
        if (tokens is null) return null;
        foreach (var (name, span) in MethodNames.Calls(source, tokens))
            if (offset >= span.Offset && offset < span.Offset + span.Length)
                return (name, span);
        return null;
    }

    internal (MethodNames.Help Help, int Argument)? SignatureAt(int offset)
    {
        if (IsInComment(offset - 1)) return null;
        var tokens = Lex(text[..offset]);
        if (tokens is null) return null;
        var frames = new Stack<Frame>();
        foreach (SyntaxToken token in tokens)
        {
            switch (token.Kind)
            {
                case "METHODNAME":
                    frames.Push(new(token.Text[1..^1]));
                    break;
                case "LP": case "LBRACKET": case "LBRACE":
                    frames.Push(new(null));
                    break;
                case "RBRACKETLP":
                    frames.TryPop(out _);
                    frames.Push(new(null));
                    break;
                case "RP": case "RBRACKET": case "RBRACE":
                    frames.TryPop(out _);
                    break;
                case "COMMA" when frames.TryPeek(out var frame):
                    frame.Argument++;
                    break;
            }
        }

        var call = frames.FirstOrDefault(frame => frame.Name is not null);
        return call?.Name is { } name && Describe(name).Help is { } help
            ? (help, call.Argument) : null;
    }

    internal (string? Detail, MethodNames.Help? Help) Describe(string name) =>
        MethodNames.Classify(name, extensions) switch
        {
            MethodNames.Kind.Intrinsic => (name.StartsWith('@') ? "Built-in annotation" : "Built-in method", MethodNames.GetHelp(name)),
            MethodNames.Kind.Extension => (name.StartsWith('@') ? "Extension annotation" : "Extension method", null),
            MethodNames.Kind.Subtemplate => ("Subtemplate method", null),
            _ => (null, null)
        };

    private sealed class Frame(string? name)
    {
        internal string? Name { get; } = name;
        internal int Argument { get; set; }
    }

    private SyntaxToken[]? Lex(string input)
    {
        try { return new TemplateLexer(new SourceText("", input), shared).Lex().Where(token => !token.IsTrivia).ToArray(); }
        catch (SyntaxException) { return null; }
    }

    private bool IsInComment(int offset)
    {
        if (offset < 0) return false;
        try
        {
            return new TemplateLexer(new SourceText("", text), shared).Lex(offset).Any(token =>
                token.IsTrivia && (token.Kind.Contains("COMMENT", StringComparison.Ordinal)
                    || token.Kind.EndsWith("SLASH_STAR", StringComparison.Ordinal))
                && offset >= token.Span.Offset && offset < token.Span.Offset + token.Span.Length);
        }
        catch (SyntaxException) { return false; }
    }

    private static bool IsNamePart(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';
}
