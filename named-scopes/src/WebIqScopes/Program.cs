// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
using WebIqScopes;

IConfiguration? secrets = null;
return await Cli.RunAsync(args, Console.Out, Console.Error, Setting);

// The exact environment variable wins when set (even if blank, so validation rejects it); user secrets are a lazy fallback.
string? Setting(string name)
{
    var value = Environment.GetEnvironmentVariable(name);
    if (value is not null)
        return value;
    try
    {
        secrets ??= new ConfigurationBuilder()
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .Build();
    }
    catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
    {
        // The certificate password is optional, so it must not fail a run that has every required setting in the environment.
        if (name == "AZURE_CLIENT_CERTIFICATE_PASSWORD")
            return null;
        throw new SampleException($"Could not read .NET user secrets. Check that secrets.json is valid JSON, or set {name} as an environment variable.");
    }
    return secrets[name];
}