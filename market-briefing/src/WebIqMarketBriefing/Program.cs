using System.Security.Cryptography;
using System.Text.Json;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine("""
        Usage: WebIqMarketBriefing [topic] [options]
          --lookback-days N       Reporting window (default: 7)
          --max-results N         Results per Web IQ search (default: 5, range: 1-10)
          --query TEXT            Override generated queries; repeat for multiple queries
          --config PATH           Azure OpenAI settings (default: config.json)
          --region REGION         Web IQ market region (default: US)
          --webiq-auth MODE       api-key or entra (default: api-key)
          --output PATH           Markdown destination (default: market-briefing.md)
        """);
    return 0;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    // The exact environment variable wins when set (even if blank, so validation rejects it); user secrets are a lazy fallback.
    IConfiguration? secrets = null;
    string? Setting(string name, bool optional = false)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value is not null)
            return value;
        try
        {
            secrets ??= new ConfigurationBuilder()
                .AddUserSecrets(typeof(Program).Assembly, optional: true)
                .Build();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
        {
            // An optional setting must not fail a run that has every required setting in the environment.
            if (optional)
                return null;
            throw new ArgumentException($"Could not read .NET user secrets. Check that secrets.json is valid JSON, or set {name} as an environment variable.");
        }
        return secrets[name];
    }
    string RequireSetting(string name) => Setting(name) is { } value && !string.IsNullOrWhiteSpace(value)
        ? value : throw new ArgumentException($"Set {name} as a .NET user secret or an environment variable before running.");

    var options = Options.Parse(args);
    var webKey = options.Auth == "api-key" ? RequireSetting("WEBIQ_API_KEY") : null;
    var modelKey = RequireSetting("AZURE_OPENAI_API_KEY");
    var settings = ModelSettings.Load(options.Config);
    using var certificate = options.Auth == "entra" ? CertificateFile.Load(
        RequireSetting("AZURE_CLIENT_CERTIFICATE_PATH"),
        Setting("AZURE_CLIENT_CERTIFICATE_PASSWORD", optional: true)) : null;
    var credential = certificate is null ? null : new ClientCertificateCredential(
        RequireSetting("AZURE_TENANT_ID"), RequireSetting("AZURE_CLIENT_ID"), certificate);

    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    var service = new BriefingServices(http);
    var end = DateOnly.FromDateTime(DateTime.Today);
    var start = end.AddDays(-options.LookbackDays);
    var queries = options.Queries.Count == 0 ? Briefing.BuildQueries(options.Topic, start, end) : options.Queries;
    var output = Path.GetFullPath(options.Output);

    Console.WriteLine($"Retrieving evidence for {queries.Count} queries...");
    var evidence = await service.RetrieveAsync(queries, options.MaxResults, options.Region, webKey,
        credential, cancellation.Token);
    if (evidence.Count == 0)
        throw new InvalidOperationException("Web IQ returned no usable evidence.");

    Console.WriteLine($"Retrieved {evidence.Count} unique sources. Generating report...");
    var body = await service.GenerateAsync(settings, modelKey, options.Topic, start, end, evidence, cancellation.Token);
    await Briefing.WriteAsync(new FileInfo(output), options.Topic, start, end, body, evidence, cancellation.Token);
    Console.WriteLine($"Wrote {output}");
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
    or InvalidOperationException or CryptographicException or JsonException or AuthenticationFailedException)
{
    // Service bodies and authentication exception details can contain sensitive data.
    var message = error switch
    {
        AuthenticationFailedException => "Microsoft Entra authentication failed. Verify the app registration and certificate.",
        CryptographicException => "Could not load the certificate. Verify its format, private key, and password.",
        JsonException => "Configuration or service response contains invalid JSON or unexpected field types.",
        _ => error.Message
    };
    Console.Error.WriteLine($"Error: {message}");
    return 1;
}
