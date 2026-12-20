// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using Spectre.Console;
using WebIqVendorQuestionnaire;

Console.OutputEncoding = Encoding.UTF8;
var output = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Out) });
var errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });

using var cancelled = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancelled.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    return await Cli.RunAsync(args, !Console.IsOutputRedirected, () => Settings.Build()[Settings.ApiKeyName],
        output, errors, BrowseClient.CreateHttpClient, cancelled.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
