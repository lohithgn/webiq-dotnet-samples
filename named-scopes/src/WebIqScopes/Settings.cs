using Microsoft.Extensions.Configuration;

namespace WebIqScopes;

public static class Settings
{
    // Later sources win: appsettings.json, then .NET user secrets, then environment variables.
    public static IConfiguration Build()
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
            throw new SampleException("Could not read appsettings.json or .NET user secrets. Check that both contain valid JSON.");
        }
    }
}
