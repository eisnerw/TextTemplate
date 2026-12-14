using TextTemplate.Compiler.Parsing;

internal sealed class WorkspaceIndex(string workspaceRoot, IReadOnlyDictionary<string, string> openDocuments)
{
    private sealed class Scope(Scope? parent)
    {
        internal Scope? Parent { get; } = parent;
        internal List<Definition> Definitions { get; } = [];
        internal HashSet<Scope> Callers { get; } = [];
        internal Reference? Include { get; init; }
    }

    private sealed record SourceDocument(string Uri, string Category, SourceText Source, SyntaxNode Tree,
        IReadOnlyList<SyntaxToken> Tokens);
    private sealed record Definition(string Name, SourceDocument Source, SourceSpan Span, Scope Body)
    {
        internal Scope? ExportScope { get; set; }
    }
    private sealed record Reference(string Name, SourceSpan Span, Scope Scope);

    internal object[] FindDefinitions(string documentUri, string text, int line, int character, IReadOnlySet<string> extensionMethods)
    {
        string? documentPath = FilePath(documentUri);
        if (documentPath is null)
        {
            Console.Error.WriteLine($"Definition lookup could not convert the document URI to a file path: {documentUri}");
            return [];
        }
        if (!TryFindTemplateRoot(workspaceRoot, documentPath, out string templateRoot, out string currentCategory))
        {
            Console.Error.WriteLine($"Definition lookup could not discover a template root for '{documentPath}' under workspace root '{workspaceRoot}'. Document URI: {documentUri}");
            return [];
        }

        SourceDocument? current = Parse(templateRoot, documentUri, documentPath, currentCategory, text);
        if (current is null)
        {
            Console.Error.WriteLine($"Definition lookup could not parse '{documentPath}' under template root '{templateRoot}'.");
            return [];
        }
        int offset = OffsetAt(text, line, character);
        var index = BuildIndex(templateRoot, current, documentPath, extensionMethods);
        var references = index.References;
        Reference? reference = references.FirstOrDefault(candidate =>
            offset >= candidate.Span.Offset && offset <= candidate.Span.Offset + candidate.Span.Length);
        if (reference is null)
        {
            Console.Error.WriteLine($"Definition lookup found no subtemplate reference at line {line + 1}, column {character + 1} in '{documentPath}'.");
            return [];
        }

        var matches = index.FindMatches(reference);
        if (matches.Count == 0)
            Console.Error.WriteLine($"Definition lookup found no match for '#{reference.Name}' in '{documentPath}' under template root '{templateRoot}'.");

        return matches.Select(ToLocation).ToArray();
    }

    internal IEnumerable<(string Name, SourceSpan Span)> FindUnresolvedReferences(
        string templateRoot, string uri, string path, string category, SourceText source,
        SyntaxNode tree, IReadOnlyList<SyntaxToken> tokens, IReadOnlySet<string> extensionMethods)
    {
        var current = new SourceDocument(uri, category, source, tree, tokens);
        var index = BuildIndex(templateRoot, current, path, extensionMethods);
        foreach (Reference reference in index.References)
            if (index.FindMatches(reference).Count == 0)
                yield return (reference.Name, reference.Span);
    }

    internal IEnumerable<string> CompleteSubtemplates(string templateRoot, string uri, string text,
        int start, int end, bool isMethod, IReadOnlySet<string> extensionMethods)
    {
        if (FilePath(uri) is not { } path
            || !TryFindTemplateRoot(templateRoot, path, out _, out string category))
            return [];

        // Parse a complete reference in place of the name being edited so the
        // index can resolve the scope at the cursor.
        string probe = "#CompletionProbe";
        while (text.Contains(probe, StringComparison.Ordinal) || extensionMethods.Contains(probe))
            probe += "_";
        string call = isMethod && (end == text.Length || text[end] != '(') ? "()" : "";
        string input = text[..start] + probe + call + text[end..];
        var current = Parse(templateRoot, uri, path, category, input)
            ?? Parse(templateRoot, uri, path, category, input + "}");
        if (current is null && RemoveDanglingMethodDots(input, category == "subtemplates") is { } repaired)
            current = Parse(templateRoot, uri, path, category, repaired)
                ?? Parse(templateRoot, uri, path, category, repaired + "}");
        if (current is not null)
        {
            var index = BuildIndex(templateRoot, current, path, extensionMethods);
            var reference = index.References.FirstOrDefault(candidate => candidate.Span.Offset == start
                && candidate.Name == probe[1..]);
            if (reference is not null)
                return index.VisibleNames(reference).Select(name => "#" + name);
        }

        // A syntax error elsewhere in the buffer can prevent scope analysis.
        var sharedIndex = new SymbolIndex(extensionMethods);
        foreach (var source in ReadWorkspaceSources(templateRoot, path, false))
            sharedIndex.Collect(source);
        return sharedIndex.SharedNames.Select(name => "#" + name);
    }

