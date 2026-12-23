using System.CommandLine;
using System.CommandLine.Parsing;
using Microsoft.Extensions.Configuration;

internal sealed record Options(string Topic, int LookbackDays, int MaxResults, IReadOnlyList<string> Queries,
    string Region, string Auth, string Output, bool Preview = true)
{
    internal static RootCommand CreateCommand(Func<Options, CancellationToken, Task<int>> run)
    {
        var topic = new Argument<string>("topic")
        {
            Description = "Market or industry to brief.",
            DefaultValueFactory = _ => "North American energy market"
        };
        topic.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.GetValueOrDefault<string>()))
                result.AddError("The topic cannot be empty.");
        });
        var lookbackDays = new Option<int>("--lookback-days")
        {
            Description = "Reporting window in days.", HelpName = "N", DefaultValueFactory = _ => 7
        };
        lookbackDays.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() < 1)
                result.AddError("--lookback-days must be a positive integer.");
        });
        var maxResults = new Option<int>("--max-results")
        {
            Description = "Results per Web IQ search (1-10).", HelpName = "N", DefaultValueFactory = _ => 5
        };
        maxResults.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 10)
                result.AddError("--max-results must be between 1 and 10.");
        });
        var queries = new Option<string[]>("--query")
        {
            Description = "Override generated queries; repeat for multiple queries.", HelpName = "TEXT"
        };
        var region = new Option<string>("--region")
        {
            Description = "Web IQ market region.", DefaultValueFactory = _ => "US"
        };
        var auth = new Option<string>("--webiq-auth")
        {
            Description = "Web IQ authentication.", DefaultValueFactory = _ => "api-key"
        };
        auth.AcceptOnlyFromAmong("api-key", "entra");
        var output = new Option<string>("--output")
        {
            Description = "Markdown destination.", HelpName = "PATH", DefaultValueFactory = _ => "market-briefing.md"
        };
        var noPreview = new Option<bool>("--no-preview")
        {
            Description = "Write the report without rendering it in the console."
        };

        queries.Validators.Add(RejectBlank);
        region.Validators.Add(RejectBlank);
        output.Validators.Add(RejectBlank);

        var command = new RootCommand("Generate a cited market briefing from Web IQ search results and Azure OpenAI.")
        {
            topic, lookbackDays, maxResults, queries, region, auth, output, noPreview
        };
        command.SetAction((result, cancellationToken) => run(new Options(
            result.GetValue(topic)!, result.GetValue(lookbackDays), result.GetValue(maxResults),
            result.GetValue(queries) ?? [], result.GetValue(region)!, result.GetValue(auth)!,
            result.GetValue(output)!, !result.GetValue(noPreview)), cancellationToken));
        return command;
    }

    // System.CommandLine takes an unknown "--typo" as an argument and lets an option without a value consume
    // the next flag. Like the original parser, treat "--" tokens before a "--" separator as options and
    // require each use of a value option to have its own value.
    internal static string? InputError(ParseResult result)
    {
        var tokens = result.Tokens.TakeWhile(token => token.Type != TokenType.DoubleDash).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == TokenType.Argument && tokens[i].Value.StartsWith("--", StringComparison.Ordinal))
                return "Unrecognized option or missing option value. Use --help for usage.";
            var option = result.CommandResult.Command.Options.FirstOrDefault(option => option.Name == tokens[i].Value);
            if (tokens[i].Type == TokenType.Option && option?.Arity.MinimumNumberOfValues > 0 &&
                (i + 1 == tokens.Count || tokens[i + 1].Type != TokenType.Argument))
                return $"{option.Name} requires a value.";
        }
        return null;
    }

    private static void RejectBlank(OptionResult result)
    {
        if (result.Tokens.Any(token => string.IsNullOrWhiteSpace(token.Value)))
            result.AddError($"{result.Option.Name} requires a value.");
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
    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    internal static IConfiguration Build()
    {
        try
        {
            return new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false)
                .AddUserSecrets<Program>()
                .AddEnvironmentVariables()
                .Build();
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
