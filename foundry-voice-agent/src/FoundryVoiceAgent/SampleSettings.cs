using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace FoundryVoiceAgent;

public sealed class SampleSettings
{
    public const string DefaultWebIqEndpoint = "https://api.microsoft.ai/v3/auto";

    private static readonly Regex ProjectEndpointPattern = new(
        @"\Ahttps://[a-z0-9][a-z0-9-]{0,62}\.services\.ai\.azure\.com/api/projects/[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private SampleSettings(
        Uri projectEndpoint, string? tenantId, string? agentName, string? agentVersion,
        string webIqApiKey, bool performanceLogging, bool localAgentValidation, string root)
    {
        ProjectEndpoint = projectEndpoint;
        TenantId = tenantId;
        AgentName = agentName;
        AgentVersion = agentVersion;
        WebIqApiKey = webIqApiKey;
        PerformanceLogging = performanceLogging;
        LocalAgentValidation = localAgentValidation;
        Root = root;
    }

    public Uri ProjectEndpoint { get; }
    public string? TenantId { get; }
    public string? AgentName { get; }
    public string? AgentVersion { get; }
    public Uri WebIqEndpoint { get; } = new(DefaultWebIqEndpoint);
    public string WebIqApiKey { get; }
    public bool PerformanceLogging { get; }
    public bool LocalAgentValidation { get; }
    public string Root { get; }

    public const int DefaultPort = 8765;

    // WebApplication.CreateBuilder loads user secrets only in Development. Add them in every environment,
    // after appsettings.json and before environment variables, so the CLI commands and builds see them too.
    public static void AddUserSecrets(IConfigurationBuilder builder, string? secretsPath)
    {
        if (secretsPath is null)
            return;
        var sources = builder.Sources;
        var index = 0;
        while (index < sources.Count && sources[index] is not EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            index++;
        var secrets = new JsonConfigurationSource { Path = secretsPath, Optional = true, ReloadOnChange = false };
        secrets.ResolveFileProvider();
        sources.Insert(index, secrets);
    }

    public static string? SecretsPath()
    {
        if (typeof(SampleSettings).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()?.UserSecretsId is not { } id)
            return null;
        try { return PathHelper.GetSecretsPathFromSecretsId(id); }
        catch (InvalidOperationException) { return null; }
    }

    public static int ReadPort(IConfiguration config)
    {
        var value = Nonempty(config["PORT"]);
        if (value is null)
            return DefaultPort;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535
            ? port
            : throw Invalid("PORT must be an integer between 1024 and 65535.");
    }

    public static SampleSettings Load(IConfiguration config, string root, bool expectAgent = true)
    {
        string? Value(string variable) => Nonempty(config[variable]);

        var endpoint = Value("FOUNDRY_PROJECT_ENDPOINT")?.TrimEnd('/');
        if (endpoint is null || !ProjectEndpointPattern.IsMatch(endpoint))
        {
            throw Invalid("FOUNDRY_PROJECT_ENDPOINT must look like https://<resource>.services.ai.azure.com/api/projects/<project>.");
        }

        var tenantId = Value("AZURE_TENANT_ID");
        if (tenantId is not null && (tenantId.Length != 36 || !Guid.TryParseExact(tenantId, "D", out _)))
            throw Invalid("AZURE_TENANT_ID must be empty or a directory (tenant) GUID.");

        var webIqEndpoint = Value("WEBIQ_ENDPOINT");
        if (!string.IsNullOrEmpty(webIqEndpoint) && webIqEndpoint != DefaultWebIqEndpoint)
            throw Invalid($"WEBIQ_ENDPOINT must be {DefaultWebIqEndpoint} for this adapter.");

        var performanceLogging = ReadFlag(config, "PERF_LOG_ENABLED", false);
        var localAgentValidation = ReadFlag(config, "LOCAL_AGENT_VALIDATION_ENABLED", true);
        var name = Value("FOUNDRY_VOICE_AGENT_NAME");
        var version = Value("FOUNDRY_VOICE_AGENT_VERSION");
        if ((name is null) != (version is null))
            throw Invalid("Set FOUNDRY_VOICE_AGENT_NAME and FOUNDRY_VOICE_AGENT_VERSION together.");

        root = Path.GetFullPath(root);
        if (name is null && ReadPin(root) is { } pin)
        {
            if (!string.Equals(pin.ProjectEndpoint.TrimEnd('/'), endpoint, StringComparison.Ordinal))
            {
                throw Invalid("The recorded agent belongs to a different Foundry project. Set explicit agent name/version or move .foundry/agent.json aside before running setup.");
            }

            name = pin.Name;
            version = pin.Version;
        }

        if (expectAgent && name is null)
            throw new SampleException("agent_not_configured", "Create the native voice agent using the README setup command.");

        return new SampleSettings(
            new Uri(endpoint), tenantId, name, version,
            Value("WEBIQ_API_KEY") ?? string.Empty,
            performanceLogging, localAgentValidation, root);
    }

    public TokenCredential CreateCredential() => new AzureCliCredential(new AzureCliCredentialOptions
    {
        TenantId = TenantId,
        ProcessTimeout = TimeSpan.FromSeconds(15)
    });

    private static bool ReadFlag(IConfiguration config, string variable, bool fallback) =>
        Nonempty(config[variable]) switch
        {
            null => fallback,
            "0" => false,
            "1" => true,
            _ => throw Invalid($"{variable} must be 0 or 1.")
        };

    private static AgentPin? ReadPin(string root)
    {
        const string message = "The recorded agent metadata must contain string name/version/project_endpoint fields.";
        try
        {
            using var contents = File.OpenRead(Path.Combine(root, ".foundry", "agent.json"));
            using var document = JsonDocument.Parse(contents);
            var name = PinField(document.RootElement, "name");
            var version = PinField(document.RootElement, "version");
            var endpoint = PinField(document.RootElement, "project_endpoint");
            return name is not null && version is not null && endpoint is not null
                ? new AgentPin(name, version, endpoint)
                : throw Invalid(message);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException)
        {
            throw Invalid(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Invalid("Could not read the recorded agent metadata in .foundry/agent.json.");
        }
    }

    private static string? PinField(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String ? Nonempty(value.GetString()) : null;

    private static string? Nonempty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static SampleException Invalid(string message) => new("configuration", message);

    private sealed record AgentPin(string Name, string Version, string ProjectEndpoint);
}
