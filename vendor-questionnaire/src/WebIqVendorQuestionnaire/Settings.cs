// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace WebIqVendorQuestionnaire;

internal static class Settings
{
    internal const string ApiKeyName = "WEBIQ_API_KEY";

    internal static IConfiguration Build() => Build(
        Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
        typeof(Settings).Assembly.GetCustomAttribute<UserSecretsIdAttribute>() is { } id
            ? PathHelper.GetSecretsPathFromSecretsId(id.UserSecretsId) : null,
        environment: null);

    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    // A blank environment variable still overrides a secret, so validation reports the key as missing.
    // Tests pass explicit paths and environment values; null environment reads the process environment.
    internal static IConfiguration Build(string settingsPath, string? secretsPath,
        IEnumerable<KeyValuePair<string, string?>>? environment)
    {
        try
        {
            var builder = new ConfigurationBuilder().AddJsonFile(settingsPath, optional: true);
            if (secretsPath is not null)
                builder.AddJsonFile(secretsPath, optional: true);
            if (environment is null)
                builder.AddEnvironmentVariables();
            else
                builder.AddInMemoryCollection(environment);
            return builder.Build();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException("Could not read appsettings.json or .NET user secrets. Check that both contain valid JSON.");
        }
    }
}
