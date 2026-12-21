using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace WebIqScopes;

public static class Settings
{
    public static IConfiguration Build() => Build(
        Path.Combine(AppContext.BaseDirectory, "appsettings.json"), SecretsPath(), environment: null);

    // Accounts without a user profile (no APPDATA/HOME) have no secrets location; skip it so
    // appsettings.json and environment variables still work.
    private static string? SecretsPath()
    {
        if (typeof(Settings).Assembly.GetCustomAttribute<UserSecretsIdAttribute>() is not { } id)
            return null;
        try
        {
            return PathHelper.GetSecretsPathFromSecretsId(id.UserSecretsId);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    // A blank environment variable still overrides a secret, so validation reports the setting as missing.
    // Tests pass explicit paths and environment values; null environment reads the process environment.
    public static IConfiguration Build(string settingsPath, string? secretsPath,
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
            throw new SampleException("Could not read appsettings.json or .NET user secrets. Check that both contain valid JSON.");
        }
    }
}
