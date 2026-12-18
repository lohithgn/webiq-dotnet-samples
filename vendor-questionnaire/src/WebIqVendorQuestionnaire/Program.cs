// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using WebIqVendorQuestionnaire;

using var cancelled = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancelled.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    return await Cli.RunAsync(args, !Console.IsOutputRedirected, () => Environment.GetEnvironmentVariable("WEBIQ_API_KEY"),
        Console.Out, Console.Error, BrowseClient.CreateHttpClient, cancelled.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
