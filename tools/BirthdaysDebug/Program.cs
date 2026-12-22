using System.Text.Json;

Console.Write(GeneratedTemplates.Render("birthdays", resolveData: ResolveData));

static object? ResolveData(string url)
{
    return url switch
    {
        "/data/famousBirthdays" => JsonSerializer.Deserialize<JsonElement>(
            File.ReadAllText("reference/data/famousBirthdays.json")),
        _ => null
    };
}
