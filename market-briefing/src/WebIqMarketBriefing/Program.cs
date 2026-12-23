using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

Console.OutputEncoding = Encoding.UTF8;
var errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
IConfiguration config;
try
{
    config = Settings.Build();
}
catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
{
    BriefingConsole.Error(errors, error.Message);
    return 1;
}

var parsed = Options.CreateCommand(RunAsync).Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
if (Options.InputError(parsed) is { } inputError)
{
    BriefingConsole.Error(errors, inputError);
    return 1;
}
return await parsed.InvokeAsync();

async Task<int> RunAsync(Options options, CancellationToken cancellationToken)
{
    try
    {
        var webKey = options.Auth == "api-key" ? Settings.Require(config, "WEBIQ_API_KEY") : null;
        var modelKey = Settings.Require(config, "AZURE_OPENAI_API_KEY");
        var settings = ModelSettings.Load(config);
        using var certificate = options.Auth == "entra" ? CertificateFile.Load(
            Settings.Require(config, "AZURE_CLIENT_CERTIFICATE_PATH"),
            Settings.Password(config, "AZURE_CLIENT_CERTIFICATE_PASSWORD")) : null;
        var credential = certificate is null ? null : new ClientCertificateCredential(
            Settings.Require(config, "AZURE_TENANT_ID"), Settings.Require(config, "AZURE_CLIENT_ID"), certificate);

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        var service = new BriefingServices(http);
        var end = DateOnly.FromDateTime(DateTime.Today);
        var start = end.AddDays(-options.LookbackDays);
        var queries = options.Queries.Count == 0 ? Briefing.BuildQueries(options.Topic, start, end) : options.Queries;
        var output = Path.GetFullPath(options.Output);

        var ui = new BriefingConsole(AnsiConsole.Console, animate: Console.IsErrorRedirected);
        var timer = Stopwatch.StartNew();
        ui.Summary(options, queries, start, end);

        var evidence = await ui.StepAsync($"Searching Web IQ ({queries.Count} queries)", () =>
            service.RetrieveAsync(queries, options.MaxResults, options.Region, webKey, credential, cancellationToken));
        if (evidence.Count == 0)
            throw new InvalidOperationException("Web IQ returned no usable evidence.");

        var body = await ui.StepAsync($"Generating briefing from {evidence.Count} sources", () =>
            service.GenerateAsync(settings, modelKey, options.Topic, start, end, evidence, cancellationToken));
        await Briefing.WriteAsync(new FileInfo(output), options.Topic, start, end, body, evidence, cancellationToken);
        if (options.Preview)
            ui.Preview(await File.ReadAllTextAsync(output, cancellationToken));
        ui.Done(output, evidence.Count, timer.Elapsed);
        return 0;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        errors.MarkupLine("[yellow]Cancelled.[/]");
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
        BriefingConsole.Error(errors, message);
        return 1;
    }
}
