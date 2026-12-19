// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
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
    return await Cli.RunAsync(args, !Console.IsOutputRedirected, ReadApiKey,
        Console.Out, Console.Error, BrowseClient.CreateHttpClient, cancelled.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}

// The exact environment variable wins when set (even if blank, so validation rejects it); user secrets are only a fallback.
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