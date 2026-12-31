using System.Diagnostics;
using System.Text.Json;
using TextTemplate.Compiler;
using TextTemplate.Compiler.Generation;

namespace TextTemplate.Tests;

public sealed class GenerationTests
{
    private static string Repository()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName, "TextTemplate.slnx"))) path = path.Parent;
        return path?.FullName ?? throw new InvalidOperationException("Repository not found.");
    }

    private static (int Exit, string Output, string Error) BuildRunner(string directory,
        string project = "GeneratedTemplates.csproj", params string[] properties)
        => Run("dotnet", directory, ["build", Path.Combine(Repository(), "src/TextTemplate.Runner"),
            "--nologo", "--artifacts-path", Path.Combine(directory, "obj/runner"), "-o", "bin/runner",
            "-p:TemplateProject=" + Path.Combine(directory, project), .. properties]);

    private static (int Exit, string Output, string Error) Run(string file, string directory, params string[] arguments)
        => RunInTimeZone("UTC", file, directory, arguments);

    private static (int Exit, string Output, string Error) RunInTimeZone(string? zone, string file, string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo(file)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        info.Environment["TZ"] = zone ?? "UTC";
        info.Environment["TEXTTEMPLATE_TIMEZONE"] = zone;
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000)) { process.Kill(true); throw new Exception("Process timed out: " + file); }
        return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }
    private static void Match(string expected, string actual, string name)
    {
        if (expected == actual) return;
        int i = 0; while (i < Math.Min(expected.Length, actual.Length) && expected[i] == actual[i]) i++;
        Assert.Fail($"{name}: first mismatch at {i}; expected {JsonSerializer.Serialize(expected[Math.Max(0, i - 25)..Math.Min(expected.Length, i + 65)])}; actual {JsonSerializer.Serialize(actual[Math.Max(0, i - 25)..Math.Min(actual.Length, i + 65)])}");
    }

    [Fact]
    public void ExternalExamplesMatchNodeIncludingErrors()
    {
        string repository = Repository();
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-externals-" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(root, "input"), output = Path.Combine(root, "generated");
        Directory.CreateDirectory(Path.Combine(input, "templates"));
        Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
        try
        {
            using var cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "tests/node-reference/externals-cases.json")));
            foreach (var item in cases.RootElement.EnumerateArray())
                File.WriteAllText(Path.Combine(input, "templates", item.GetProperty("name").GetString() + ".template"), item.GetProperty("script").GetString());
            Assert.Equal(0, Program.Main(["--root", input, "--output", output, "--project-name", "Documents", "--namespace", "Sample.Documents"]));
            string extensions = Directory.CreateDirectory(Path.Combine(root, "Extensions")).FullName;
            File.Copy(Path.Combine(repository, "Extensions/Externals.cs"), Path.Combine(extensions, "Externals.cs"));
            File.WriteAllText(Path.Combine(extensions, "ExtensionRegistration.cs"),
                "namespace Sample.Documents;\n" + File.ReadAllText(Path.Combine(repository, "Extensions/ExtensionRegistration.cs")));
            var build = BuildRunner(output, "Documents.csproj", "-p:TemplateNamespace=Sample.Documents");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            foreach (var item in cases.RootElement.EnumerateArray())
            {
                string name = item.GetProperty("name").GetString()!;
                string data = Path.Combine(root, "data.json");
                File.WriteAllText(data, item.GetProperty("data").GetRawText());
                var node = Run("node", repository, "tools/node-reference/cli.mjs", "--template-text", item.GetProperty("script").GetString()!, "--data-file", data);
                var actual = Run("dotnet", output, "bin/runner/TextTemplate.Runner.dll", "--template", name, "--data-file", data);
                Assert.Equal(item.GetProperty("exitCode").GetInt32(), node.Exit);
                Assert.Equal(node.Exit, actual.Exit);
                var expected = item.GetProperty("expected");
                Match(expected.ValueKind == JsonValueKind.String ? expected.GetString()! : expected.GetRawText(), node.Output, name + " Node");
                Match(node.Output, actual.Output, name + " " + item.GetRawText());
                foreach (var error in item.GetProperty("errors").EnumerateArray())
                    Assert.Contains(error.GetString()!, actual.Error);
                if (actual.Exit != 0) Assert.Contains(".cs:", actual.Error);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HostDataResolverMatchesNodeAndCachesOnlyWithinOneRender()
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-resolver-" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(root, "input"), output = Path.Combine(root, "generated");
        Directory.CreateDirectory(Path.Combine(input, "templates"));
        Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
        try
        {
            const string greeting = "Hello {firstName}!";
            File.WriteAllText(Path.Combine(input, "templates", "greeting.template"), greeting);
            string personFile = Path.Combine(Repository(), "reference/data/simpledata.json");
            var greetingNode = Run("node", Repository(), "tools/node-reference/cli.mjs", "--template-text", greeting, "--data-file", personFile);
            Assert.True(greetingNode.Exit == 0, greetingNode.Error);
            const string script = "{'/data/people':[{firstName}]}|{'/data/people':[{firstName}]}";
            File.WriteAllText(Path.Combine(input, "templates", "people.template"), script);
            File.WriteAllText(Path.Combine(input, "templates", "remote.template"), "{'https://example.invalid/person':[{firstName}]}");
            File.WriteAllText(Path.Combine(input, "templates", "lazy.template"), "{missing=>[{'/data/people':[{firstName}]}],[safe]}");
            var node = Run("node", Repository(), "tools/node-reference/cli.mjs", "--template-text", script, "--report-json");
            Assert.True(node.Exit == 0, node.Error);
            using var report = JsonDocument.Parse(node.Output);
            var resource = Assert.Single(report.RootElement.GetProperty("resources").EnumerateArray());
            Assert.Equal("/data/people", resource.GetProperty("path").GetString());
            File.WriteAllText(Path.Combine(input, "people.json"), resource.GetProperty("data").GetRawText());
            Assert.Equal(0, Program.Main(["--root", input, "--output", output]));
            Directory.CreateDirectory(Path.Combine(root, "Extensions"));
            File.WriteAllText(Path.Combine(root, "Extensions", "Host.cs"), """
                using System;
                using System.IO;
                using System.Text.Json;

                public record Person(string firstName);
                public static class Host
                {
                    public static void Main(string[] args)
                    {
                        string personJson = File.ReadAllText(args[1]);
                        using var personDoc = JsonDocument.Parse(personJson);
                        var person = JsonSerializer.Deserialize<Person>(personJson)!;
                        object boxed = personJson;
                        JsonElement? element = personDoc.RootElement;
                        foreach (string rendered in new[] {
                            GeneratedTemplates.Render("greeting", personJson),
                            GeneratedTemplates.Render("greeting", boxed),
                            GeneratedTemplates.Render("greeting", personDoc),
                            GeneratedTemplates.Render("greeting", personDoc.RootElement),
                            GeneratedTemplates.Render("greeting", element),
                            GeneratedTemplates.Render("greeting", person),
                            GeneratedTemplates.Render("greeting", new { person.firstName }),
                            GeneratedTemplates.Render("greeting", new System.Collections.Generic.Dictionary<string, string> { ["firstName"] = person.firstName })
                        })
                            if (rendered != args[2]) throw new Exception("Unexpected greeting: " + rendered);
                        if (GeneratedTemplates.Render("greeting", null) != GeneratedTemplates.Render("greeting"))
                            throw new Exception("Null input changed rendering");
                        try { GeneratedTemplates.Render("greeting", "{invalid"); throw new Exception("Invalid JSON accepted"); }
                        catch (JsonException) { }
                        string json = File.ReadAllText(Path.Combine(args[0], "people.json"));
                        using var document = JsonDocument.Parse(json);
                        var people = JsonSerializer.Deserialize<Person[]>(json)!;
                        object[] responses = [json, document, document.RootElement, people, new { Result = json }];
                        foreach (object response in responses)
                        {
                            int calls = 0;
                            string text = GeneratedTemplates.Render("people", resolveData: url => {
                                if (url != "/data/people" || ++calls != 1) throw new Exception(url);
                                return response;
                            });
                            if (calls != 1) throw new Exception("Resolver was skipped");
                            Console.Write(text);
                        }
                        Console.Write(GeneratedTemplates.Render("people", dataRoot: args[0], resolveData: _ => null));
                        string remote = GeneratedTemplates.Render("remote", data: person, resolveData: url =>
                            url == "https://example.invalid/person" ? new Person("Ada") : null);
                        if (remote != "Ada") throw new Exception(remote);
                        if (GeneratedTemplates.Render("lazy", resolveData: _ => throw new Exception("Eager lookup")) != "safe")
                            throw new Exception("Unexpected branch");
                        try { GeneratedTemplates.Render("people", resolveData: _ => new { error = "unavailable" }); }
                        catch (InvalidOperationException e) when (e.Message == "unavailable") { return; }
                        throw new Exception("Resource error ignored");
                    }
                }
                """);
            var build = Run("dotnet", output, "build", "--nologo", "-p:OutputType=Exe", "-p:StartupObject=Host", "-o", "bin-output");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            var actual = Run("dotnet", output, "bin-output/GeneratedTemplates.dll", input, personFile, greetingNode.Output);
            Assert.True(actual.Exit == 0, actual.Error);
            Match(string.Concat(Enumerable.Repeat(report.RootElement.GetProperty("result").GetString(), 6)), actual.Output, script);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HandwrittenExtensionsOverrideMethodsAndControlEvaluation()
    {
        string repository = Repository();
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-extension-api-" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(root, "input"), output = Path.Combine(root, "generated");
        Directory.CreateDirectory(Path.Combine(input, "templates"));
        Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
        try
        {
            var scripts = new Dictionary<string, string>
            {
                ["custom"] = "{name.choose(name.UnregisteredOperand())}",
                ["upper"] = "{name.ToUpper(name.UnregisteredOperand())}",
                ["dataJson"] = "{name.ToJson(name.UnregisteredOperand())}",
                ["templateJson"] = "{[hello].ToJson(name.UnregisteredOperand())}",
                ["case"] = "{name.Case('a',name.UnregisteredOperand(),'other')}",
                ["shortCase"] = "{name.Case(name.UnregisteredOperand())}",
                ["group"] = "{name.GroupBy(name.UnregisteredOperand(),name.UnregisteredOperand())}",
                ["where"] = "{name.Where(name.UnregisteredOperand())}",
                ["count"] = "{name.Count()}",
                ["countPredicate"] = "{name.Count(name.UnregisteredOperand())}",
                ["index"] = "{name.Index(name.UnregisteredOperand())}",
                ["join"] = "{name.Join(name.UnregisteredOperand())}",
                ["named"] = "{name.#custom(name.UnregisteredOperand())}",
                ["repeated"] = "{name.twice(name.tick())}",
                ["lookup"] = "{[{name}|{[{name}].@ValueFunction()}|{name}].@ValueFunction('custom')}|{name}",
                ["annotation"] = "{[{name}|{missing}|{[{missing}].@MissingValue('inner')}].@Initialize(name.tick()).@Capture(name.ToLower())}|{name}\n{missing}\nend",
                ["annotationInclude"] = "{[{#message}].@Include('#pack')}",
                ["unknownAnnotation"] = "{[{name.tick()}].@Unregistered(name.tick())}",
                ["logProbe"] = "{name.Log(name.tick())}",
                ["logData"] = "{name.Log(pets)}",
                ["logError"] = "{name.Log('first','second')}",
                ["logMissing"] = "{person:[{missing.IfMissing('ok')}]}",
                ["unknown"] = "{name.unregistered(name.UnregisteredOperand())}"
            };
            foreach (var entry in scripts) File.WriteAllText(Path.Combine(input, "templates", entry.Key + ".template"), entry.Value);
            File.WriteAllText(Path.Combine(input, "subtemplates", "pack.template"),
                "[\nSubtemplates:\n{#message:[{missing}]}\n].@Initialize('ignored').@Capture('from include')");
            Assert.Equal(0, Program.Main(["--root", input, "--output", output]));
            string extensions = Path.Combine(root, "Extensions");
            Directory.CreateDirectory(extensions);
            File.WriteAllText(Path.Combine(extensions, "Probe.cs"), """
                using System;
                using System.Text.Json;
                public static class Probe
                {
                    public static void Main()
                    {
                        Console.Out.NewLine = "\n";
                        using var data = JsonDocument.Parse("{\"name\":\"Alice\"}");
                        int calls = 0;
                        var extensions = new TemplateExtensions()
                            .AddMethod("choose", call => call.Context.Lookup("name"))
                            .AddMethod("ToUpper", call => TemplateValue.From("override"))
                            .AddMethod("ToJson", call => TemplateValue.From("json"))
                            .AddMethod("Case", call => TemplateValue.From("case"))
                            .AddMethod("GroupBy", call => TemplateValue.From("group"))
                            .AddMethod("Where", call => TemplateValue.From("where"))
                            .AddMethod("Count", call => TemplateValue.From("count"))
                            .AddMethod("Index", call => TemplateValue.From("index"))
                            .AddMethod("Join", call => TemplateValue.From("join"))
                            .AddMethod("#custom", call => TemplateValue.From("named"))
                            .AddMethod("tick", call => TemplateValue.From((double)++calls))
                            .AddMethod("twice", call => {
                                _ = call.Arguments.ToString();
                                _ = call.Receiver.ToString();
                                _ = call.Context.ToString();
                                if (calls != 0) throw new Exception("Debug inspection evaluated arguments");
                                call.RequireArgumentCount(1);
                                return TemplateValue.From(call.Arguments.Evaluate(0).Render() + call.Arguments.Evaluate(0).Render());
                            })
                            .AddAnnotation("@Initialize", annotation => {
                                if (annotation.Arguments.Count != 1) throw new Exception("Expected deferred argument");
                                annotation.SetValueFunction(lookup => lookup.Name == "name"
                                    ? TemplateValue.From(lookup.DefaultValue().Render() + "!")
                                    : lookup.DefaultValue());
                            })
                            .AddAnnotation("@Capture", annotation => {
                                if (annotation.Arguments.Count != 1) throw new Exception("Expected one argument");
                                annotation.SetMissingValue(annotation.Arguments.Evaluate(0).Render());
                            })
                            .AddValueFunction("custom", lookup => {
                                _ = lookup.ToString();
                                return TemplateValue.From("[" + lookup.DefaultValue().Render() + "]");
                            });
                        foreach (string name in new[] { "custom", "upper", "dataJson", "templateJson", "case", "shortCase", "group", "where", "count", "countPredicate", "index", "join", "named", "repeated", "lookup" })
                            Console.WriteLine(GeneratedTemplates.Render(name, data.RootElement, extensions: extensions));
                        Console.WriteLine(GeneratedTemplates.Render("annotation", data.RootElement, extensions: extensions));
                        Console.WriteLine(GeneratedTemplates.Render("annotationInclude", data.RootElement, extensions: extensions));
                        try { GeneratedTemplates.Render("unknownAnnotation", data.RootElement, extensions: extensions); throw new Exception("Missing annotation accepted"); }
                        catch (NotImplementedException error) {
                            if (!error.Message.Contains("Annotation @Unregistered") || !error.Message.Contains(".cs:")) throw;
                        }
                        if (calls != 2) throw new Exception("Argument evaluation count");
                        var events = new System.Collections.Generic.List<TemplateDiagnostic>();
                        if (GeneratedTemplates.Render("logProbe", data.RootElement, extensions: extensions) != "Alice" || calls != 3)
                            throw new Exception("Log skipped an operand without a listener");
                        extensions.AddMethod("Log", call => TemplateValue.From("override"));
                        if (GeneratedTemplates.Render("logProbe", data.RootElement, extensions: extensions, diagnostics: events.Add) != "override" ||
                            calls != 3 || events.Count != 0) throw new Exception("Log override");
                        var input = new { name = "Alice", pets = new[] { new { id = 1 }, new { id = 2 } }, person = new { } };
                        if (GeneratedTemplates.Render("logData", input, diagnostics: events.Add) != "Alice" ||
                            events[0].Message != "[{\"id\":1},{\"id\":2}]") throw new Exception("Log data " + events[0]);
                        if (GeneratedTemplates.Render("logMissing", input, diagnostics: events.Add, reportMissing: true) != "ok" ||
                            events.Count != 2 || events[1].Kind != TemplateDiagnosticKind.MissingValue ||
                            !events[1].File.EndsWith("LogMissing.cs") || events[1].Line <= 0) throw new Exception("Missing event " + events[^1]);
                        try { GeneratedTemplates.Render("logError", input, diagnostics: events.Add); throw new Exception("Error suppressed"); }
                        catch (InvalidOperationException) { }
                        int errors = 0;
                        if (GeneratedTemplates.Render("logError", input, reportError: _ => errors++, diagnostics: events.Add) != "Alice" ||
                            errors != 1 || events.Count != 4 || events[2].Kind != TemplateDiagnosticKind.Error ||
                            events[3].Kind != TemplateDiagnosticKind.Error || events[2].Line <= 0 || events[2] != events[3])
                            throw new Exception("Error reporting");
                        events.Clear();
                        var failing = new TemplateExtensions().AddMethod("tick", _ => throw new Exception("host method failed"));
                        try {
                            GeneratedTemplates.Render("logProbe", input, extensions: failing, diagnostics: events.Add);
                            throw new Exception("Suppressed host method failure");
                        } catch (Exception error) when (error.Message == "host method failed") { }
                        if (events.Count != 1 || events[0].Kind != TemplateDiagnosticKind.Error ||
                            events[0].Message != "host method failed" || !events[0].File.EndsWith("LogProbe.cs") || events[0].Line <= 0)
                            throw new Exception("Host method error location");
                        int deliveries = 0;
                        try {
                            GeneratedTemplates.Render("logData", input, diagnostics: _ => { deliveries++; throw new Exception("host"); });
                            throw new Exception("Suppressed sink failure");
                        } catch (Exception error) when (error.Message == "host" && deliveries == 1) { }
                        var emptyContext = new EvaluationContext(null, new System.Collections.Generic.Dictionary<string, Func<EvaluationContext, object?>>(),
                            extensions: new TemplateExtensions()
                                .AddMethod("GroupBy", call => { call.RequireArgumentCount(0); return TemplateValue.From("empty"); })
                                .AddMethod("Where", call => { call.RequireArgumentCount(2); return TemplateValue.From("extra"); }));
                        var value = new TemplateValue(emptyContext, "input");
                        if (value.GroupBy(null, "key", []).Render() != "empty") throw new Exception("Empty arguments");
                        if (value.Where(_ => throw new Exception("evaluated"), () => throw new Exception("evaluated")).Render() != "extra") throw new Exception("Extra arguments");
                        // Registration is supplied per render, not global; defaults remain intact.
                        Console.WriteLine(GeneratedTemplates.Render("count", data.RootElement, extensions: new TemplateExtensions()));
                        try { GeneratedTemplates.Render("unknown", data.RootElement, extensions: extensions); throw new Exception("Missing registration accepted"); }
                        catch (NotImplementedException error) {
                            if (!error.Message.Contains("Call unregistered") || !error.Message.Contains(".cs:")) throw;
                        }
                        Console.WriteLine("OK");
                    }
                }
                """);
            var build = Run("dotnet", output, "build", "--nologo", "-p:OutputType=Exe", "-p:StartupObject=Probe");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            var actual = Run("dotnet", output, "bin/Debug/net10.0/GeneratedTemplates.dll");
            Assert.True(actual.Exit == 0, actual.Error);
            Assert.Equal("Alice\noverride\njson\njson\ncase\ncase\ngroup\nwhere\ncount\ncount\nindex\njoin\nnamed\n12\n[Alice]|Alice|[Alice]|Alice\nAlice!|alice!|inner|Alice\nend\nfrom include\n1\nOK\n", actual.Output);
            // Regeneration leaves the handwritten source intact and includes it again.
            string before = File.ReadAllText(Path.Combine(extensions, "Probe.cs"));
            Assert.Equal(0, Program.Main(["--root", input, "--output", output]));
            Assert.Equal(before, File.ReadAllText(Path.Combine(extensions, "Probe.cs")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LocalReferenceTemplatesMatchNode()
    {
        string repository = Repository();
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-collection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var parsed = new TextTemplateCompiler().CompileDirectory(Path.Combine(repository, "reference"));
            Assert.True(parsed.Success, string.Join("\n", parsed.Diagnostics));
            var generated = new CSharpEmitter().Generate(parsed.Document!);
            Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
            foreach (var file in generated.Files)
            {
                string path = Path.Combine(root, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Value);
            }
            File.WriteAllText(Path.Combine(root, "GeneratedTemplates.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>""");
            foreach (string extension in Directory.GetFiles(Path.Combine(repository, "Extensions"), "*.cs"))
                File.Copy(extension, Path.Combine(root, "Extension_" + Path.GetFileName(extension)));
            var build = BuildRunner(root);
            Assert.True(build.Exit == 0, build.Output + build.Error);
            string emptyData = Path.Combine(root, "empty.json");
            File.WriteAllText(emptyData, "{}");
            var failures = new List<string>();
            foreach (string source in Directory.GetFiles(Path.Combine(repository, "reference/templates"), "*.template").Order())
            {
                string name = Path.GetFileNameWithoutExtension(source);
                string data = Path.Combine(repository, "reference/data", name + ".json");
                if (!File.Exists(data)) data = emptyData;
                var expected = Run("node", repository, "tools/node-reference/cli.mjs", "--template", name,
                    "--template-root", "reference", "--data-file", data);
                var actual = Run("dotnet", root, "bin/runner/TextTemplate.Runner.dll", "--template", name,
                    "--data-file", data, "--data-root", Path.Combine(repository, "reference/data"));
                try
                {
                    Assert.True(expected.Exit == 0, name + " Node: " + expected.Error);
                    Assert.True(actual.Exit == 0, name + " C#: " + actual.Error);
                    string golden = File.ReadAllText(Path.Combine(repository, "tests/node-reference/collection-golden", name + ".txt"));
                    Match(golden.Replace("\r\n", "\n"), expected.Output, name + " Node golden input=" + data);
                    Match(expected.Output, actual.Output, name + " input=" + data);
                }
                catch (Exception error) { failures.Add(error.Message); }
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FluentTemplatesSupportAlternateBranchesAndManualEdits()
    {
        string repository = Repository();
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-fluent-" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(root, "input");
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(Path.Combine(input, "templates"));
        Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
        try
        {
            string simple = File.ReadAllText(Path.Combine(repository, "reference/templates/simple.template"));
            string birthdays = File.ReadAllText(Path.Combine(repository, "reference/templates/birthdays.template"));
            var cases = new Dictionary<string, string>
            {
                ["simple"] = simple,
                ["withPets"] = simple.Replace("petsx", "pets"),
                ["computedEncoding"] = "{[{'<b>'.EncodeFor('html')}].@EncodeDataFor('HTML'.ToLower())}",
                ["computedInclude"] = "{[{#message}].@Include('#PACK'.ToLower())}\nSubtemplates:\n{#pack:[\nSubtemplates:\n{#message:[hello]}\n]}",
                ["birthdays"] = birthdays,
                ["bySign"] = birthdays.Replace("'1'.#grouping()", "'2'.#grouping()"),
                ["ungrouped"] = birthdays.Replace("'1'.#grouping()", "'3'.#grouping()"),
                ["tests"] = File.ReadAllText(Path.Combine(repository, "reference/templates/tests.template")),
                ["helperNames"] = "{#Read} {#Collect} {#Field} {#Value} {#Subtemplate} {#RegisterEach}\nSubtemplates:\n{#Read:[r]}\n{#Collect:[c]}\n{#Field:[f]}\n{#Value:[v]}\n{#Subtemplate:[s]}\n{#RegisterEach:[d]}"
            };
            foreach (var entry in cases)
                File.WriteAllText(Path.Combine(input, "templates", entry.Key + ".template"), entry.Value);
            Assert.Equal(0, Program.Main(["--root", input, "--output", output]));
            string simpleCode = File.ReadAllText(Path.Combine(output, "Templates/Simple.cs"));
            string birthdayCode = File.ReadAllText(Path.Combine(output, "Templates/Birthdays.cs"));
            string testsCode = File.ReadAllText(Path.Combine(output, "Templates/Tests.cs"));
            Assert.Contains("Subtemplate(\"formatPet\")\n            .Call(\"anded\")", simpleCode);
            Assert.Contains("TemplateValue type = Read(\"type\")", simpleCode);
            Assert.Contains(".GroupBy(", birthdayCode);
            Assert.Contains(".OrderBy(", birthdayCode);
            Assert.Contains(".Render(", birthdayCode);
            Assert.Contains("Subtemplate(\"tests\")\n            .Assert(", testsCode);
            foreach (string code in new[] { simpleCode, birthdayCode, testsCode })
            {
                Assert.DoesNotContain("EvaluationContext.Invoke(", code);
                string executable = string.Join("\n", code.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                Assert.DoesNotContain(".template:", executable);
                Assert.DoesNotContain("\"dob.ToDate(", executable);
                Assert.DoesNotContain("private void defineSubtemplates", code);
                Assert.DoesNotContain(" ? ", code);
                Assert.True(code.IndexOf("internal TemplateContent Evaluate()", StringComparison.Ordinal) < 1000);
            }
            Assert.Contains("RegisterEach(definitions, \"formatPet\"", File.ReadAllText(Path.Combine(output, "Registration/Simple.cs")));
            var build = BuildRunner(output);
            Assert.True(build.Exit == 0, build.Output + build.Error);
            foreach (var entry in cases)
            {
                var node = Run("node", repository, "tools/node-reference/cli.mjs", "--template", entry.Key, "--template-root", input);
                var generated = Run("dotnet", output, "bin/runner/TextTemplate.Runner.dll", "--template", entry.Key,
                    "--data-root", Path.Combine(repository, "reference/data"));
                Assert.True(node.Exit == 0, entry.Key + ": " + node.Error);
                Assert.True(generated.Exit == 0, entry.Key + ": " + generated.Error);
                Match(node.Output, generated.Output, entry.Key + " input=" + entry.Value);
            }
            // Maintain the emitted C# alone: edit a named operation, rebuild, and run.
            string petsFile = Path.Combine(output, "Templates/WithPets.cs");
            string petsCode = File.ReadAllText(petsFile);
            Assert.Contains("a {type} named {name}", petsCode);
            File.WriteAllText(petsFile, petsCode.Replace("a {type} named {name}", "a {type} called {name}"));
            build = BuildRunner(output);
            Assert.True(build.Exit == 0, build.Output + build.Error);
            var edited = Run("dotnet", output, "bin/runner/TextTemplate.Runner.dll", "--template", "withPets");
            var expected = Run("node", repository, "tools/node-reference/cli.mjs", "--template-text",
                cases["withPets"].Replace("a {type} named {name}", "a {type} called {name}"));
            Assert.True(edited.Exit == 0, edited.Error);
            Assert.True(expected.Exit == 0, expected.Error);
            Match(expected.Output, edited.Output, "manual C# edit");
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("call-edges")]
    [InlineData("diagnostics")]
    [InlineData("structured-errors")]
    [InlineData("equality")]
    [InlineData("render-data")]
    [InlineData("context-values")]
    [InlineData("computed-include-annotation-gap")]
    [InlineData("include-scope")]
    [InlineData("replace-coercion")]
    [InlineData("index")]
    [InlineData("join-extended")]
    [InlineData("date-extended")]
    [InlineData("date-parsing")]
    [InlineData("date-encoding")]
    [InlineData("regex-extended")]
    [InlineData("regex-names")]
    [InlineData("where")]
    [InlineData("order")]
    [InlineData("date")]
    [InlineData("todate")]
    [InlineData("encoding")]
    [InlineData("group")]
    [InlineData("align")]
    [InlineData("list")]
    [InlineData("regex")]
    [InlineData("resource")]
    [InlineData("annotation")]
    [InlineData("ifmissing")]
    [InlineData("count")]
    [InlineData("count-predicate")]
    [InlineData("named-data")]
    [InlineData("switch")]
    [InlineData("compose")]
    [InlineData("multiline")]
    [InlineData("bullet")]
    [InlineData("dynamic-include")]
    public void RuntimeCasesMatchNode(string suite)
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-lists-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "templates"));
        Directory.CreateDirectory(Path.Combine(root, "subtemplates"));
        try
        {
            using var cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository(), "tests/node-reference/" + suite + "-cases.json")));
            foreach (var item in cases.RootElement.EnumerateArray())
            {
                File.WriteAllText(Path.Combine(root, "templates", item.GetProperty("name").GetString() + ".template"), item.GetProperty("script").GetString());
                if (item.TryGetProperty("shared", out var shared))
                    foreach (var entry in shared.EnumerateObject())
                        File.WriteAllText(Path.Combine(root, "subtemplates", entry.Name + ".template"), entry.Value.GetString());
            }
            var parsed = new TextTemplateCompiler().CompileDirectory(root);
            Assert.True(parsed.Success, string.Join("\n", parsed.Diagnostics));
            var generated = new CSharpEmitter().Generate(parsed.Document!);
            Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
            if (suite is "group" or "order")
            {
                Assert.Contains(suite == "group" ? ".GroupBy(" : ".OrderBy(", generated.Source);
                Assert.Contains("itemContext => itemContext.Lookup(\"k\")", generated.Source);
                Assert.DoesNotContain(suite == "group" ? "\"Call GroupBy\"" : "\"Call OrderBy\"", generated.Source);
            }
            foreach (var file in generated.Files)
            {
                string path = Path.Combine(root, "generated", file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Value);
            }
            File.WriteAllText(Path.Combine(root, "generated", "GeneratedTemplates.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>""");
            var build = BuildRunner(root, "generated/GeneratedTemplates.csproj");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            foreach (var item in cases.RootElement.EnumerateArray())
            {
                string zone = item.TryGetProperty("timezone", out var timezone) ? timezone.GetString()! : "UTC";
                string name = item.GetProperty("name").GetString()!;
                string resourceRoot = Path.Combine(root, "resources");
                Directory.CreateDirectory(resourceRoot);
                using (var resources = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository(), "reference/fixtures/data.json"))))
                    foreach (var resource in resources.RootElement.EnumerateObject())
                        File.WriteAllText(Path.Combine(resourceRoot, resource.Name + ".json"), resource.Value.GetRawText());
                string dataFile = Path.Combine(root, "data.json");
                File.WriteAllText(dataFile, item.GetProperty("data").GetRawText());
                var reference = RunInTimeZone(zone, "node", Repository(), "tools/node-reference/cli.mjs", "--template", name, "--template-root", root, "--data-file", dataFile);
                int expectedExit = item.TryGetProperty("exitCode", out var exitCode) ? exitCode.GetInt32() : 0;
                Assert.True(reference.Exit == expectedExit, reference.Error);
                // Node's zero-argument Case error includes a machine-specific stack trace.
                string referenceText = suite == "switch" && name == "case-short-zero"
                    ? reference.Output.Split('\n')[0] : reference.Output;
                Match(item.GetProperty("expected").GetString()!, referenceText, name + " reference");
                (int Exit, string Output, string Error) Render(string? overrideZone) =>
                    RunInTimeZone(overrideZone, "dotnet", root, "bin/runner/TextTemplate.Runner.dll", "--template", name, "--data-file", dataFile, "--data-root", resourceRoot);
                var actual = Render(zone);
                if (item.TryGetProperty("logs", out var expectedLogs))
                {
                    var report = RunInTimeZone(zone, "node", Repository(), "tools/node-reference/cli.mjs",
                        "--template", name, "--template-root", root, "--data-file", dataFile, "--report-json");
                    Assert.Equal(expectedExit, report.Exit);
                    using var trace = JsonDocument.Parse(report.Output);
                    string[] nodeLogs = trace.RootElement.GetProperty("debugLog").EnumerateArray()
                        .Select(entry => entry.GetString()!).Where(entry => entry.StartsWith("0\tlogging: ", StringComparison.Ordinal)).ToArray();
                    string[] logs = actual.Error.Split('\n').Where(line => line.StartsWith("Log ", StringComparison.Ordinal)).ToArray();
                    Assert.Equal(expectedLogs.GetArrayLength(), logs.Length);
                    Assert.Equal(nodeLogs.Length, logs.Length);
                    for (int i = 0; i < logs.Length; i++)
                    {
                        Assert.Matches(@"^Log .+\.cs:[1-9]\d* ", logs[i]);
                        string expectedLog = expectedLogs[i].GetString()!;
                        Assert.Contains(expectedLog, nodeLogs[i]);
                        Assert.EndsWith(" " + expectedLog, logs[i].TrimEnd());
                    }
                    Assert.DoesNotContain("MissingValue ", actual.Error);
                    if (name == "log-arity") Assert.Contains("too many arguments for Log()", actual.Error);
                    if (name == "log-lazy")
                    {
                        var traced = RunInTimeZone(zone, "dotnet", root, "bin/runner/TextTemplate.Runner.dll",
                            "--template", name, "--data-file", dataFile, "--report-missing");
                        Assert.Equal(0, traced.Exit);
                        Assert.Equal(actual.Output, traced.Output);
                        Assert.Contains("MissingValue ", traced.Error);
                        Assert.Contains("Missing value for absent", traced.Error);
                    }
                }
                if (suite == "switch" && expectedExit != 0 && name.StartsWith("case-short-", StringComparison.Ordinal))
                {
                    Assert.Contains("Too few arguments for the Case method", reference.Error);
                    Assert.Contains("Too few arguments for the Case method", actual.Error);
                }
                if (suite == "call-edges" && expectedExit == 2)
                    Assert.Contains("Unsupported resource path: /subtemplate/", reference.Error);
                // Approved language differences retain independent expectations for both runtimes.
                if (item.TryGetProperty("csharp", out var contextOutput))
                {
                    int contextExit = item.TryGetProperty("csharpExitCode", out var exit) ? exit.GetInt32() : expectedExit;
                    Assert.True(actual.Exit == contextExit, name + ": " + actual.Error);
                    Match(contextOutput.GetString()!, actual.Output, name + " C# output");
                    if (item.TryGetProperty("csharpError", out var diagnostic))
                    {
                        Assert.Contains(diagnostic.GetString()!, actual.Error);
                        Assert.Matches(@"\.cs:\d+:", actual.Error);
                    }
                    continue;
                }
                // Approved exception in COMPLETION.md. C# retains indirectly included definitions.
                if (suite == "dynamic-include" && name == "transitive-include-visibility")
                {
                    Assert.Contains("Subtemplate #hello not found", reference.Error);
                    Assert.True(actual.Exit == 0, actual.Error);
                    Match("world", actual.Output, name + " C#");
                    continue;
                }
                if (zone == "America/New_York" && expectedExit == 0)
                {
                    // Unset the override on a UTC host to exercise the generated default.
                    var defaultZone = Render(null);
                    Assert.True(defaultZone.Exit == 0, name + ": " + defaultZone.Error);
                    Match(reference.Output, defaultZone.Output, name + " default time zone");
                }
                Assert.True(actual.Exit == expectedExit, name + ": " + actual.Error);
                Match(expectedExit == 0 || item.TryGetProperty("preserveErrorOutput", out var preserve) && preserve.GetBoolean() ? reference.Output : "", actual.Output, name + " " + item.GetProperty("data").GetRawText());
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void GeneratedProgramRunsIndependentlyAndMatchesNode()
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-ab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string input = Path.Combine(root, "input"), isolated = Path.Combine(root, "isolated");
            Directory.CreateDirectory(Path.Combine(input, "templates")); Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
            Directory.CreateDirectory(isolated);
            var cases = new Dictionary<string, string>
            {
                ["greeting"] = "Hello {firstName}!",
                ["a-b"] = "Hyphen",
                ["aB"] = "Collision",
                ["class"] = "Keyword",
                ["StringComparer"] = "Runtime name collision",
                ["TemplateContent"] = "Content type name collision",
                ["TemplateDate"] = "Date type name collision",
                ["a_b"] = "Underscore",
                ["1class"] = "Digit",
                ["café"] = "Unicode",
                ["whitespace"] = "// first comment\nHello\r\n\t{firstName}`\n again\n",
                ["missing"] = "before\nremove {absent} suffix\nafter\n{empty}\n{nil}\nend",
                ["numbers"] = "{zero},{negative},{decimalValue},{small},{large},{yes},{no}",
                ["predicates"] = "{firstName=>[yes],[no]} {no=>[yes],[no]} {zero=>[yes],[no]} {absent=>[yes],[no]}",
                ["arrows"] = "before {absent->[hidden]} after\nremove {absent=>[hidden]} line\nend",
                ["logical"] = "{firstName & !absent} {(zero=0) | no} {absent|no&yes}",
                ["relations"] = "{decimalValue=1} {absent=other} {firstName!=absent} {zero<negative} {firstName>\"A\"}",
                ["quotes"] = "{\"line\\nnext\"} {\"quote\\\" and \\u263a\"} {'it\\'s'}",
                ["context"] = "{person:[{name} / {^.firstName}]} {person.name}",
                ["jsonContext"] = "{'{\"firstName\":\"Local\"}':[Hi {firstName}]}",
                ["fallback"] = "{absent:[not used],[fallback]}",
                ["subtemplates"] = "{#local} {#shared}\nSubtemplates:\n{#local:[Local {firstName}]}",
                ["nestedScope"] = "{#outer}\nSubtemplates:\n{#outer:[{#inner}\nSubtemplates:\n{#inner:[Inside {firstName}]}]}",
                ["inheritedLocals"] = "{person:[{#local} / {^.firstName}]} {firstName}\nSubtemplates:\n{#local:[{name}]}",
                ["scopeIsolation"] = "{#outer} {#local}\nSubtemplates:\n{#local:[Root {firstName}]}\n{#outer:[{person:[{#local}]}\nSubtemplates:\n{#local:[Inner {name}]}]}",
                ["rawQuotes"] = "Quotes \"\"\"\n\t{firstName}\n\nEnd\n",
                ["nameCollisions"] = "{#Evaluate} {#Get} {#class} {firstName} {firstName}\nSubtemplates:\n{#Evaluate:[Evaluate]}\n{#Get:[Get]}\n{#class:[Keyword]}",
                ["builtins"] = "{#Join} {#Builtins} {Builtins} {firstName.Join(',')}\nSubtemplates:\n{#Join:[template join]}\n{#Builtins:[template builtins]}",
                ["helperCollisions"] = "{#IsTruthy} {#MethodInput} {IsTruthy} {MethodInput} {firstName=>[yes],[no]} {firstName.Join(',')}\nSubtemplates:\n{#IsTruthy:[truth]}\n{#MethodInput:[input]}",
                ["registrationCollisions"] = "{#defineSubtemplates} {#ApplySubtemplate} {#SubtemplateInput} {#SubtemplateDefinitions} {ApplySubtemplate} {SubtemplateInput}\nSubtemplates:\n{#defineSubtemplates:[definition]}\n{#ApplySubtemplate:[application]}\n{#SubtemplateInput:[input]}\n{#SubtemplateDefinitions:[scope]}",
                ["birthdayComplete"] = "{'{\"fname\":\"Ada\",\"lname\":\"Lovelace\",\"date\":\"Dec 10\"}':[before\n{fname->[{fname} ]}{lname} {#date}\nafter]}\nSubtemplates:\n{#date:[{date}]}",
                ["birthdayOptionalNull"] = "{'{\"fname\":null,\"lname\":\"Lovelace\",\"date\":\"Dec 10\"}':[before\n{fname->[{fname} ]}{lname} {#date}\nafter]}\nSubtemplates:\n{#date:[{date}]}",
                ["birthdayRequiredNull"] = "{'{\"fname\":\"Ada\",\"lname\":null,\"date\":\"Dec 10\"}':[before\n{fname->[{fname} ]}{lname} {#date}\nafter]}\nSubtemplates:\n{#date:[{date}]}",
                ["birthdayRequiredAbsent"] = "{'{\"fname\":\"Ada\",\"date\":\"Dec 10\"}':[before\n{fname->[{fname} ]}{lname} {#date}\nafter]}\nSubtemplates:\n{#date:[{date}]}",
                ["birthdayNestedNull"] = "{'{\"fname\":\"Ada\",\"lname\":\"Lovelace\",\"date\":null}':[before\n{fname->[{fname} ]}{lname} {#date}\nafter]}\nSubtemplates:\n{#date:[{date}]}",
                ["typedBranches"] = "{yes=>'one','two'} {no=>'missing'} {yes->'text'} {yes=>'text',firstName} {yes=>[fragments]} {zero=0} {yes & !no}",
                ["keywordContext"] = "{person:[{class}]}",
                ["literalDelimiters"] = "{\"{{{{ }}}} \\\"\\\"\\\"\\\"\"}\n{firstName}\n",
                ["emptyInline"] = "a{:[]}b"
            };
            using var includeCases = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository(), "tests/node-reference/include-cases.json")));
            foreach (var item in includeCases.RootElement.EnumerateArray())
            {
                cases["include-" + item.GetProperty("name").GetString()!] = item.GetProperty("script").GetString()!;
                foreach (var shared in item.GetProperty("shared").EnumerateObject())
                    File.WriteAllText(Path.Combine(input, "subtemplates", shared.Name + ".template"), shared.Value.GetString());
            }
            foreach (var (name, text) in cases) File.WriteAllText(Path.Combine(input, "templates", name + ".template"), text);
            File.WriteAllText(Path.Combine(input, "subtemplates", "shared.template"), "[Shared {person.name}]");
            string data = """{"firstName":"Ada","person":{"name":"Grace","class":"Example"},"zero":0,"negative":-2,"decimalValue":1.8,"small":1e-7,"large":1e21,"yes":true,"no":false,"empty":"","nil":null}""";
            string dataFile = Path.Combine(isolated, "input.json"); File.WriteAllText(dataFile, data);
            var expected = new Dictionary<string, string>();
            foreach (string name in cases.Keys)
            {
                var reference = Run("node", Repository(), "tools/node-reference/cli.mjs", "--template", name, "--template-root", input, "--data-file", dataFile);
                Assert.True(reference.Exit == 0, name + ": " + reference.Error);
                expected[name] = reference.Output;
            }
            var parsed = new TextTemplateCompiler().CompileDirectory(input);
            Assert.True(parsed.Success, string.Join("\n", parsed.Diagnostics));
            var generated = new CSharpEmitter().Generate(parsed.Document!);
            Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
            Assert.DoesNotContain("SyntaxNode", generated.Source);
            Assert.DoesNotMatch(@"\bEvaluate\d+\b", generated.Source!);
            Assert.Contains("internal sealed partial class Greeting", generated.Source);
            Assert.Contains("internal TemplateContent Evaluate()", generated.Source);
            Assert.Contains("Line($\"Hello {firstName}!\")", generated.Source);
            Assert.Contains("private TemplateContent local()", generated.Source);
            string typedBranches = generated.Files["Templates/TypedBranches.cs"];
            Assert.Contains("string yesResult =", typedBranches);
            Assert.Contains("string? noResult =", typedBranches);
            Assert.Contains("string yesResult_2 =", typedBranches);
            Assert.Contains("TemplateValue yesResult_3 =", typedBranches);
            Assert.Contains("TemplateValue yesResult_4 =", typedBranches);
            Assert.Contains("bool content = EvaluationContext.Compare", typedBranches);
            Assert.Contains("bool content_2 =", typedBranches);
            Assert.DoesNotMatch(@"\b(?:Template_|Subtemplate_|Define_|InlineTemplate_L)\w*", generated.Source!);
            Assert.DoesNotMatch(@"\b\w+_L\d+_C\d+\b", generated.Source!);
            Assert.Contains("TemplateValue firstName = Read(\"firstName\");", generated.Source);
            Assert.Contains("private TemplateContent @class()", generated.Source);
            Assert.Contains("private TemplateContent Evaluate_2()", generated.Source);
            Assert.Contains("IsTruthy(\"firstName\")", generated.Source);
            Assert.Contains("Field(\"firstName\")", generated.Source);
            Assert.Contains("Support/TemplateValue.cs", generated.Files.Keys);
            Assert.Contains("=> Builtins.Join(", generated.Source);
            Assert.Contains("Support/Builtins.cs", generated.Files.Keys);
            Assert.Contains("Templates/Builtins_2.cs", generated.Files.Keys);
            Assert.Contains("private TemplateContent Join()", generated.Source);
            Assert.Contains("private TemplateContent Builtins_3()", generated.Source);
            Assert.DoesNotContain("protected static object? Join(", generated.Source);
            Assert.Contains("private TemplateContent IsTruthy_2()", generated.Source);
            Assert.Contains("private TemplateContent MethodInput_2()", generated.Source);
            Assert.Contains("Templates/AB_2.cs", generated.Files.Keys);
            Assert.Contains("Includes/Common.cs", generated.Files.Keys);
            Assert.Contains("internal sealed partial class Shared", generated.Source);
            Assert.Equal(generated.Source, new CSharpEmitter().Generate(parsed.Document!).Source);
            Assert.DoesNotContain("TextTemplate.Compiler.Parsing", generated.Source);
            Assert.Equal(generated.Files.Keys, new CSharpEmitter().Generate(parsed.Document!).Files.Keys);
            foreach (var (path, content) in generated.Files)
            {
                string target = Path.Combine(isolated, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, content);
            }
            File.WriteAllText(Path.Combine(isolated, "Standalone.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>""");
            var build = BuildRunner(isolated, "Standalone.csproj");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            // Execution cannot read the templates: only generated code and supplied data remain.
            Directory.Delete(input, true);
            foreach (var name in cases.Keys)
            {
                var actual = Run("dotnet", isolated, "bin/runner/TextTemplate.Runner.dll", "--template", name, "--data-file", dataFile);
                Assert.True(actual.Exit == 0, name + ": " + actual.Error);
                Match(expected[name], actual.Output, name);
            }
            var deps = File.ReadAllText(Path.Combine(isolated, "bin", "runner", "Standalone.deps.json"));
            Assert.DoesNotContain("TextTemplate", deps);
            // Extracted data files are actual input values, not the named fixture database.
            Assert.Contains("Support/TemplateContent.cs", generated.Files.Keys);
            foreach (string dataName in new[] { "nested", "escapeTest", "simpledata" })
            {
                string fixture = Path.Combine(Repository(), "reference", "data", dataName + ".json");
                var reference = Run("node", Repository(), "tools/node-reference/cli.mjs",
                    "--template-text", cases["greeting"], "--data-file", fixture);
                var actual = Run("dotnet", isolated, "bin/runner/TextTemplate.Runner.dll",
                    "--template", "greeting", "--data-file", fixture);
                Assert.True(reference.Exit == 0, reference.Error);
                Assert.True(actual.Exit == 0, actual.Error);
                Match(reference.Output, actual.Output, "greeting with " + fixture);
            }
            // Root lists project properties without repeating the whole root template.
            File.WriteAllText(dataFile, "[{\"firstName\":\"A\"},{\"firstName\":\"B\"}]");
            var list = Run("dotnet", isolated, "bin/runner/TextTemplate.Runner.dll", "--template", "greeting", "--data-file", dataFile);
            Assert.Equal(0, list.Exit); Assert.Equal("Hello A, B!", list.Output);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void EntireReferenceBuildsAndStubsFailOnlyWhenReached()
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-stubs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var parsed = new TextTemplateCompiler().CompileDirectory(Path.Combine(Repository(), "reference"));
            Assert.True(parsed.Success, string.Join("\n", parsed.Diagnostics));
            var generated = new CSharpEmitter().Generate(parsed.Document!);
            Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
            Assert.Contains("Includes/DoInclude.cs", generated.Files.Keys);
            Assert.Contains("Includes/Common.cs", generated.Files.Keys);
            Assert.DoesNotContain("This include unit requires unsupported execution features",
                generated.Files["Registration/Tests.cs"]);
            string simpledata = generated.Files["Templates/Simpledata.cs"];
            Assert.Contains("Subtemplate(\"xformatPet\")", simpledata);
            Assert.Contains(".Call(\"anded\")", simpledata);
            Assert.Contains(".Render(ForItem(item => item.renderAnded()))", simpledata);
            Assert.Contains("Registration/Simpledata.cs", generated.Files.Keys);
            Assert.Contains("annotatedContext => annotatedContext.Include", simpledata);
            Assert.Contains("annotatedContext => annotatedContext.Receiver(ForItem(", simpledata);
            Assert.DoesNotContain("EvaluationContext.Invoke(", simpledata);
            Assert.Contains("WithScope(defineSubtemplates,", simpledata);
            Assert.Contains("private void defineSubtemplates(SubtemplateDefinitions definitions)", generated.Files["Registration/Simpledata.cs"]);
            Assert.Contains("RegisterEach(definitions, \"formatPet\",", generated.Files["Registration/Simpledata.cs"]);
            Assert.Contains("TemplateValue petsResult =", simpledata);
            Assert.DoesNotContain("new Dictionary", simpledata);
            Assert.DoesNotContain("CallNamed(", simpledata);
            Assert.DoesNotContain(parsed.Document!.Sources.Keys, key => key.Contains("/Unimplemented/"));
            File.WriteAllText(Path.Combine(root, "Generated.cs"), generated.Source);
            File.Copy(Path.Combine(Repository(), "src/TextTemplate.Runner/Program.cs"), Path.Combine(root, "Runner.cs"));
            File.WriteAllText(Path.Combine(root, "Standalone.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><StartupObject>Probe</StartupObject></PropertyGroup></Project>""");
            // Compile every legacy template and subtemplate, including unfinished features.
            File.WriteAllText(Path.Combine(root, "Probe.cs"), """
                using System;
                public static class Probe {
                    public static void Main(string[] args) {
                        if (args.Length > 0 && args[0] == "--regex-probe") {
                            using var inputs = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(args[1]));
                            var results = new System.Collections.Generic.List<object>();
                            foreach (var item in inputs.RootElement.EnumerateArray()) {
                                var pattern = new TemplateRegex("/" + item.GetProperty("pattern").GetString() + "/" + item.GetProperty("flags").GetString(), "probe");
                                string text = item.GetProperty("text").GetString();
                                bool first = pattern.Test(text), second = pattern.Test(text);
                                string replacement = pattern.Replace(text, item.GetProperty("replacement").GetString());
                                bool third = pattern.Test(text);
                                results.Add(new { first, second, replacement, third });
                            }
                            Console.Write(System.Text.Json.JsonSerializer.Serialize(results));
                            return;
                        }
                        if (args.Length > 0 && args[0] == "--regex-errors") {
                            foreach (string literal in new[] { "/(/", "/a/gg", "/(?i)a/" }) {
                                try { _ = new TemplateRegex(literal, "sample.template:2:3"); throw new Exception("Invalid regex accepted."); }
                                catch (InvalidOperationException e) { if (!e.Message.Contains("sample.template:2:3")) throw; }
                            }
                            try { _ = new TemplateRegex("/(?<x>a)(?<x>b)/", "sample.cs:2"); throw new Exception("Invalid duplicate name accepted."); }
                            catch (InvalidOperationException e) { if (!e.Message.Contains("sample.cs:2")) throw; }
                            foreach (var method in new Func<object, object[], object>[] { Builtins.Contains, Builtins.StartsWith, Builtins.EndsWith }) {
                                try { method("abc", new object[] { new TemplateRegex("/a/", "probe") }); throw new Exception("Regex argument accepted."); }
                                catch (InvalidOperationException) { }
                            }
                            foreach (string mode in new[] { "html", "xml" }) {
                                var date = TemplateDate.Create("2024-03-15", null, true, "sample.cs:2");
                                try { Builtins.EncodeFor("sample.cs:2", date, mode); throw new Exception("Date accepted as a string encoder receiver."); }
                                catch (InvalidOperationException e) { if (!e.Message.Contains("string receiver")) throw; }
                            }
                            foreach (object input in new object[] { "0000-01-01", "0000-W01-1", "0000-001", "00000101", "+010000-01-01", "9999-12-31T24:00:00Z", "0001-01-01T00:00:00+01:00", "9999-W52-7", "uncharacterized date", -62135596800001d, 253402300800000d, new object[] { 2024d, 1d }, new System.Collections.Generic.Dictionary<string, object>() }) {
                                try { TemplateDate.Create(input, null, true, "sample.cs:2"); throw new Exception("Unsupported date accepted."); }
                                catch (NotImplementedException e) {
                                    if (!e.Message.Contains("NOTYETIMPLEMENTED") || !e.Message.Contains("sample.cs:2")) throw;
                                }
                            }
                            Console.Write("regex-errors-ok"); return;
                        }
                        if (args.Length > 0 && args[0] == "--casing-probe") {
                            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                            using var dump = args.Length > 1 ? System.IO.File.CreateText(args[1]) : null;
                            for (int code = 0; code <= 0x10ffff; code++) {
                                if (code >= 0xd800 && code <= 0xdfff) continue;
                                string text = char.ConvertFromUtf32(code);
                                string[] fields = [(string)Builtins.ToUpper(text), (string)Builtins.ToLower(text),
                                    NodeIdentifiers.IsStart(code) ? "1" : "0", NodeIdentifiers.IsContinue(code) ? "1" : "0"];
                                if (dump != null)
                                    dump.Write(System.Text.Json.JsonSerializer.Serialize(fields) + "\n");
                                else
                                    hash.AppendData(System.Text.Encoding.UTF8.GetBytes(fields[0] + "|" + fields[1] + "|" + fields[2] + fields[3] + "\n"));
                            }
                            if (dump == null) Console.Write(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
                            return;
                        }
                        if (args.Length > 0 && args[0] == "--content-probe") {
                            TemplateContent inner = EvaluationContext.Text($"value {true}");
                            TemplateContent outer = EvaluationContext.Text($"before {inner} after");
                            if (outer.Render() != "before value true after" || outer.ToString() != outer.Render())
                                throw new Exception("Content rendering failed.");
                            TemplateContent missing = EvaluationContext.Text($"{new EvaluationContext.Missing("absent")}");
                            if (missing.Render() != "" || EvaluationContext.Compose(missing) is not null)
                                throw new Exception("Missing content lost its internal distinction from empty text.");
                            TemplateContent nested = EvaluationContext.Text($"remove {missing} suffix\nkeep");
                            if (nested.Render() != "keep") throw new Exception("Nested content was flattened early.");
                            var values = new System.Collections.Generic.Dictionary<string, object?>();
                            for (int i = 0; i < 12; i++) values["field" + i] = new string('x', 200);
                            var data = new EvaluationContext.Data(values, null);
                            var child = new EvaluationContext.Data(new() { ["name"] = "Ada", ["nullable"] = null }, data);
                            values["child"] = child;
                            using (var json = System.Text.Json.JsonDocument.Parse(data.ToString())) {
                                if (json.RootElement.GetProperty("field11").GetString()!.Length != 200 ||
                                    json.RootElement.GetProperty("child").GetProperty("name").GetString() != "Ada" ||
                                    json.RootElement.GetProperty("child").TryGetProperty("Parent", out _))
                                    throw new Exception("JSON inspection truncated values or exposed parents.");
                            }
                            values["cycle"] = data;
                            if (!data.ToString().Contains("cyclic")) throw new Exception("Cycle not described.");
                            values.Remove("cycle");
                            values["missing"] = new EvaluationContext.Missing("absent");
                            if (!data.ToString().Contains("missing")) throw new Exception("Missing silently serialized as null.");
                            values.Remove("missing");
                            values["callback"] = (Func<object?>)(() => throw new Exception("Inspection executed code."));
                            if (!data.ToString().Contains("unsupported")) throw new Exception("Callback inspection should explain fallback.");
                            values.Remove("callback");
                            var context = new EvaluationContext(null, new());
                            using var mixed = System.Text.Json.JsonDocument.Parse("[0,false,null,{\"_\":\"record\"}]");
                            var collection = new EvaluationContext(mixed.RootElement, new());
                            if (collection.ToString() != "{\"_\":[0,false,null,{\"_\":\"record\"}]}")
                                throw new Exception("Collection inspection changed scalar or record shape: " + collection);
                            var typed = new TemplateValue(context, data);
                            if (typed.ToString() != data.ToString()) throw new Exception("Typed JSON display differs.");
                            if (new TemplateValue(context, "abc").Assert(() => new TemplateValue(context, "abc"), () => "ok").Raw is not "ok")
                                throw new Exception("Fluent methods did not accept typed arguments.");
                            if (new TemplateValue(context, nested).DebugView != "keep" || nested.DebugView != "keep")
                                throw new Exception("Debugger did not preview evaluated content.");
                            using var startupData = System.Text.Json.JsonDocument.Parse("{\"sign\":\"Aries\",\"group\":[{\"fname\":\"Zoe\",\"lname\":\"Zed\",\"dob\":\"2000-01-02\"},{\"fname\":\"Ada\",\"lname\":\"Alpha\",\"dob\":\"1990-03-04\"}]}");
                            var startup = new Startup(new EvaluationContext(startupData.RootElement, new()));
                            var signMethod = typeof(Startup).GetMethod("renderSign", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                            var signContent = (TemplateContent)signMethod.Invoke(startup, null)!;
                            var orderedRows = Array.Find(signContent.Fragments, fragment => fragment is EvaluationContext.RenderedList)!;
                            var orderedPreview = new TemplateValue(context, orderedRows).DebugView;
                            if (!orderedPreview.Contains("Ada Alpha (1990-03-04)") ||
                                orderedPreview.IndexOf("Ada Alpha", StringComparison.Ordinal) >= orderedPreview.IndexOf("Zoe Zed", StringComparison.Ordinal))
                                throw new Exception("Startup orderBy preview did not show sorted rendered rows: " + orderedPreview);
                            var rows = new EvaluationContext.RenderedList(new() { inner, outer });
                            var rowValue = new TemplateValue(context, rows);
                            string expectedPreview = new TemplateContent(new object?[] { rows }).Render();
                            if (rowValue.DebugView != expectedPreview || rowValue.DebugView != expectedPreview)
                                throw new Exception("Rendered-list debugger preview differs or changes across reads.");
                            values["content"] = inner;
                            using (var json = System.Text.Json.JsonDocument.Parse(data.DebugView))
                                if (json.RootElement.GetProperty("content").GetString() != "value true")
                                    throw new Exception("Data did not preview nested content as JSON text.");
                            values.Remove("content");
                            var cyclicFragments = new object?[1];
                            var cyclicContent = new TemplateContent(cyclicFragments);
                            cyclicFragments[0] = cyclicContent;
                            if (!cyclicContent.DebugView.Contains("cyclic")) throw new Exception("Content cycle not detected.");
                            var deferred = new TemplateContent(new object?[] { (Func<object?>)(() => throw new Exception("Preview invoked a callback.")) });
                            if (!deferred.DebugView.Contains("unsupported")) throw new Exception("Callback preview should explain fallback.");
                            var bulletContent = EvaluationContext.Text($"{context.CreateBullet("\n\u0001{.} ")}first");
                            string beforePreview = context.Render(_ => bulletContent)!;
                            _ = bulletContent.DebugView;
                            string afterPreview = context.Render(_ => bulletContent)!;
                            var control = new EvaluationContext(null, new());
                            if (control.Render(_ => bulletContent) != beforePreview || control.Render(_ => bulletContent) != afterPreview)
                                throw new Exception("Debug preview changed live numbering state.");
                            if (EvaluationContext.Text($"before {new TemplateValue(context, missing)} suffix\nkeep").Render() != "keep")
                                throw new Exception("Typed interpolation flattened missing content.");
                            Console.Write("content-ok");
                            return;
                        }
                        if (args.Length > 0) { Environment.ExitCode = GeneratedTemplateProgram.Main(args); return; }
                        try { GeneratedTemplates.Render("startup"); }
                        catch (NotImplementedException e) { Console.Write(e.Message); }
                    }
                }
                """);
            var build = Run("dotnet", root, "build", "--nologo", "-o", "output");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            var contentProbe = Run("dotnet", root, "output/Standalone.dll", "--content-probe");
            Assert.True(contentProbe.Exit == 0, contentProbe.Output + contentProbe.Error);
            Assert.Equal("content-ok", contentProbe.Output);
            var casingProbe = Run("dotnet", root, "output/Standalone.dll", "--casing-probe");
            Assert.True(casingProbe.Exit == 0, casingProbe.Error);
            const string unicodeProbe = "tests/node-reference/unicode-probe.mjs";
            var nodeCasing = Run("node", Repository(), unicodeProbe);
            Assert.True(nodeCasing.Exit == 0, nodeCasing.Error);
            // Captured from the Node 24.22.0 / Unicode 17.0 / ICU 78.3 probe.
            const string referenceHash = "347940009695f469898d820d91df674309179fa87176b2922ba7eb84fed81ad8";
            if (nodeCasing.Output != referenceHash || casingProbe.Output != referenceHash)
            {
                var versions = Run("node", Repository(), "-p",
                    "JSON.stringify(process.versions)");
                Assert.True(versions.Exit == 0, versions.Error);
                using var versionInfo = JsonDocument.Parse(versions.Output);
                var installed = versionInfo.RootElement;
                string unicode = installed.GetProperty("unicode").GetString()!;
                string runtime = $"Node {installed.GetProperty("node")}, Unicode {unicode}, ICU {installed.GetProperty("icu")}";
                string diagnosis = (nodeCasing.Output == referenceHash, casingProbe.Output == referenceHash) switch
                {
                    (false, true) => "Generated C# matches the baseline. Check the Node executable on PATH and its Unicode data.",
                    (true, false) => "Node matches the baseline. Check the generated NodeCasing and NodeIdentifiers tables.",
                    _ => "Both probes differ from the baseline. Check the runtime versions and probe inputs."
                };
                string differences = "Both live probes agree with each other.";
                if (nodeCasing.Output != casingProbe.Output)
                {
                    string dump = Path.Combine(root, "unicode.jsonl");
                    var write = Run("dotnet", root, "output/Standalone.dll", "--casing-probe", dump);
                    Assert.True(write.Exit == 0, write.Error);
                    var compare = Run("node", Repository(), unicodeProbe, dump);
                    Assert.True(compare.Exit == 0, compare.Error);
                    differences = compare.Output;
                }
                string message = $"Unicode casing and identifier mismatch. {diagnosis}\n" +
                    $"Reference (Node 24.22.0, Unicode 17.0, ICU 78.3): {referenceHash}\n" +
                    $"Installed ({runtime}): {nodeCasing.Output}\nGenerated C#: {casingProbe.Output}\n{differences}";
                if (casingProbe.Output == referenceHash && Version.TryParse(unicode, out var version) && version != new Version(17, 0))
                {
                    Console.WriteLine("WARNING: " + message);
                    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "unicode-warning.txt"), message);
                }
                else
                    Assert.Fail(message);
            }
            string regexInputs = Path.Combine(Repository(), "tests/node-reference/regex-engine-cases.json");
            var regexProbe = Run("dotnet", root, "output/Standalone.dll", "--regex-probe", regexInputs);
            Assert.True(regexProbe.Exit == 0, regexProbe.Error);
            var nodeRegex = Run("node", Repository(), "-e", """
                const inputs = require(process.argv[1]);
                process.stdout.write(JSON.stringify(inputs.map(item => {
                    const pattern = new RegExp(item.pattern, item.flags);
                    const first = pattern.test(item.text), second = pattern.test(item.text);
                    const replacement = item.text.replace(pattern, item.replacement);
                    const third = pattern.test(item.text);
                    return {first, second, replacement, third};
                })));
                """, regexInputs);
            Assert.True(nodeRegex.Exit == 0, nodeRegex.Error);
            using var regexActual = JsonDocument.Parse(regexProbe.Output);
            using var regexExpected = JsonDocument.Parse(nodeRegex.Output);
            for (int i = 0; i < regexExpected.RootElement.GetArrayLength(); i++)
                foreach (string field in new[] { "first", "second", "replacement", "third" })
                    Match(regexExpected.RootElement[i].GetProperty(field).ToString(), regexActual.RootElement[i].GetProperty(field).ToString(), "regex engine " + i + " " + field);
            var regexErrors = Run("dotnet", root, "output/Standalone.dll", "--regex-errors");
            Assert.True(regexErrors.Exit == 0, regexErrors.Error);
            Assert.Equal("regex-errors-ok", regexErrors.Output);
            Assert.Contains("Support/TemplateContent.cs", generated.Files.Keys);
            foreach (string dataName in new[] { "nested", "escapeTest", "simpledata" })
            {
                string dataFile = Path.Combine(Repository(), "reference/data", dataName + ".json");
                var reference = Run("node", Repository(), "tools/node-reference/cli.mjs", "--template", "simpledata", "--template-root", "reference", "--data-file", dataFile);
                var actual = Run("dotnet", root, "output/Standalone.dll", "--template", "simpledata", "--data-file", dataFile);
                Assert.True(reference.Exit == 0, reference.Error);
                Assert.True(actual.Exit == 0, actual.Error);
                Match(reference.Output, actual.Output, "simpledata with " + dataName);
            }
            string input = Path.Combine(root, "input");
            Directory.CreateDirectory(Path.Combine(input, "templates"));
            Directory.CreateDirectory(Path.Combine(input, "subtemplates"));
            File.WriteAllText(Path.Combine(input, "templates", "safe.template"), "{absent=>[{value.UnregisteredOperand()}],[safe]}");
            File.WriteAllText(Path.Combine(input, "templates", "stub.template"), "{value.UnregisteredOperand()}");
            generated = new CSharpEmitter().Generate(new TextTemplateCompiler().CompileDirectory(input).Document!);
            File.WriteAllText(Path.Combine(root, "Generated.cs"), generated.Source);
            File.WriteAllText(Path.Combine(root, "Probe.cs"), """
                using System;
                public static class Probe {
                    public static void Main() {
                        Console.Out.NewLine = "\n";
                        Console.WriteLine(GeneratedTemplates.Render("safe"));
                        try { GeneratedTemplates.Render("stub"); }
                        catch (NotImplementedException e) { Console.Write(e.Message); }
                    }
                }
                """);
            build = Run("dotnet", root, "build", "--nologo", "-o", "output");
            Assert.True(build.Exit == 0, build.Output + build.Error);
            var result = Run("dotnet", root, "output/Standalone.dll");
            Assert.Equal(0, result.Exit);
            Assert.StartsWith("safe\n", result.Output);
            Assert.Contains("Generated.cs:", result.Output);
            Assert.Contains("Call UnregisteredOperand", result.Output);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DirectoryProjectIsEditableAndSyntaxFailurePreservesFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-directory-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "templates"));
            Directory.CreateDirectory(Path.Combine(root, "subtemplates"));
            File.WriteAllText(Path.Combine(root, "templates", "hello.template"), "Hello {firstName}!");
            File.WriteAllText(Path.Combine(root, "templates", "other.template"), "Other");
            string output = Path.Combine(root, "Generated");
            Assert.Equal(0, Program.Main(["--root", root, "--output", output]));
            Assert.False(File.Exists(Path.Combine(output, "Program.cs")));
            string unit = Path.Combine(output, "Templates", "Hello.cs");
            File.WriteAllText(unit, File.ReadAllText(unit).Replace("Hello ", "Welcome "));
            var build = BuildRunner(output);
            Assert.True(build.Exit == 0, build.Output + build.Error);
            string data = Path.Combine(root, "input.json");
            File.WriteAllText(data, """{"firstName":"Ada"}""");
            var result = Run("dotnet", output, "bin/runner/TextTemplate.Runner.dll", "--template", "hello", "--data-file", data);
            Assert.Equal(0, result.Exit);
            Assert.Equal("Welcome Ada!", result.Output);
            var original = Directory.GetFiles(output, "*.cs", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText);
            File.WriteAllText(Path.Combine(root, "templates", "bad.template"), "{");
            Assert.Equal(1, Program.Main(["--root", root, "--output", output]));
            foreach (var (path, content) in original) Assert.Equal(content, File.ReadAllText(path));
            File.Delete(Path.Combine(root, "templates", "bad.template"));
            Assert.Equal(0, Program.Main(["--root", root, "--template", "hello", "--output", output]));
            Assert.DoesNotContain("Other.cs", File.ReadAllText(Path.Combine(output, "GeneratedTemplates.csproj")));
            Assert.True(File.Exists(Path.Combine(output, "Templates", "Other.cs")));
            build = Run("dotnet", output, "build", "--nologo");
            Assert.True(build.Exit == 0, build.Output + build.Error);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DefaultIsCSharpJsonIsOptionalAndSyntaxFailureIsNotPublished()
    {
        string root = Path.Combine(Path.GetTempPath(), "texttemplate-emitter-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "templates")); Directory.CreateDirectory(Path.Combine(root, "subtemplates"));
            File.WriteAllText(Path.Combine(root, "templates", "hello.template"), "Hello {firstName}");
            string output = Path.Combine(root, "Generated.cs");
            Assert.Equal(2, Program.Main(["--root", root, "--output", root, "--project-name", "../escape"]));
            Assert.Equal(2, Program.Main(["--root", root, "--output", output, "--namespace", "Bad.class"]));
            Assert.False(File.Exists(output));
            Assert.Equal(0, Program.Main(["--root", root, "--output", output]));
            Assert.Contains("public static class GeneratedTemplates", File.ReadAllText(output));
            string json = Path.Combine(root, "trees.json");
            Assert.Equal(0, Program.Main(["--root", root, "--format", "json", "--output", json]));
            Assert.True(JsonDocument.Parse(File.ReadAllText(json)).RootElement.GetProperty("sources").TryGetProperty("templates/hello.template", out _));
            byte[] original = File.ReadAllBytes(output);
            File.WriteAllText(Path.Combine(root, "templates", "unsupported.template"), "{firstName.UnregisteredOperand()}");
            Assert.Equal(0, Program.Main(["--root", root, "--output", output]));
            Assert.Contains("External(\"UnregisteredOperand\",", File.ReadAllText(output));
            Assert.Equal(0, Program.Main(["--root", root, "--template", "hello", "--output", output]));
            Assert.Equal(original, File.ReadAllBytes(output));
            File.WriteAllText(Path.Combine(root, "templates", "unsupported.template"), "{");
            Assert.Equal(1, Program.Main(["--root", root, "--template", "hello", "--output", output]));
            Assert.Equal(original, File.ReadAllBytes(output));
        }
        finally { Directory.Delete(root, true); }
    }
}
