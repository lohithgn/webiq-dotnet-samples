using System.Text.Json;

internal sealed record Options(string Topic, int LookbackDays, int MaxResults, IReadOnlyList<string> Queries,
    string Config, string Region, string Auth, string Output)
{
    internal static Options Parse(string[] args)
    {
        string? topic = null;
        var days = 7;
        var count = 5;
        var region = "US";
        var auth = "api-key";
        var config = "config.json";
        var output = "market-briefing.md";
        var queries = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (!arg.StartsWith("--", StringComparison.Ordinal) && topic is null)
            {
                topic = arg;
                continue;
            }

            if (arg is not ("--lookback-days" or "--max-results" or "--query" or "--region"
                or "--webiq-auth" or "--config" or "--output"))
                throw new ArgumentException($"Unknown argument: {arg}. Use --help for usage.");
            if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) ||
                args[index].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{arg} requires a value.");

            var value = args[index];
            switch (arg)
            {
                case "--lookback-days":
                    if (!int.TryParse(value, out days) || days < 1)
                        throw new ArgumentException("--lookback-days must be a positive integer.");
                    break;
                case "--max-results":
                    if (!int.TryParse(value, out count) || count is < 1 or > 10)
                        throw new ArgumentException("--max-results must be between 1 and 10.");
                    break;
                case "--query": queries.Add(value); break;
                case "--region": region = value; break;
                case "--webiq-auth": auth = value; break;
                case "--config": config = value; break;
                case "--output": output = value; break;
            }
        }

        if (auth is not ("api-key" or "entra"))
            throw new ArgumentException("--webiq-auth must be api-key or entra.");
        if (topic is not null && string.IsNullOrWhiteSpace(topic))
            throw new ArgumentException("The topic cannot be empty.");

        return new(topic ?? "North American energy market", days, count, queries, config, region, auth, output);
    }
}

internal sealed record ModelSettings(Uri Endpoint, string Deployment, string ApiVersion)
{
    internal static ModelSettings Load(string path)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(path));
        if (config.RootElement.ValueKind != JsonValueKind.Object
            || !config.RootElement.TryGetProperty("azure_openai", out var settings)
            || settings.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Configuration must contain an 'azure_openai' object.");

        if (!Uri.TryCreate(Required("endpoint"), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(endpoint.Host)
            || endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("azure_openai.endpoint must be the HTTPS origin of your Azure OpenAI resource.");

        return new(endpoint, Required("deployment"), Required("api_version"));

        string Required(string name) =>
            settings.TryGetProperty(name, out var entry) && entry.ValueKind == JsonValueKind.String
            && entry.GetString()?.Trim() is { Length: > 0 } value && !value.Contains('<') && !value.Contains('>')
                ? value : throw new ArgumentException($"Set azure_openai.{name} in the configuration.");
    }
}
