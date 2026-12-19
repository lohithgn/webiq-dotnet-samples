using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;

internal sealed record Options(string Topic, int LookbackDays, int MaxResults, IReadOnlyList<string> Queries,
    string Region, string Auth, string Output, bool Preview = true)
{
    internal static Options Parse(string[] args)
    {
        string? topic = null;
        var days = 7;
        var count = 5;
        var region = "US";
        var auth = "api-key";
        var output = "market-briefing.md";
        var preview = true;
        var queries = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (!arg.StartsWith("--", StringComparison.Ordinal) && topic is null)
            {
                topic = arg;
                continue;
            }

            if (arg == "--no-preview")
            {
                preview = false;
                continue;
            }

            if (arg is not ("--lookback-days" or "--max-results" or "--query" or "--region"
                or "--webiq-auth" or "--output"))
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
                case "--output": output = value; break;
            }
        }

        if (auth is not ("api-key" or "entra"))
            throw new ArgumentException("--webiq-auth must be api-key or entra.");
        if (topic is not null && string.IsNullOrWhiteSpace(topic))
            throw new ArgumentException("The topic cannot be empty.");

        return new(topic ?? "North American energy market", days, count, queries, region, auth, output, preview);
    }
}

internal sealed record ModelSettings(Uri Endpoint, string Deployment, string ApiVersion)
{
    internal static ModelSettings Load(IConfiguration config)
    {
        if (!Uri.TryCreate(Required("AZURE_OPENAI_ENDPOINT"), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(endpoint.Host)
            || endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("AZURE_OPENAI_ENDPOINT must be the HTTPS origin of your Azure OpenAI resource.");

        return new(endpoint, Required("AZURE_OPENAI_DEPLOYMENT"), Required("AZURE_OPENAI_API_VERSION"));

        string Required(string name) =>
            Settings.Require(config, name).Trim() is var value && !value.Contains('<') && !value.Contains('>')
                ? value : throw new ArgumentException(Settings.MissingMessage(name));
    }
}

internal static class Settings
{
    internal static IConfiguration Build() => Build(
        Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
        typeof(Settings).Assembly.GetCustomAttribute<UserSecretsIdAttribute>() is { } id
            ? PathHelper.GetSecretsPathFromSecretsId(id.UserSecretsId) : null,
        environment: null);

    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    // Tests pass explicit paths and environment values; null environment reads the process environment.
    internal static IConfiguration Build(string settingsPath, string? secretsPath,
        IEnumerable<KeyValuePair<string, string?>>? environment)
    {
        try
        {
            var builder = new ConfigurationBuilder().AddJsonFile(settingsPath, optional: false);
            if (secretsPath is not null)
                builder.AddJsonFile(secretsPath, optional: true);
            if (environment is null)
                builder.AddEnvironmentVariables();
            else
                builder.AddInMemoryCollection(environment);
            return builder.Build();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            throw new ArgumentException("Could not read appsettings.json or .NET user secrets. Check that both contain valid JSON.");
        }
    }

    internal static string Require(IConfiguration config, string name) =>
        Optional(config, name) ?? throw new ArgumentException(MissingMessage(name));

    internal static string? Optional(IConfiguration config, string name) =>
        config[name] is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    // Whitespace is a valid certificate password, so only an empty value means "no password".
    internal static string? Password(IConfiguration config, string name) =>
        config[name] is { Length: > 0 } value ? value : null;

    internal static string MissingMessage(string name) =>
        $"Set {name} in appsettings.json, as a .NET user secret, or as an environment variable.";
}
