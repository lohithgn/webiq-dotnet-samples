// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using WebIqVendorQuestionnaire;

Console.OutputEncoding = Encoding.UTF8;
var output = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Out) });
var errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });

IConfiguration config;
try
{
    config = Settings.Build();
}
catch (ArgumentException ex)
{
    Cli.WriteError(errors, ex.Message);
    return 1;
}

using var cancelled = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancelled.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    return await Cli.RunAsync(args, !Console.IsOutputRedirected, config,
        output, errors, BrowseClient.CreateHttpClient, cancelled.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
