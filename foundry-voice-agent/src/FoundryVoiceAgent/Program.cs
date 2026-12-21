using System.ClientModel;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Azure.Identity;
using FoundryVoiceAgent;
using FoundryVoiceAgent.Components;

bool cli = args.FirstOrDefault() is "preflight" or "setup-agent";
var builder = WebApplication.CreateBuilder(cli ? [] : args);
SampleSettings.AddUserSecrets(builder.Configuration, SampleSettings.SecretsPath());
var root = SampleRoot(builder.Environment.ContentRootPath);
if (cli)
    return await Commands.RunAsync(args, builder.Configuration, root);

builder.WebHost.UseStaticWebAssets();
int port;
try { port = SampleSettings.ReadPort(builder.Configuration); }
catch (SampleException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
builder.WebHost.UseUrls($"http://localhost:{port}");
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHttpClient("webiq").ConfigurePrimaryHttpMessageHandler(
    () => new HttpClientHandler { AllowAutoRedirect = false });

var app = builder.Build();
SampleSettings? settings = null;
string? configError = null;
try
{
    var loaded = SampleSettings.Load(app.Configuration, root);
    Commands.RequireWebIqKey(loaded);
    settings = loaded;
}
catch (SampleException ex) { configError = ex.Message; }
var sessions = new SemaphoreSlim(1);
FoundryVoice? foundry = settings is not null ? new(settings) : null;
var cache = new AgentValidationCache();
using var refreshLifetime = new CancellationTokenSource();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.CacheControl = "no-store";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Permissions-Policy"] = "microphone=(self), camera=(), geolocation=()";
    headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; " +
        "connect-src 'self' ws://localhost:" + port + " ws://127.0.0.1:" + port + " ws://[::1]:" + port +
        "; img-src 'self' data:; media-src 'self' blob:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'";

    if (!LocalBoundary.HostAllowed(context.Request.Host, port) ||
        context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))
    {
        context.Response.StatusCode = 400;
        return;
    }
    if (!LocalBoundary.OriginAllowed(context.Request, context.Request.Path == "/ws" || context.WebSockets.IsWebSocketRequest))
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/health", () => Results.Json(new
{
    configured = settings is not null, error = configError, active_sessions = 1 - sessions.CurrentCount,
    max_sessions = 1, recording = false, native_voice = true, performance_logging = settings?.PerformanceLogging == true
}));
app.MapGet("/ws", async (HttpContext context, IHttpClientFactory clients) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    if (settings is null || foundry is null)
    {
        await SendFailureAsync(socket, "configuration", configError ?? "Configure the sample first.");
        return;
    }
    if (!sessions.Wait(0))
    {
        await SendFailureAsync(socket, "session_busy", "One local conversation is already open.");
        return;
    }
    using var sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    sessionLifetime.CancelAfter(TimeSpan.FromMinutes(10));
    var trace = new PerformanceTrace(settings.PerformanceLogging, app.Logger);
    try
    {
        AgentCheck checkedAgent;
        IVoiceSession voice;
        using (var setup = CancellationTokenSource.CreateLinkedTokenSource(sessionLifetime.Token))
        {
            setup.CancelAfter(TimeSpan.FromSeconds(25));
            checkedAgent = settings.LocalAgentValidation && cache.TryRead() is { } cached
                ? cached : await foundry.ValidateAsync(setup.Token);
            voice = await foundry.ConnectAsync(settings.AgentName ??
                throw new SampleException("agent_missing", "Configure a native voice agent first."), setup.Token);
        }
        using (voice)
        using (var http = clients.CreateClient("webiq"))
        {
            var bridge = new VoiceBridge(voice, new WebIqClient(http, settings),
                (message, ct) => Wire.SendAsync(socket, message, ct).AsTask(), checkedAgent.Greeting, trace);
            await bridge.RunAsync(socket, sessionLifetime.Token);
        }
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Ended", close.Token);
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex)
    {
        var (code, message) = Commands.PublicFailure(ex);
        app.Logger.LogWarning("Voice session ended with {Code} ({ExceptionType})", code, ex.GetType().Name);
        await SendFailureAsync(socket, code, message);
    }
    finally
    {
        trace.Mark("session_end", 0);
        sessions.Release();
    }
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

Task refresh = settings?.LocalAgentValidation == true && foundry is not null
    ? cache.RefreshLoopAsync(foundry.ValidateAsync, app.Logger, refreshLifetime.Token)
    : Task.CompletedTask;
try { await app.RunAsync(); }
finally
{
    await refreshLifetime.CancelAsync();
    await refresh;
    sessions.Dispose();
}
return 0;

static string SampleRoot(string contentRoot)
{
    if (Path.GetFileName(contentRoot) == "FoundryVoiceAgent" &&
        Directory.GetParent(contentRoot) is { Name: "src", Parent: { } sample })
        return sample.FullName;
    return contentRoot;
}

static async Task SendFailureAsync(WebSocket socket, string code, string message)
{
    if (socket.State != WebSocketState.Open)
        return;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    try
    {
        await Wire.SendAsync(socket, new { type = "error", code, message, fatal = true }, timeout.Token);
        await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Voice session ended", timeout.Token);
    }
    catch (WebSocketException) { }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
}

public static class LocalBoundary
{
    public static bool HostAllowed(HostString host, int port) =>
        host.Port == port && host.Host.ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]" or "::1";

    public static bool OriginAllowed(HttpRequest request, bool required)
    {
        var origins = request.Headers.Origin;
        return origins.Count == 0 ? !required :
            origins.Count == 1 && string.Equals(origins[0], $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);
    }
}
