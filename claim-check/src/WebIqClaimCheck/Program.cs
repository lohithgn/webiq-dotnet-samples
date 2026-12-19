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
// Environment variables override user secrets, so existing WEBIQ_API_KEY setups keep working.
var configuration = new ConfigurationBuilder()
    .AddUserSecrets(typeof(Program).Assembly, optional: true)
    .AddEnvironmentVariables()
    .Build();
var errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
using var http = AutoClient.CreateHttpClient();
return await ClaimCheckCli.RunAsync(
    args, AnsiConsole.Console, errors, !Console.IsOutputRedirected,
    () => configuration["WEBIQ_API_KEY"], new AutoClient(http), cancellation.Token);
