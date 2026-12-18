using System.Text.Json;
using FoundryVoiceAgent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

public sealed class SetupTests
{
    [Theory]
    [InlineData("voice", false, "7", null, true)]
    [InlineData("voice", false, "7", "template", true)]
    [InlineData("voice", false, "7", "llm_generated", true)]
    [InlineData("voice", false, "7", "unknown", false)]
    [InlineData("voice", true, "7", null, false)]
    [InlineData("voice", null, "7", null, false)]
    [InlineData("prompt", false, "7", null, false)]
    [InlineData("voice", false, "8", null, false)]
    public void Agent_validation_requires_explicit_privacy_and_latest_version_pin(
        string kind, bool? store, string version, string? greeting, bool valid)
    {
        var metadata = JsonSerializer.SerializeToElement(new
        {
            version, definition = new { kind, store, greeting = greeting is null ? null : new { type = greeting } }
        });
        if (valid)
            Assert.Equal(greeting, FoundryVoice.ValidateDefinition(metadata, "7").Greeting);
        else
            Assert.Throws<SampleException>(() => FoundryVoice.ValidateDefinition(metadata, "7"));
    }

    [Fact]
    public async Task Validation_age_starts_before_remote_check_and_failed_refresh_invalidates()
    {
        var clock = new ManualClock();
        var cache = new AgentValidationCache(clock);
        await cache.RefreshAsync(_ =>
        {
            clock.Advance(29);
            return Task.FromResult(new AgentCheck(null));
        }, TestContextToken);
        Assert.NotNull(cache.TryRead());
        clock.Advance(1);
        Assert.Null(cache.TryRead());
        await cache.RefreshAsync(_ => Task.FromResult(new AgentCheck("template")), TestContextToken);
        Assert.Equal("template", cache.TryRead()?.Greeting);
        await Assert.ThrowsAsync<SampleException>(() =>
            cache.RefreshAsync(_ => throw new SampleException("agent_version", "Version changed"), TestContextToken));
        Assert.Null(cache.TryRead());
    }

    [Fact]
    public async Task Offline_preflight_does_not_need_an_existing_agent_or_authentication()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FOUNDRY_PROJECT_ENDPOINT"] = "https://example.services.ai.azure.com/api/projects/sample",
            ["WEBIQ_API_KEY"] = "test-key-not-a-secret"
        }).Build();
        Assert.Equal(0, await Commands.RunAsync(["preflight"], config, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        Assert.Equal(1, await Commands.RunAsync(["preflight", "--online"], config, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void Websocket_requires_an_exact_loopback_origin()
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = "http";
        request.Host = new HostString("localhost", 8765);
        Assert.True(LocalBoundary.HostAllowed(request.Host, 8765));
        Assert.False(LocalBoundary.HostAllowed(new HostString("external.test", 8765), 8765));
        Assert.False(LocalBoundary.OriginAllowed(request, required: true));
        request.Headers.Origin = "http://localhost:8766";
        Assert.False(LocalBoundary.OriginAllowed(request, required: true));
        request.Headers.Origin = "http://localhost:8765";
        Assert.True(LocalBoundary.OriginAllowed(request, required: true));
    }

    [Fact]
    public void Performance_tracing_is_opt_in_and_accepts_only_content_free_milestones()
    {
        var log = new RecordingLogger();
        new PerformanceTrace(false, log).Mark("ready", 0);
        var trace = new PerformanceTrace(true, log);
        trace.Mark("a transcript: this must not be logged", 1, 1);
        trace.Mark("search_finished", 1, double.NaN);
        trace.Mark("search_finished", 1, 12.5);
        string record = Assert.Single(log.Messages);
        Assert.Contains("search_finished", record);
        Assert.Contains("turn=1", record);
        Assert.DoesNotContain("transcript", record);
    }

    private static CancellationToken TestContextToken => CancellationToken.None;

    private sealed class ManualClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => ticks;
        public void Advance(long seconds) => ticks += seconds;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
