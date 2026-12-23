// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace WebIqScopes;

public static class Cli
{
    public static string Required(IConfiguration config, string name)
    {
        string? value = config[name];
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith('<'))
            throw new SampleException($"Set {name} to a non-placeholder value (appsettings.json, .NET user secret, or environment variable) before running.");
        return value;
    }

    public static Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors,
        IConfiguration config, HttpClient? http = null,
        Func<Task<string>>? acquireToken = null, IAnsiConsole? console = null, IAnsiConsole? errorConsole = null)
    {
        var name = new Argument<string>("name") { Description = "Scope name." };
        var query = new Argument<string>("query") { Description = "Search query." };
        var pageSize = new Option<int>("--page-size") { Description = "Scopes per page (1-100).", DefaultValueFactory = _ => 50 };
        pageSize.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 100)
                result.AddError("Page size must be between 1 and 100.");
        });
        var definition = new Option<string>("--definition")
        {
            Description = "Scope definition JSON file.", HelpName = "json-file", Required = true
        };
        var ifMatch = new Option<string>("--if-match")
        {
            Description = "Quoted ETag returned by get.", HelpName = "quoted-etag", Required = true
        };
        var allowAllSites = new Option<bool>("--allow-all-sites") { Description = "Allow an empty includeSites list." };
        var auth = new Option<string>("--auth") { Description = "Search authentication.", DefaultValueFactory = _ => "api-key" };
        auth.AcceptOnlyFromAmong("api-key", "entra");
        var appId = new Option<string?>("--app-id") { Description = "Web IQ app ID (Entra search only).", HelpName = "webiq-appid" };

        var root = new RootCommand("""
            Web IQ named scopes. Management uses certificate Entra auth and an explicit WEBIQ_BILLING_ACCOUNT_ID.
            Search defaults to WEBIQ_API_KEY; --app-id is valid only for Entra search.
            """)
        {
            new Command("discover", "List resources this identity is authorized to manage."),
            new Command("list", "List scopes in the billing account.") { pageSize },
            new Command("get", "Show a scope definition and its ETag.") { name },
            new Command("create", "Create a scope.") { name, definition, allowAllSites },
            new Command("replace", "Replace a scope.") { name, definition, ifMatch, allowAllSites },
            new Command("delete", "Delete a scope.") { name, ifMatch },
            new Command("search", "Search the web within a scope.") { name, query, auth, appId }
        };
        foreach (var command in root.Subcommands)
        {
            command.SetAction(result => ExecuteAsync(
                new Request(command.Name, result.GetValue(name), result.GetValue(query), result.GetValue(pageSize),
                    result.GetValue(definition), result.GetValue(ifMatch), result.GetValue(allowAllSites),
                    result.GetValue(auth)!, result.GetValue(appId)),
                output, errors, config, http, acquireToken, console, errorConsole));
        }
        // Ctrl+C ends the process immediately; no cancellation token is threaded through the requests.
        var invocation = new InvocationConfiguration { Output = output, Error = errors, ProcessTerminationTimeout = null };
        var parsed = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (InputError(parsed) is { } message)
        {
            WriteError(errors, errorConsole, message);
            return Task.FromResult(1);
        }
        return parsed.InvokeAsync(invocation);
    }

    // System.CommandLine takes an unknown "--typo" as an argument and lets an option without a value consume
    // the next flag. Like the original parser, treat "--" tokens before a "--" separator as options and
    // require each use of a value option to have its own value.
    private static string? InputError(ParseResult result)
    {
        var tokens = result.Tokens.TakeWhile(token => token.Type != TokenType.DoubleDash).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == TokenType.Argument && tokens[i].Value.StartsWith("--", StringComparison.Ordinal))
                return "Unrecognized option or missing option value. Run with --help.";
            var option = result.CommandResult.Command.Options.FirstOrDefault(option => option.Name == tokens[i].Value);
            if (tokens[i].Type == TokenType.Option && option?.Arity.MinimumNumberOfValues > 0 &&
                (i + 1 == tokens.Count || tokens[i + 1].Type != TokenType.Argument))
                return $"{option.Name} requires a value.";
        }
        return null;
    }

    private static void WriteError(TextWriter errors, IAnsiConsole? errorConsole, string message)
    {
        if (errorConsole is not null)
            RichOutput.Error(errorConsole, message);
        else
            errors.WriteLine("Error: " + message);
    }

    private sealed record Request(string Command, string? Name, string? Query, int PageSize,
        string? DefinitionPath, string? IfMatch, bool AllowAllSites, string Auth, string? AppId);

    private static async Task<int> ExecuteAsync(Request request, TextWriter output, TextWriter errors,
        IConfiguration config, HttpClient? http, Func<Task<string>>? acquireToken,
        IAnsiConsole? console, IAnsiConsole? errorConsole)
    {
        Task<T> Busy<T>(string status, Func<Task<T>> work) =>
            console?.Profile.Capabilities.Interactive is true
                ? console.Status().StartAsync(status, _ => work())
                : work();
        string command = request.Command;
        try
        {
            string name = request.Name is null ? "" : ScopesClient.ScopeName(request.Name);
            string? etag = request.IfMatch is null ? null : ScopesClient.StrongEtag(request.IfMatch);
            ScopeDefinition? definition = null;
            if (command is "create" or "replace")
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(request.DefinitionPath!));
                    definition = ScopeDefinition.Parse(document.RootElement);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                {
                    throw new SampleException("Cannot read the definition file as JSON.");
                }
                if (definition.IncludeSites.Length == 0 && !request.AllowAllSites)
                    throw new SampleException("Empty includeSites requires an explicit --allow-all-sites.");
            }
            string auth = request.Auth;
            string? appId = request.AppId;
            if (command == "search" && (string.IsNullOrWhiteSpace(request.Query) ||
                (appId is not null && (auth == "api-key" || string.IsNullOrWhiteSpace(appId)))))
                throw new SampleException("Check the query and Entra-only --app-id.");
            string? account = command is "discover" or "search" ? null : Required(config, "WEBIQ_BILLING_ACCOUNT_ID");
            bool apiKey = command == "search" && auth == "api-key";
            string credential = apiKey ? Required(config, "WEBIQ_API_KEY") :
                await Busy("Requesting an Entra token...",
                    () => acquireToken is null ? CertificateTokenAsync(config) : acquireToken());
            using var ownedHttp = http is null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(30) } : null;
            var client = new ScopesClient(http ?? ownedHttp!, credential, apiKey);
            var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
            switch (command)
            {
                case "discover":
                    var customers = await Busy("Discovering authorized resources...", client.DiscoverAsync);
                    if (console is not null)
                    {
                        RichOutput.Discover(console, customers);
                        break;
                    }
                    await output.WriteLineAsync(JsonSerializer.Serialize(customers, jsonOptions));
                    if (customers.GetArrayLength() == 0)
                        await output.WriteLineAsync("No authorized resources. Check workload registration and CustomerApiAccess.");
                    break;
                case "list":
                    var scopes = await Busy("Listing scopes...", () => client.ListAsync(account!, request.PageSize));
                    if (console is not null)
                        RichOutput.List(console, scopes);
                    else
                        await output.WriteLineAsync(JsonSerializer.Serialize(scopes, jsonOptions));
                    break;
                case "get":
                    var snapshot = await Busy($"Reading {name}...", () => client.GetAsync(account!, name));
                    if (console is not null)
                    {
                        RichOutput.Get(console, name, snapshot.Definition, snapshot.Etag);
                        break;
                    }
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        name, includeSites = snapshot.Definition.IncludeSites,
                        excludeSites = snapshot.Definition.ExcludeSites, etag = snapshot.Etag
                    }, jsonOptions));
                    break;
                case "create":
                case "replace":
                    string nextEtag = await Busy(command == "create" ? $"Creating {name}..." : $"Replacing {name}...",
                        () => command == "create"
                            ? client.CreateAsync(account!, name, definition!)
                            : client.ReplaceAsync(account!, name, definition!, etag!));
                    if (console is not null)
                    {
                        RichOutput.Written(console, nextEtag);
                        break;
                    }
                    await output.WriteLineAsync($"Authoring write succeeded. ETag: {nextEtag}");
                    await output.WriteLineAsync("Serving propagation is asynchronous; this is not a readiness signal.");
                    break;
                case "delete":
                    await Busy($"Deleting {name}...", async () => { await client.DeleteAsync(account!, name, etag!); return true; });
                    if (console is not null)
                        RichOutput.Deleted(console);
                    else
                        await output.WriteLineAsync("Scope deleted from authoring storage; serving propagation is asynchronous.");
                    break;
                case "search":
                    var outcome = await Busy("Searching...", () => client.SearchAsync(name, request.Query!, appId));
                    if (console is not null)
                    {
                        RichOutput.Search(console, outcome);
                        break;
                    }
                    string status = outcome.ScopeApplied is true ? "scopeApplied: true" :
                        "the service did not report whether the scope was applied";
                    await output.WriteLineAsync($"Search returned {outcome.ResultCount} web results; {status}. Retrieved content was not printed.");
                    break;
            }
            return 0;
        }
        catch (SampleException error)
        {
            WriteError(errors, errorConsole, error.Message);
            return 1;
        }
        catch (Exception error) when (error is AuthenticationFailedException or CryptographicException)
        {
            WriteError(errors, errorConsole, "Entra authentication failed. Check certificate settings and service access; credential details were not logged.");
            return 1;
        }
    }

    // macOS does not support EphemeralKeySet for PFX loading; DefaultKeySet there imports the key
    // into a temporary keychain that is removed when the certificate is disposed.
    public static X509KeyStorageFlags CertificateStorageFlags(bool isMacOS) =>
        isMacOS ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;

    public static async Task<string> CertificateTokenAsync(IConfiguration config)
    {
        string tenant = Required(config, "AZURE_TENANT_ID");
        string client = Required(config, "AZURE_CLIENT_ID");
        string path = Required(config, "AZURE_CLIENT_CERTIFICATE_PATH");
        if (!Guid.TryParse(tenant, out _) || !Guid.TryParse(client, out _))
            throw new SampleException("AZURE_TENANT_ID and AZURE_CLIENT_ID must be directory/application GUIDs.");
        X509Certificate2 certificate;
        try
        {
            // The blank placeholder in appsettings.json means "no password", not an empty password.
            string? password = config["AZURE_CLIENT_CERTIFICATE_PASSWORD"];
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path,
                string.IsNullOrEmpty(password) ? null : password, CertificateStorageFlags(OperatingSystem.IsMacOS()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            throw new SampleException("Cannot load the private-key PFX. Check its path and existing password.");
        }
        using (certificate)
        {
            if (!certificate.HasPrivateKey)
                throw new SampleException("The PFX must contain the application's private key.");
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is null)
                throw new SampleException("The PFX must contain an RSA private key.");
            var options = new ClientCertificateCredentialOptions();
            options.Diagnostics.IsLoggingContentEnabled = false;
            var credential = new ClientCertificateCredential(tenant, client, certificate, options);
            return (await credential.GetTokenAsync(new TokenRequestContext([ScopesClient.TokenScope]))).Token;
        }
    }
}
