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
IConfiguration config;
try
{
    config = Settings.Build();
}
catch (ArgumentException ex)
{
    errors.MarkupLineInterpolated($"[red]Error:[/] {ex.Message}");
    return 1;
}
return await ClaimCheckCli.RunAsync(
    args, output, errors, !Console.IsOutputRedirected, config, new AutoClient(http), cancellation.Token);
