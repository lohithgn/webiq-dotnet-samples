using System.Text;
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
    () => Settings.Build()[Settings.ApiKeyName], new AutoClient(http), cancellation.Token);
