// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;

namespace WebIqVendorQuestionnaire;

internal static class Settings
{
    internal const string ApiKeyName = "WEBIQ_API_KEY";

    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    internal static IConfiguration Build()
    {
        try
        {
            return new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .AddUserSecrets<Program>()
                .AddEnvironmentVariables()
                .Build();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException("Could not read appsettings.json or .NET user secrets. Check that both contain valid JSON.");
        }
    }
}