    private static string? RemoveDanglingMethodDots(string input, bool shared)
    {
        SyntaxToken[] tokens;
        try
        {
            tokens = new TemplateLexer(new SourceText("", input), shared).Lex()
                .Where(token => !token.IsTrivia).ToArray();
        }
        catch (SyntaxException) { return null; }

        // Keep source offsets for the completion probe and preserve the
        // receiver and its scope while a separate method call is being typed.
        char[]? repaired = null;
        for (int i = 1; i < tokens.Length - 1; i++)
        {
            if (tokens[i].Kind != "DOT"
                || tokens[i - 1].Kind is not ("IDENTIFIER" or "RP" or "RBRACKET" or "QUOTE" or "APOSTROPHE")
                || tokens[i + 1].Kind is not ("RBRACE" or "RP" or "COMMA" or "EOF"))
                continue;
            repaired ??= input.ToCharArray();
            repaired[tokens[i].Span.Offset] = ' ';
        }

        return repaired is null ? null : new string(repaired);
    }

    private SymbolIndex BuildIndex(string templateRoot, SourceDocument current, string currentPath,
        IReadOnlySet<string> extensionMethods)
    {
        var index = new SymbolIndex(extensionMethods);
        index.References.AddRange(index.Collect(current));
        if (index.References.Count == 0) return index;

        var references = new List<Reference>(index.References);
        foreach (SourceDocument source in ReadWorkspaceSources(templateRoot, currentPath, current.Category == "subtemplates"))
            references.AddRange(index.Collect(source));
        index.ConnectCallers(references);
        return index;
    }

    private IEnumerable<SourceDocument> ReadWorkspaceSources(string templateRoot, string currentPath, bool includeTemplates)
    {
        var texts = new Dictionary<string, (string Uri, string Category, string Text)>(PathComparer());
        string[] categories = includeTemplates ? ["subtemplates", "templates"] : ["subtemplates"];
        foreach (string category in categories)
        {
            string directory = Path.Combine(templateRoot, category);
            if (!Directory.Exists(directory)) continue;
            foreach (string file in Directory.EnumerateFiles(directory, "*.template", SearchOption.AllDirectories))
            {
                string path = Path.GetFullPath(file);
                if (PathComparer().Equals(path, currentPath)) continue;
                string uri = new Uri(path).AbsoluteUri;
                texts[path] = (uri, category, File.ReadAllText(path));
            }
        }

        foreach ((string openUri, string openText) in openDocuments)
        {
            string? path = FilePath(openUri);
            if (path is null || PathComparer().Equals(path, currentPath)
                || !TryFindTemplateRoot(templateRoot, path, out string openRoot, out string category)
                || !categories.Contains(category) || !PathComparer().Equals(openRoot, templateRoot)) continue;
            texts[Path.GetFullPath(path)] = (openUri, category, openText);
        }

        foreach (var (path, document) in texts)
            if (Parse(templateRoot, document.Uri, path, document.Category, document.Text) is { } source)
                yield return source;
    }

    private static SourceDocument? Parse(string templateRoot, string uri, string path, string category, string text)
    {
        try
        {
            string relative = Path.GetRelativePath(templateRoot, path).Replace('\\', '/');
            bool shared = category == "subtemplates";
            var source = new SourceText(relative, text);
            var parser = new TemplateParser(source, shared);
            return new(uri, category, source, parser.Parse(shared), parser.AllTokens);
        }
        catch (SyntaxException)
        {
            return null;
        }
    }

    private sealed class SymbolIndex(IReadOnlySet<string> extensionMethods)
    {
        internal List<Reference> References { get; } = [];
        private readonly List<Definition> shared = [];
        private readonly HashSet<string> localNames = new(StringComparer.Ordinal);

        internal IEnumerable<string> SharedNames => shared.Select(definition => definition.Name);

        internal IEnumerable<string> VisibleNames(Reference reference) =>
            SharedNames.Concat(localNames.Where(name => FindScoped(name, reference.Scope, []).Count != 0));

        internal IReadOnlyList<Definition> FindMatches(Reference reference)
        {
            var matches = FindScoped(reference.Name, reference.Scope, []);
            return matches.Count != 0 ? matches : shared.Where(definition => definition.Name == reference.Name).ToArray();
        }

