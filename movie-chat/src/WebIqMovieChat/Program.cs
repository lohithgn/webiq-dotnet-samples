using WebIqMovieChat;
using WebIqMovieChat.Components;

// Load appsettings.json from the output folder even when the app starts from another working directory.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseStaticWebAssets();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new RetrievalLogging(!string.Equals(
    builder.Configuration["MOVIE_CHAT_LOG_RETRIEVAL_DETAILS"]?.Trim(), "false", StringComparison.OrdinalIgnoreCase)));

AppConfig? config = null;
string? setupError = null;
Func<string, string?> settingsValue = name => builder.Configuration[name];
try
{
    config = AppConfig.From(builder.Configuration);
    config.ValidateOpenAi();
    var key = AppConfig.Required(settingsValue, "AZURE_OPENAI_API_KEY");
    AppConfig.Required(settingsValue, "AZURE_TENANT_ID");
    AppConfig.Required(settingsValue, "AZURE_CLIENT_ID");
    AppConfig.Required(settingsValue, "AZURE_CLIENT_CERTIFICATE_PATH");
    var guidance = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Prompts", "webiq-query-guidance.txt")).Trim();
    if (guidance.Length == 0)
        throw new ConfigurationException("Web IQ query guidance is empty.");
    var settings = config;
    builder.Services.AddSingleton(settings);
    builder.Services.AddSingleton(new ModelCompletion(settings, key));
    builder.Services.AddSingleton<IModelCompletion>(sp => sp.GetRequiredService<ModelCompletion>());
    builder.Services.AddSingleton(sp => new QueryPlanner(sp.GetRequiredService<IModelCompletion>(), guidance,
        settings.Planning, sp.GetRequiredService<TimeProvider>()));
    builder.Services.AddSingleton(sp => new SessionStore(settings.Server, sp.GetRequiredService<TimeProvider>()));
    builder.Services.AddSingleton(_ => new WebIqAuth(settingsValue));
    builder.Services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan });
    builder.Services.AddSingleton<IWebIqSearch>(sp => new WebIqClient(sp.GetRequiredService<HttpClient>(),
        ct => sp.GetRequiredService<WebIqAuth>().GetTokenAsync(ct), settings.WebIq, sp.GetRequiredService<RetrievalLogging>(),
        sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<WebIqClient>>()));
    builder.Services.AddSingleton<MovieModel>();
    builder.Services.AddSingleton<MovieChatService>();
}
catch (Exception error) when (error is ConfigurationException or IOException or UnauthorizedAccessException or ArgumentException)
{
    setupError = error is ConfigurationException ? error.Message :
        "Check the app settings and that the query guidance file is readable.";
}

if (string.IsNullOrEmpty(builder.Configuration["urls"]))
    builder.WebHost.UseUrls($"http://localhost:{config?.Server.Port ?? 3000}");
builder.Services.AddSingleton(new MovieChatSetup(setupError));

var app = builder.Build();
if (setupError is not null)
    app.Logger.LogWarning("Movie Chat setup: {SetupError}", setupError);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/health", (MovieChatSetup setup) => setup.Error is null ? Results.Ok(new { status = "ok" }) :
    Results.Json(new { status = "configuration_required" }, statusCode: 503));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();

public sealed record MovieChatSetup(string? Error);
