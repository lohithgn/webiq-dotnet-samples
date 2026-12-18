using System.ClientModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Identity;

namespace FoundryVoiceAgent;

public static partial class Commands
{
    public static async Task<int> RunAsync(string[] args, IConfiguration config, string root)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            if (args[0] == "preflight" && (args.Length == 1 || args is [_, "--online"]))
            {
                var preflight = SampleSettings.Load(config, root, expectAgent: args.Length == 2);
                RequireWebIqKey(preflight);
                if (args.Length == 2)
                    await new FoundryVoice(preflight).ValidateAsync(timeout.Token);
                Console.WriteLine(args.Length == 1 ? "Local configuration passed. No service calls made." :
                    "Foundry agent validation passed. No voice conversation or Web IQ search was opened.");
                return 0;
            }
            if (args is ["setup-agent", "--name", var name, "--model", var model, ..] &&
                (args.Length == 5 || args is [_, _, _, _, _, "--new-version"]))
            {
                if (!AgentValue().IsMatch(name) || !AgentValue().IsMatch(model))
                    throw new SampleException("agent_input", "Use a simple Foundry agent name and managed model identifier.");
                var settings = SampleSettings.Load(config, root, expectAgent: false);
                string path = Path.Combine(root, ".foundry", "agent.json");
                bool exists = File.Exists(path);
                if (exists != (args.Length == 6))
                    throw new SampleException("agent_setup", exists
                        ? "A local agent pin already exists. Pass --new-version to update it explicitly."
                        : "--new-version requires an existing agent pin.");
                if (exists)
                {
                    using var existing = JsonDocument.Parse(await File.ReadAllBytesAsync(path, timeout.Token));
                    if (existing.RootElement.Text("name") != name ||
                        existing.RootElement.Text("project_endpoint") != settings.ProjectEndpoint.AbsoluteUri.TrimEnd('/'))
                        throw new SampleException("agent_setup", "--new-version must match the pinned project and agent name.");
                }
                string version = await new FoundryVoice(settings).CreateVersionAsync(name, model, timeout.Token);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new
                    {
                        name, version, model, kind = "voice", store = false,
                        project_endpoint = settings.ProjectEndpoint.AbsoluteUri.TrimEnd('/'), created_at = DateTimeOffset.UtcNow
                    }, new JsonSerializerOptions(Wire.Json) { WriteIndented = true }), timeout.Token);
                    File.Move(temp, path, overwrite: exists);
                }
                finally { File.Delete(temp); }
                Console.WriteLine($"Created native voice agent {name}, version {version}, with store=false.");
                return 0;
            }
            Console.Error.WriteLine("Usage: preflight [--online] | setup-agent --name NAME --model MODEL [--new-version]");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(PublicFailure(ex).Message);
        }
        return 1;
    }

    public static void RequireWebIqKey(SampleSettings settings)
    {
        if (settings.WebIqApiKey.Length == 0 || settings.WebIqApiKey.Contains('<') ||
            settings.WebIqApiKey.Any(char.IsControl))
            throw new SampleException("webiq_not_configured", "Set WEBIQ_API_KEY to a valid, non-example key in private configuration.");
    }

    public static (string Code, string Message) PublicFailure(Exception exception) => exception switch
    {
        SampleException error => (error.Code, error.Message),
        AuthenticationFailedException => ("azure_auth", "Azure authentication failed. Run az login for the configured tenant and check project access."),
        ClientResultException { Status: 401 or 403 } => ("azure_access", "Foundry denied access. Check the tenant, role assignment, and voice preview access."),
        ClientResultException { Status: 404 } => ("azure_not_found", "Foundry could not locate the configured project or agent."),
        ClientResultException { Status: 429 } => ("azure_capacity", "Foundry capacity or throttling prevented the request. Try again later."),
        ClientResultException => ("azure_request", "Foundry rejected the request. Check model availability and the configured agent."),
        OperationCanceledException => ("session_timeout", "The operation timed out or the session reached its time limit."),
        System.Net.WebSockets.WebSocketException => ("voice_connection", "The realtime connection failed. Check Foundry preview access and reconnect."),
        JsonException => ("invalid_json", "A configuration or service message contained invalid JSON."),
        IOException or UnauthorizedAccessException => ("local_io", "The local agent pin could not be read or written. Check its location and permissions."),
        _ => ("voice_failure", "The operation failed unexpectedly. Check the server log for the error category.")
    };

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex AgentValue();
}

public sealed class AgentValidationCache(TimeProvider? timeProvider = null)
{
    private sealed record Entry(AgentCheck Check, long Started);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private Entry? entry;

    public AgentCheck? TryRead() =>
        Volatile.Read(ref entry) is { } value && clock.GetElapsedTime(value.Started) < TimeSpan.FromSeconds(30)
            ? value.Check : null;

    public async Task RefreshAsync(Func<CancellationToken, Task<AgentCheck>> validate, CancellationToken ct)
    {
        long started = clock.GetTimestamp();
        try { Volatile.Write(ref entry, new(await validate(ct), started)); }
        catch
        {
            Volatile.Write(ref entry, null);
            throw;
        }
    }

    internal async Task RefreshLoopAsync(Func<CancellationToken, Task<AgentCheck>> validate, ILogger logger, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
                first.CancelAfter(TimeSpan.FromSeconds(20));
                try { await RefreshAsync(validate, first.Token); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                { logger.LogWarning("Agent verification failed: {Code}", Commands.PublicFailure(ex).Code); }
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
