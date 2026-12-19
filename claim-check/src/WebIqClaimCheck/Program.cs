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
// Spectre's default detection also treats a redirected stderr as non-interactive; only stdin/stdout matter here.
var output = AnsiConsole.Create(new AnsiConsoleSettings
{
    Interactive = Console.IsInputRedirected || Console.IsOutputRedirected ? InteractionSupport.No : InteractionSupport.Yes
});
using var http = AutoClient.CreateHttpClient();
return await ClaimCheckCli.RunAsync(
    args, output, errors, !Console.IsOutputRedirected,
    ReadApiKey, new AutoClient(http), cancellation.Token);

// The environment variable wins when set (even if blank, so validation rejects it); user secrets are only a fallback.
static string? ReadApiKey()
{
    var value = Environment.GetEnvironmentVariable("WEBIQ_API_KEY");
    if (value is not null)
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
