// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
using WebIqVendorQuestionnaire;

// Environment variables override user secrets, so existing WEBIQ_API_KEY setups keep working.
var configuration = new ConfigurationBuilder()
    .AddUserSecrets(typeof(Program).Assembly, optional: true)
    .AddEnvironmentVariables()
    .Build();
using var cancelled = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancelled.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    return await Cli.RunAsync(args, !Console.IsOutputRedirected, () => configuration["WEBIQ_API_KEY"],
        Console.Out, Console.Error, BrowseClient.CreateHttpClient, cancelled.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
