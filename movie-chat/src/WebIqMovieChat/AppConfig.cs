using System.Globalization;
using System.Text.Json;

namespace WebIqMovieChat;

public sealed record WebIqSettings(Uri BaseUrl, int MaxResponseLength, int MaxSources);
public sealed record OpenAiSettings(string Endpoint, string Deployment, string ApiVersion);
public sealed record PlanningSettings(string Mode, int MaxIterations, int MaxQueriesPerIteration, int MaxTotalQueries);
public sealed record ServerSettings(int Port, int SessionTtlMinutes, int MaxHistoryMessages);
public sealed record AppConfig(WebIqSettings WebIq, OpenAiSettings OpenAi, PlanningSettings Planning, ServerSettings Server)
{
    public static AppConfig From(IConfiguration configuration)
    {
        var mode = Text("QueryPlanning:Mode");
        if (mode is not ("initial" or "iterative"))
            throw new ConfigurationException("QueryPlanning:Mode must be initial or iterative.");

        var baseUrl = SafeUrls.Http(Text("WebIq:BaseUrl"), httpsOnly: true)
            ?? throw new ConfigurationException("WebIq:BaseUrl must be an HTTPS URL.");
        return new(new(baseUrl, Number("WebIq:MaxResponseLength", 1500, 500000), Number("WebIq:MaxSources", 1, 30)),
            new(Text("AzureOpenAI:Endpoint"), Text("AzureOpenAI:Deployment"), Text("AzureOpenAI:ApiVersion")),
            new(mode, Number("QueryPlanning:MaxIterations", 1, 5), Number("QueryPlanning:MaxQueriesPerIteration", 1, 8),
                Number("QueryPlanning:MaxTotalQueries", 1, 40, 8)),
            new(Number("Server:Port", 1, 65535), Number("Server:SessionTtlMinutes", 5, 1440),
                Number("Server:MaxHistoryMessages", 2, 40)));

        string Text(string key) => configuration[key]?.Trim() is { Length: > 0 } value
            ? value : throw new ConfigurationException($"Set {key} in appsettings.json or with dotnet user-secrets.");

        int Number(string key, int min, int max, int? defaultValue = null)
        {
            var value = configuration[key];
            if (value is null && defaultValue is int fallback)
                return fallback;
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max)
                return number;
            throw new ConfigurationException($"{key} must be an integer from {min} through {max}.");
        }
    }

    public static string Required(Func<string, string?> settings, string name) =>
        settings(name)?.Trim() is { Length: > 0 } value ? value :
        throw new ConfigurationException($"Set {name} with dotnet user-secrets or an environment variable before running.");

    public Uri ValidateOpenAi()
    {
        foreach (var (name, value) in new[] { ("Endpoint", OpenAi.Endpoint), ("Deployment", OpenAi.Deployment), ("ApiVersion", OpenAi.ApiVersion) })
        {
            if (value.Contains('<') || value.Contains('>'))
                throw new ConfigurationException($"Replace the AzureOpenAI:{name} placeholder using dotnet user-secrets.");
        }
        return SafeUrls.Http(OpenAi.Endpoint, httpsOnly: true)
            ?? throw new ConfigurationException("AzureOpenAI:Endpoint must be an HTTPS URL.");
    }
}

public sealed class ConfigurationException(string message) : Exception(message);

internal static class JsonFields
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static JsonElement Field(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    public static string? Text(this JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    public static string? Text(this JsonElement value, string name) => value.Field(name).Text();
    public static string Limit(this string value, int length)
    {
        if (value.Length <= length)
            return value;
        if (length > 0 && char.IsSurrogatePair(value[length - 1], value[length]))
            length--;
        return value[..length];
    }
}
