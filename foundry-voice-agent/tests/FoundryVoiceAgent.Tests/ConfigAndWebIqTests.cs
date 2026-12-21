using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using FoundryVoiceAgent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace FoundryVoiceAgent.Tests;

public sealed class ConfigAndWebIqTests
{
    private const string ProjectEndpoint = "https://example.services.ai.azure.com/api/projects/example";
    private const string ApiKey = "sample-key-do-not-echo";
    private const string EmptyResults = """{"results":[]}""";

    [Fact]
    public void EnvironmentOverridesAppsettingsAndBlankValuesUseDefaults()
    {
        var defaults = SampleSettings.Load(Configuration(), ".", expectAgent: false);
        Assert.False(defaults.PerformanceLogging);
        Assert.True(defaults.LocalAgentValidation);
        Assert.Equal(SampleSettings.DefaultWebIqEndpoint, defaults.WebIqEndpoint.AbsoluteUri);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FOUNDRY_PROJECT_ENDPOINT"] = ProjectEndpoint,
            ["FOUNDRY_VOICE_AGENT_NAME"] = "app-agent",
            ["FOUNDRY_VOICE_AGENT_VERSION"] = "2",
            ["WEBIQ_API_KEY"] = "",
            ["WEBIQ_ENDPOINT"] = "",
            ["AZURE_TENANT_ID"] = "",
            ["PERF_LOG_ENABLED"] = "1",
            ["LOCAL_AGENT_VALIDATION_ENABLED"] = "1"
        }).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WEBIQ_API_KEY"] = $" {ApiKey} ",
            ["LOCAL_AGENT_VALIDATION_ENABLED"] = "0",
            ["PERF_LOG_ENABLED"] = " "
        }).Build();

        var settings = SampleSettings.Load(config, ".");
        Assert.Equal(ProjectEndpoint, settings.ProjectEndpoint.AbsoluteUri);
        Assert.Equal("app-agent", settings.AgentName);
        Assert.Equal("2", settings.AgentVersion);
        Assert.Null(settings.TenantId);
        Assert.Equal(ApiKey, settings.WebIqApiKey);
        Assert.False(settings.PerformanceLogging);
        Assert.False(settings.LocalAgentValidation);
        Assert.DoesNotContain(ApiKey, settings.ToString());
    }

    [Fact]
    public void UserSecretsLoadAfterAppsettingsAndBeforeEnvironmentVariables()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var appsettings = Path.Combine(folder.FullName, "appsettings.json");
            var secrets = Path.Combine(folder.FullName, "secrets.json");
            File.WriteAllText(appsettings, """{"FOUNDRY_VOICE_AGENT_TEST_ORDER":"appsettings"}""");
            File.WriteAllText(secrets, """{"FOUNDRY_VOICE_AGENT_TEST_ORDER":"secrets"}""");
            var builder = new ConfigurationBuilder().AddJsonFile(appsettings)
                .AddEnvironmentVariables("FOUNDRY_VOICE_AGENT_TEST_").AddEnvironmentVariables();
            SampleSettings.AddUserSecrets(builder, secrets);
            SampleSettings.AddUserSecrets(builder, null);

            Assert.Equal(4, builder.Sources.Count);
            Assert.Equal(secrets, Assert.IsType<JsonConfigurationSource>(builder.Sources[2]).FileProvider!
                .GetFileInfo(((JsonConfigurationSource)builder.Sources[2]).Path!).PhysicalPath);
            Assert.IsType<EnvironmentVariablesConfigurationSource>(builder.Sources[3]);
            Assert.Equal("secrets", builder.Build()["FOUNDRY_VOICE_AGENT_TEST_ORDER"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(null, 8765)]
    [InlineData(" ", 8765)]
    [InlineData("9000", 9000)]
    public void PortComesFromConfiguration(string? value, int expected) =>
        Assert.Equal(expected, SampleSettings.ReadPort(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PORT"] = value }).Build()));

    [Theory]
    [InlineData("80")]
    [InlineData("70000")]
    [InlineData("+9000")]
    [InlineData("private")]
    public void RejectsInvalidPortWithoutEchoingInput(string value)
    {
        var error = Assert.Throws<SampleException>(() => SampleSettings.ReadPort(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PORT"] = value }).Build()));
        Assert.Equal("configuration", error.Code);
        Assert.DoesNotContain(value, error.Message);
    }

    [Theory]
    [InlineData("FOUNDRY_PROJECT_ENDPOINT", "https://private.example.org/api/projects/example")]
    [InlineData("FOUNDRY_PROJECT_ENDPOINT", ProjectEndpoint + "?q=private")]
    [InlineData("WEBIQ_ENDPOINT", "https://private.example.org/v3/auto")]
    [InlineData("AZURE_TENANT_ID", "private")]
    [InlineData("PERF_LOG_ENABLED", "true")]
    [InlineData("LOCAL_AGENT_VALIDATION_ENABLED", "true")]
    [InlineData("FOUNDRY_VOICE_AGENT_NAME", "private")]
    [InlineData("FOUNDRY_VOICE_AGENT_VERSION", "private")]
    public void RejectsInvalidConfigurationWithoutEchoingInput(string key, string value)
    {
        var error = Assert.Throws<SampleException>(() => SampleSettings.Load(Configuration((key, value)), ".", expectAgent: false));
        Assert.Equal("configuration", error.Code);
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public void CredentialSelectionUsesTenantScopedAzureCliWithoutRequestingAToken()
    {
        const string tenant = "00112233-4455-6677-8899-aabbccddeeff";
        var settings = SampleSettings.Load(Configuration(("AZURE_TENANT_ID", tenant)), ".", expectAgent: false);
        Assert.Equal(tenant, settings.TenantId);
        Assert.IsType<AzureCliCredential>(settings.CreateCredential());
    }

    [Fact]
    public void RecordedPinIsProjectBoundAndAnExplicitPairDoesNotRewriteIt()
    {
        using var root = new SampleRoot();
        Assert.Null(SampleSettings.Load(Configuration(), root.Path, expectAgent: false).AgentName);
        Assert.Equal("agent_not_configured", Assert.Throws<SampleException>(() =>
            SampleSettings.Load(Configuration(), root.Path)).Code);

        var pin = $$"""{"name":"recorded","version":"1","project_endpoint":"{{ProjectEndpoint}}"}""";
        root.WritePin(pin);
        var pinned = SampleSettings.Load(Configuration(("FOUNDRY_PROJECT_ENDPOINT", ProjectEndpoint + "/")), root.Path);
        Assert.Equal("recorded", pinned.AgentName);
        Assert.Equal("1", pinned.AgentVersion);
        Assert.Equal(root.Path, pinned.Root);

        var config = Configuration(("FOUNDRY_PROJECT_ENDPOINT", ProjectEndpoint + "-other"));
        Assert.Contains("different Foundry project", Assert.Throws<SampleException>(() =>
            SampleSettings.Load(config, root.Path)).Message);
        config["FOUNDRY_VOICE_AGENT_NAME"] = "explicit";
        config["FOUNDRY_VOICE_AGENT_VERSION"] = "2";
        Assert.Equal("explicit", SampleSettings.Load(config, root.Path).AgentName);
        Assert.Equal(pin, File.ReadAllText(root.Pin));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"name":42,"version":"1","project_endpoint":"DO_NOT_ECHO"}""")]
    [InlineData("""{"name":"recorded","version":"1","project_endpoint":null}""")]
    [InlineData("""{"name":"DO_NOT_ECHO""")]
    public void MalformedPinReportsOnlySafeMetadataGuidance(string pin)
    {
        using var root = new SampleRoot();
        root.WritePin(pin);
        var error = Assert.Throws<SampleException>(() => SampleSettings.Load(Configuration(), root.Path, expectAgent: false));
        Assert.Equal("configuration", error.Code);
        Assert.Contains("recorded agent metadata", error.Message);
        Assert.DoesNotContain("DO_NOT_ECHO", error.ToString());
    }

    [Fact]
    public void CompleteExplicitAgentPairIgnoresMalformedPin()
    {
        using var root = new SampleRoot();
        const string malformed = "{malformed pin";
        root.WritePin(malformed);
        var settings = SampleSettings.Load(Configuration(
            ("FOUNDRY_VOICE_AGENT_NAME", "explicit"), ("FOUNDRY_VOICE_AGENT_VERSION", "3")), root.Path);
        Assert.Equal("explicit", settings.AgentName);
        Assert.Equal("3", settings.AgentVersion);
        Assert.Equal(malformed, File.ReadAllText(root.Pin));
    }

    [Fact]
    public async Task PostsExactAutoRequestAndReturnsTimingForEmptyResults()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler(async (request, ct) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.microsoft.ai/v3/auto", request.RequestUri?.AbsoluteUri);
            Assert.Equal(ApiKey, Assert.Single(request.Headers.GetValues("x-apikey")));
            var content = Assert.IsAssignableFrom<HttpContent>(request.Content);
            Assert.Equal("application/json", content.Headers.ContentType?.MediaType);
            using var json = JsonDocument.Parse(await content.ReadAsStringAsync(ct));
            using var expected = JsonDocument.Parse("""
                {"query":" news today ","language":"en","region":"US","mode":"lite",
                 "responseFilter":["web","news"],"maxResponseLength":3000,"maxCitations":5}
                """);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, json.RootElement));
            return Response(EmptyResults);
        }));

        var result = await Client(http).SearchAsync(" news today ", CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Empty(result.Sources);
        Assert.True(double.IsFinite(result.DurationMs));
        Assert.True(result.DurationMs >= 0);
    }

    [Fact]
    public async Task FiltersUnsafeCitationsAndKeepsBoundedResultScopedEvidence()
    {
        string[] unsafeUrls =
        [
            "javascript:alert(1)", "data:text/html,evil", "http://127.0.0.1/private", "http://localhost/",
            "http://2130706433/", "http://0x7f000001/", "http://0177.0.0.1/", "http://10.2.3.4/",
            "http://100.64.0.1/", "http://192.0.2.1/", "http://[::1]/", "https://example.org:1234/",
            "https://example.org/\nfoo", "https://example.org\\@evil.org", "http://host.internal./a",
            "http://host.local/a", "https://user@example.com/", "https://@example.com/", "https://%31%32%37.0.0.1/",
            "https://example.org/" + new string('a', 2049)
        ];
        var firstCitations = unsafeUrls.Select(url => new { title = "unsafe", url, isAdult = false }).Concat(
        [
            new { title = new string('T', 250), url = "https://example.org/a", isAdult = false },
            new { title = "duplicate", url = "https://example.org/a", isAdult = false },
            new { title = "adult", url = "https://example.org/b", isAdult = true },
            new { title = " ", url = "https://example.org/c", isAdult = false }
        ]);
        var payload = JsonSerializer.Serialize(new
        {
            results = new object[]
            {
                new { evidence = new { type = "text", content = "Evidence A" }, citations = firstCitations },
                new { evidence = new { type = "media/image", content = new { } } },
                new
                {
                    evidence = new { type = "text", content = new string('B', 3200) },
                    citations = Enumerable.Range(1, 6).Select(i => new { title = $"Story {i}", url = $"http://8.8.8.8/{i}" })
                }
            }
        });
        using var http = RespondWith(payload);

        var result = await Client(http).SearchAsync("news", CancellationToken.None);

        Assert.Equal(5, result.Sources.Count);
        Assert.Equal(new Source("s1", new string('T', 200), "https://example.org/a", "Evidence A"), result.Sources[0]);
        Assert.Equal(new Source("s2", "Story 1", "http://8.8.8.8/1", new string('B', 3000)), result.Sources[1]);
        Assert.Equal("Story 4", result.Sources[^1].Title);
    }

    [Theory]
    [InlineData("DO_NOT_ECHO")]
    [InlineData("[]")]
    [InlineData("""{"error":"DO_NOT_ECHO","results":[]}""")]
    [InlineData("""{"errorCode":"DO_NOT_ECHO","results":[]}""")]
    [InlineData("""{"results":null}""")]
    [InlineData("""{"results":[42]}""")]
    [InlineData("""{"results":[{"evidence":{"type":"text","content":1}}]}""")]
    [InlineData("""{"results":[{"evidence":{"type":"text","content":"evidence"},"citations":[42]}]}""")]
    public async Task MalformedPayloadIsASanitizedSchemaError(string payload)
    {
        using var http = RespondWith(payload);
        var error = await Assert.ThrowsAsync<SampleException>(() => Client(http).SearchAsync("news", CancellationToken.None));
        Assert.Equal("webiq_schema", error.Code);
        Assert.DoesNotContain("DO_NOT_ECHO", error.ToString());
    }

    [Theory]
    [InlineData(302)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task StatusErrorDoesNotExposeResponseBodyOrRedirect(int status)
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            calls++;
            var response = Response("DO_NOT_ECHO", (HttpStatusCode)status);
            response.Headers.Location = new Uri("https://private.example.org/");
            return Task.FromResult(response);
        }));
        var error = await Assert.ThrowsAsync<SampleException>(() => Client(http).SearchAsync("news", CancellationToken.None));
        Assert.Equal($"webiq_http_{status}", error.Code);
        Assert.DoesNotContain("DO_NOT_ECHO", error.ToString());
        Assert.DoesNotContain("private.example.org", error.ToString());
        Assert.True(error.DurationMs >= 0);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(512_000, true)]
    [InlineData(512_001, false)]
    public async Task EnforcesByteLimitOnStreamWithoutContentLength(int bytes, bool accepted)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnknownLengthStream(Encoding.UTF8.GetBytes(EmptyResults.PadRight(bytes))))
        })));
        var search = Client(http).SearchAsync("news", CancellationToken.None);
        if (accepted)
            Assert.Empty((await search).Sources);
        else
            Assert.Equal("webiq_size", (await Assert.ThrowsAsync<SampleException>(() => search)).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task InvalidQueryIsNotDispatched(string? query)
    {
        using var http = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException("Unexpected dispatch.")));
        var error = await Assert.ThrowsAsync<SampleException>(() =>
            Client(http).SearchAsync(query ?? new string('q', 1001), CancellationToken.None));
        Assert.Equal("invalid_query", error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<example-api-key>")]
    [InlineData("unsafe\r\nheader")]
    public async Task MissingOrInvalidKeyIsNotDispatched(string key)
    {
        using var http = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException("Unexpected dispatch.")));
        var error = await Assert.ThrowsAsync<SampleException>(() => Client(http, key).SearchAsync("news", CancellationToken.None));
        Assert.Equal("webiq_not_configured", error.Code);
        Assert.DoesNotContain("unsafe", error.ToString());
    }

    [Fact]
    public async Task CallerCancellationPropagatesButTransportTimeoutIsSanitized()
    {
        using var cancellation = new CancellationTokenSource();
        using var cancelledHttp = new HttpClient(new StubHandler((_, ct) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(cancelledHttp).SearchAsync("news", cancellation.Token));

        using var timedOutHttp = new HttpClient(new StubHandler((_, _) => throw new TaskCanceledException("DO_NOT_ECHO")));
        var error = await Assert.ThrowsAsync<SampleException>(() => Client(timedOutHttp).SearchAsync("news", CancellationToken.None));
        Assert.Equal("webiq_timeout", error.Code);
        Assert.DoesNotContain("DO_NOT_ECHO", error.ToString());
    }

    private static WebIqClient Client(HttpClient http, string key = ApiKey) =>
        new(http, SampleSettings.Load(Configuration(("WEBIQ_API_KEY", key)), ".", expectAgent: false));

    private static IConfigurationRoot Configuration(params (string Name, string Value)[] overrides)
    {
        var values = new Dictionary<string, string?> { ["FOUNDRY_PROJECT_ENDPOINT"] = ProjectEndpoint };
        foreach (var (name, value) in overrides)
            values[name] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static HttpResponseMessage Response(string payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };

    private static HttpClient RespondWith(string payload) =>
        new(new StubHandler((_, _) => Task.FromResult(Response(payload))));

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class UnknownLengthStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    private sealed class SampleRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.GetFullPath($".config-tests-{Guid.NewGuid():N}");
        public string Pin => System.IO.Path.Combine(Path, ".foundry", "agent.json");

        public void WritePin(string json)
        {
            Directory.CreateDirectory(System.IO.Path.Combine(Path, ".foundry"));
            File.WriteAllText(Pin, json);
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