        private IReadOnlyList<Definition> FindScoped(string name, Scope start, HashSet<(Scope, string)> active)
        {
            if (!active.Add((start, name))) return [];
            try
            {
                for (Scope? scope = start; scope is not null; scope = scope.Parent)
                {
                    var matches = FindInScope(name, scope, active);
                    if (matches.Count != 0) return matches;
                    matches = scope.Callers.SelectMany(caller => FindScoped(name, caller, active)).Distinct().ToArray();
                    if (matches.Count != 0) return matches;
                }

                return [];
            }
            finally
            {
                active.Remove((start, name));
            }
        }

        private IReadOnlyList<Definition> FindInScope(string name, Scope scope, HashSet<(Scope, string)> active)
        {
            var local = scope.Definitions.Where(definition => definition.Name == name).ToArray();
            if (local.Length != 0 || scope.Include is not { } include) return local;

            var targets = FindScoped(include.Name, include.Scope, active);
            if (targets.Count == 0) targets = shared.Where(definition => definition.Name == include.Name).ToArray();
            var exports = new List<Definition>();
            foreach (Definition target in targets)
            {
                for (Scope? exported = target.ExportScope; exported is not null && exported != target.Body; exported = exported.Parent)
                {
                    if (!active.Add((exported, name))) break;
                    IReadOnlyList<Definition> matches;
                    try { matches = FindInScope(name, exported, active); }
                    finally { active.Remove((exported, name)); }
                    if (matches.Count == 0) continue;
                    exports.AddRange(matches);
                    break;
                }
            }

            return exports.Distinct().ToArray();
        }

        internal void ConnectCallers(IReadOnlyList<Reference> references)
        {
            // A shared or local definition can inherit imports from its callers. Iterate
            // until calls enabled by those imports have also supplied their scopes.
            bool changed;
            do
            {
                changed = false;
                foreach (Reference reference in references)
                    foreach (Definition target in FindMatches(reference))
                        changed |= target.Body.Callers.Add(reference.Scope);
            }
            while (changed);
        }

        internal List<Reference> Collect(SourceDocument source)
        {
            var references = new List<Reference>();
            var root = new Scope(null);
            if (source.Category == "subtemplates" && FilePath(source.Uri) is { } path)
            {
                var definition = new Definition(Path.GetFileNameWithoutExtension(path), source, source.Tree.Span, root);
                shared.Add(definition);
                definition.ExportScope = Visit(source.Tree.Children[0], root);
            }
            else Visit(source.Tree, root);
            return references;

            static bool IsDefinition(SyntaxNode node) =>
                node.Kind == SyntaxKind.Context && node.Value == "explicit"
                && node.Children[0].Kind == SyntaxKind.NamedSubtemplate;

            void AddDefinitions(IEnumerable<SyntaxNode> nodes, Scope scope)
            {
                foreach (SyntaxNode node in nodes)
                {
                    if (IsDefinition(node))
                    {
                        var name = node.Children[0];
                        var definition = new Definition(name.Value!, source, name.Span, new Scope(scope));
                        scope.Definitions.Add(definition);
                        localNames.Add(definition.Name);
                        definition.ExportScope = Visit(node.Children[1], definition.Body);
                    }
                    else Visit(node, scope);
                }
            }

            Scope? Visit(SyntaxNode node, Scope scope)
            {
                switch (node.Kind)
                {
                    case SyntaxKind.SubtemplateSection:
                        AddDefinitions(node.Children, scope);
                        return null;
                    case SyntaxKind.InlineTemplate:
                        var body = new Scope(scope);
                        // The frozen lexer can consume the newline after '['. Include
                        // preprocessing treats an exposed leading marker as a section.
                        if (node.Children.FirstOrDefault() is { Kind: SyntaxKind.Text, Value: "Subtemplates:" }
                            && node.Children.Skip(1).All(child => IsDefinition(child)
                                || child.Kind is SyntaxKind.Whitespace or SyntaxKind.NewLine))
                            AddDefinitions(node.Children.Skip(1), body);
                        else
                            foreach (SyntaxNode child in node.Children) Visit(child, body);
                        return body;
                    case SyntaxKind.NamedSubtemplate:
                        references.Add(new(node.Value!, node.Span, scope));
                        return null;
                    case SyntaxKind.Call:
                        return VisitCalls(node, scope);
                    default:
                        foreach (SyntaxNode child in node.Children) Visit(child, scope);
                        return null;
                }
            }

            Scope? VisitCalls(SyntaxNode receiver, Scope scope)
            {
                var calls = new Stack<SyntaxNode>();
                while (receiver.Kind == SyntaxKind.Call)
                {
                    calls.Push(receiver);
                    receiver = receiver.Children[0];
                }

                // Annotations run in source order before evaluating their template receiver.
                if (receiver.Kind is SyntaxKind.InlineTemplate or SyntaxKind.NamedSubtemplate)
                {
                    foreach (SyntaxNode call in calls.Where(call => call.Value == "@Include"))
                    {
                        foreach (SyntaxNode argument in call.Children.Skip(1)) Visit(argument, scope);
                        var args = call.Children.Skip(1).SelectMany(group => group.Children).ToArray();
                        if (args is not [{ Kind: SyntaxKind.String, Value: { Length: > 3 } literal }] || literal[1] != '#')
                            continue;
                        var includeArgument = args[0];
                        SourceSpan span = source.Source.OriginalSpan(includeArgument.Span.Offset + 1, includeArgument.Span.Length - 2);
                        var include = new Reference(literal[2..^1], span, scope);
                        references.Add(include);
                        scope = new Scope(scope) { Include = include };
                    }
                }

                var exported = Visit(receiver, scope);
                foreach (SyntaxNode call in calls)
                {
                    if (call.Value is { } name && name.StartsWith('#') && !extensionMethods.Contains(name))
                    {
                        int receiverEnd = call.Children[0].Span.Offset + call.Children[0].Span.Length;
                        SyntaxToken? token = source.Tokens.FirstOrDefault(token =>
                            token.Kind == "METHODNAME" && token.Span.Offset >= receiverEnd
                            && token.Span.Offset < call.Span.Offset + call.Span.Length
                            && token.Text == "." + name + "(");
                        if (token is not null)
                            references.Add(new(name[1..], source.Source.OriginalSpan(token.Span.Offset + 1, token.Span.Length - 2), scope));
                    }
                    if (call.Value != "@Include" || receiver.Kind is not (SyntaxKind.InlineTemplate or SyntaxKind.NamedSubtemplate))
                        foreach (SyntaxNode argument in call.Children.Skip(1)) Visit(argument, scope);
                }

                return exported;
            }
        }
    }

