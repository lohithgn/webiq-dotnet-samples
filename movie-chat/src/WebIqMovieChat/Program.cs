using WebIqMovieChat;
using WebIqMovieChat.Components;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new RetrievalLogging(
    Environment.GetEnvironmentVariable("MOVIE_CHAT_LOG_RETRIEVAL_DETAILS") != "false"));

AppConfig? config = null;
string? setupError = null;
Func<string, string?> env = Environment.GetEnvironmentVariable;
try
{
    var configPath = env("MOVIE_CHAT_CONFIG") ?? Path.Combine(AppContext.BaseDirectory, "config.json");
    config = AppConfig.Parse(File.ReadAllText(configPath));
    config.ValidateOpenAi();
    var key = AppConfig.Required(env, "AZURE_OPENAI_API_KEY");
    AppConfig.Required(env, "AZURE_TENANT_ID");
    AppConfig.Required(env, "AZURE_CLIENT_ID");
    AppConfig.Required(env, "AZURE_CLIENT_CERTIFICATE_PATH");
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
    builder.Services.AddSingleton(_ => new WebIqAuth(env));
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
catch (Exception error) when (error is ConfigurationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
{
    setupError = error is ConfigurationException ? error.Message :
        "Check that config.json is valid and that the configuration and query guidance files are readable.";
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
