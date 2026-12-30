using System;
using System.IO;
using System.Text.Json;

public static class GeneratedTemplateProgram
{
    public static int Main(string[] args)
    {
        try
        {
            // Redirected text uses UTF-8 without changing the Windows console code page.
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            if (Console.IsErrorRedirected)
                Console.SetError(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });

            bool reportMissing = false;
            string? template = null, dataFile = null, dataRoot = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--template" && template is null && i + 1 < args.Length) template = args[++i];
                else if (args[i] == "--data-file" && dataFile is null && i + 1 < args.Length) dataFile = args[++i];
                else if (args[i] == "--data-root" && dataRoot is null && i + 1 < args.Length) dataRoot = args[++i];
                else if (args[i] == "--report-missing") reportMissing = true;
                else if (args[i] == "--help") { Console.WriteLine("Usage: --template NAME [--data-file FILE] [--data-root DIRECTORY] [--report-missing]"); return 0; }
                else throw new ArgumentException("Unknown or incomplete argument: " + args[i]);
            }
            if (template is null) throw new ArgumentException("Specify --template NAME.");
            using JsonDocument? data = dataFile is null ? null : JsonDocument.Parse(File.ReadAllText(dataFile));
            int exitCode = 0;
            string result = GeneratedTemplates.Render(template, data?.RootElement, dataRoot,
                reportError: message => { Console.Error.WriteLine(message); exitCode = 1; },
                diagnostics: diagnostic =>
                {
                    if (diagnostic.Kind != TemplateDiagnosticKind.Error) Console.Error.WriteLine(diagnostic);
                }, reportMissing: reportMissing);
            Console.Write(result);
            return exitCode;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }
}
