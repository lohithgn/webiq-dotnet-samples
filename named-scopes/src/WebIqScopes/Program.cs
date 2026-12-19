// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
using WebIqScopes;

IConfiguration? secrets = null;
return await Cli.RunAsync(args, Console.Out, Console.Error, Setting);

// The exact environment variable wins; user secrets are loaded lazily only as a fallback.
string? Setting(string name)
{
    var value = Environment.GetEnvironmentVariable(name);
    if (!string.IsNullOrWhiteSpace(value))
        return value;
    try
    {
        secrets ??= new ConfigurationBuilder()
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .Build();
    }
    catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
    {
        throw new SampleException($"Could not read .NET user secrets. Check that secrets.json is valid JSON, or set {name} as an environment variable.");
    }
    return secrets[name];
}