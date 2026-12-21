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

// Settings load lazily so --help works even when appsettings.json or user secrets are malformed.
IConfiguration? settings = null;
return await Cli.RunAsync(args, Console.Out, Console.Error, name => (settings ??= Settings.Build())[name],
    console: console, errorConsole: errorConsole);
