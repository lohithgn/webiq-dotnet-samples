using System.Text.Json;

namespace WebIqMovieChat;

public sealed record WebIqSettings(Uri BaseUrl, int MaxResponseLength, int MaxSources);
public sealed record OpenAiSettings(string Endpoint, string Deployment, string ApiVersion);
public sealed record PlanningSettings(string Mode, int MaxIterations, int MaxQueriesPerIteration, int MaxTotalQueries);
public sealed record ServerSettings(int Port, int SessionTtlMinutes, int MaxHistoryMessages);
public sealed record AppConfig(WebIqSettings WebIq, OpenAiSettings OpenAi, PlanningSettings Planning, ServerSettings Server)
{
    public static AppConfig Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var mode = Text("query_planning.mode");
        if (mode is not ("initial" or "iterative"))
            throw new ConfigurationException("query_planning.mode must be initial or iterative.");

        var baseUrl = SafeUrls.Http(Text("webiq.base_url"), httpsOnly: true)
            ?? throw new ConfigurationException("webiq.base_url must be an HTTPS URL.");
        return new(new(baseUrl, Number("webiq.max_response_length", 1500, 500000), Number("webiq.max_sources", 1, 30)),
            new(Text("azure_openai.endpoint"), Text("azure_openai.deployment"), Text("azure_openai.api_version")),
            new(mode, Number("query_planning.max_iterations", 1, 5), Number("query_planning.max_queries_per_iteration", 1, 8),
                Number("query_planning.max_total_queries", 1, 40, 8)),
            new(Number("server.port", 1, 65535), Number("server.session_ttl_minutes", 5, 1440),
                Number("server.max_history_messages", 2, 40)));

        JsonElement Get(string path)
        {
            var parts = path.Split('.');
            return root.Field(parts[0]).Field(parts[1]);
        }

        string Text(string path) => Get(path).Text()?.Trim() is { Length: > 0 } value
            ? value : throw new ConfigurationException($"{path} must be a non-empty string.");

        int Number(string path, int min, int max, int? defaultValue = null)
        {
            var value = Get(path);
            if (value.ValueKind == JsonValueKind.Undefined && defaultValue is int fallback)
                return fallback;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max)
                return number;
            throw new ConfigurationException($"{path} must be an integer from {min} through {max}.");
        }
    }

    public static string Required(Func<string, string?> env, string name) =>
        env(name)?.Trim() is { Length: > 0 } value ? value :
        throw new ConfigurationException($"Set the {name} environment variable before running.");

    public Uri ValidateOpenAi()
    {
        foreach (var (name, value) in new[] { ("endpoint", OpenAi.Endpoint), ("deployment", OpenAi.Deployment), ("api_version", OpenAi.ApiVersion) })
        {
            if (value.Contains('<') || value.Contains('>'))
                throw new ConfigurationException($"Replace the azure_openai.{name} placeholder in config.json.");
        }
        return SafeUrls.Http(OpenAi.Endpoint, httpsOnly: true)
            ?? throw new ConfigurationException("azure_openai.endpoint must be an HTTPS URL.");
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
