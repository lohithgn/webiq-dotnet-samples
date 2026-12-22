// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using WebIqScopes;

Console.OutputEncoding = Encoding.UTF8;
// Redirected output stays plain JSON/text so scripts (for example `get | ConvertFrom-Json`) keep working.
IAnsiConsole? console = Console.IsOutputRedirected ? null : AnsiConsole.Create(new AnsiConsoleSettings
{
    Interactive = Console.IsInputRedirected ? InteractionSupport.No : InteractionSupport.Yes
});
IAnsiConsole? errorConsole = Console.IsErrorRedirected ? null
    : AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });

IConfiguration settings;
try
{
    settings = Settings.Build();
}
catch (SampleException ex)
{
    if (errorConsole is not null)
        RichOutput.Error(errorConsole, ex.Message);
    else
        Console.Error.WriteLine("Error: " + ex.Message);
    return 1;
}
return await Cli.RunAsync(args, Console.Out, Console.Error, settings,
    console: console, errorConsole: errorConsole);
