// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
using WebIqScopes;

// Environment variables override user secrets, so existing environment-based setups keep working.
var configuration = new ConfigurationBuilder()
    .AddUserSecrets(typeof(Program).Assembly, optional: true)
    .AddEnvironmentVariables()
    .Build();
return await Cli.RunAsync(args, Console.Out, Console.Error, name => configuration[name]);