    private static object ToLocation(Definition definition)
    {
        string text = definition.Source.Source.Original;
        var span = definition.Span;
        return new
        {
            uri = definition.Source.Uri,
            range = new
            {
                start = PositionAt(text, span.Offset),
                end = PositionAt(text, span.Offset + span.Length)
            }
        };
    }

    internal static bool TryFindTemplateRoot(string workspaceRoot, string path, out string templateRoot, out string category)
    {
        string fullRoot = Path.GetFullPath(workspaceRoot);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        while (directory is not null && IsWithinRoot(fullRoot, directory))
        {
            string name = Path.GetFileName(directory);
            if (name is "templates" or "subtemplates")
            {
                string? candidate = Directory.GetParent(directory)?.FullName;
                string sibling = name == "templates" ? "subtemplates" : "templates";
                if (candidate is not null && IsWithinRoot(fullRoot, candidate)
                    && Directory.Exists(Path.Combine(candidate, sibling)))
                {
                    templateRoot = candidate;
                    category = name;
                    return true;
                }
            }
            if (PathComparer().Equals(directory, fullRoot)) break;
            directory = Directory.GetParent(directory)?.FullName;
        }

        templateRoot = "";
        category = "";
        return false;
    }

    private static bool IsWithinRoot(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    internal static string? FilePath(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) return null;

        string path = parsed.LocalPath;
        // VS Code can send an escaped drive colon, which Uri decodes as /c:/....
        if (OperatingSystem.IsWindows() && path.Length >= 4 && path[0] == '/'
            && char.IsAsciiLetter(path[1]) && path[2] == ':' && path[3] == '/')
        {
            return path[1..];
        }
        return path;
    }

    internal static int OffsetAt(string text, int line, int character)
    {
        int offset = 0;
        for (int currentLine = 0; currentLine < line && offset < text.Length; currentLine++)
        {
            while (offset < text.Length && text[offset] is not ('\r' or '\n')) offset++;
            if (offset < text.Length && text[offset] == '\r') offset++;
            if (offset < text.Length && text[offset] == '\n') offset++;
        }

        int end = offset;
        while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        return offset + Math.Clamp(character, 0, end - offset);
    }

    private static object PositionAt(string text, int offset)
    {
        int line = 0;
        int character = 0;
        for (int index = 0; index < Math.Clamp(offset, 0, text.Length); index++)
        {
            if (text[index] == '\r')
            {
                if (index + 1 < offset && text[index + 1] == '\n') index++;
                line++;
                character = 0;
            }
            else if (text[index] == '\n')
            {
                line++;
                character = 0;
            }
            else character++;
        }
        return new { line, character };
    }

    private static StringComparer PathComparer()
        => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
