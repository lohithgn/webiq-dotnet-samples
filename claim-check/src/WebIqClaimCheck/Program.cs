using System.Text;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using WebIqClaimCheck;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

Console.OutputEncoding = Encoding.UTF8;
var errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
using var http = AutoClient.CreateHttpClient();
return await ClaimCheckCli.RunAsync(
    args, AnsiConsole.Console, errors, !Console.IsOutputRedirected,
    ReadApiKey, new AutoClient(http), cancellation.Token);

// The exact environment variable wins; user secrets are loaded only as a fallback.
static string? ReadApiKey()
{
    var value = Environment.GetEnvironmentVariable("WEBIQ_API_KEY");
    if (!string.IsNullOrWhiteSpace(value))
        return value;
    try
    {
        return new ConfigurationBuilder()
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .Build()["WEBIQ_API_KEY"];
    }
    catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
    {
        throw new ArgumentException("Could not read .NET user secrets. Check that secrets.json is valid JSON, or set the WEBIQ_API_KEY environment variable.");
    }
}
