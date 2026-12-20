using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Spectre.Console.Testing;
using Xunit;

public sealed class BriefingTests
{
    private static readonly DateOnly Start = new(2026, 1, 25);
    private static readonly DateOnly End = new(2026, 2, 1);
    private static readonly ModelSettings Model = new(new("https://sample.openai.azure.com"), "briefing", "2025-01-01-preview");

    [Fact]
    public async Task RetrievesWebAndNewsAndRendersCitedBriefing()
    {
        var calls = new List<string>();
        var passage = new string('a', 3100);
        using var http = new HttpClient(new Stub(async request =>
        {
            var uri = Assert.IsType<Uri>(request.RequestUri);
            calls.Add(uri.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            var content = Assert.IsAssignableFrom<HttpContent>(request.Content);
            using var json = JsonDocument.Parse(await content.ReadAsStringAsync());
            var payload = json.RootElement;
            if (uri.Host == "api.microsoft.ai")
            {
                Assert.Equal("web-test", Assert.Single(request.Headers.GetValues("x-apikey")));
                Assert.Equal("passage", payload.GetProperty("contentFormat").GetString());
                Assert.Equal(3000, payload.GetProperty("maxLength").GetInt32());
                Assert.Equal(4, payload.GetProperty("maxResults").GetInt32());
                Assert.Equal("GB", payload.GetProperty("region").GetString());
                Assert.Contains("2026-01-25 through 2026-02-01", payload.GetProperty("query").GetString());
                if (uri.AbsolutePath.EndsWith("/web", StringComparison.Ordinal))
                    return Json(JsonSerializer.Serialize(new
                    {
                        webResults = new[]
                        {
                            new { url = "https://example.com/web", title = "Demand [analysis]", content = passage },
                            new { url = "https://example.com/repeated", title = "Repeated", content = "More evidence" },
                            new { url = "javascript:alert(1)", title = "Invalid scheme", content = "Must not use" }
                        }
                    }));

                return Json("""
                    {"newsResults":[
                        {"url":"https://example.com/repeated","title":"News first","content":"Demand rose","source":"Market Desk"},
                        {"url":"https://example.com/news","title":"Follow-up","content":"Related evidence"}
                    ]}
                    """);
            }

            Assert.Equal("sample.openai.azure.com", uri.Host);
            Assert.Equal("?api-version=2025-01-01-preview", uri.Query);
            Assert.Equal("model-test", Assert.Single(request.Headers.GetValues("api-key")));
            Assert.False(request.Headers.Contains("x-apikey"));
            Assert.Equal(3000, payload.GetProperty("max_completion_tokens").GetInt32());
            Assert.False(payload.TryGetProperty("max_tokens", out _));
            using var prompt = JsonDocument.Parse(payload.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var sources = prompt.RootElement.GetProperty("sources");
            Assert.Equal(3, sources.GetArrayLength());
            Assert.Equal(3000, sources[0].GetProperty("source").GetProperty("Content").GetString()!.Length);
            return ModelResponse("stop", "## Executive Summary\nDemand rose [2].");
        }));
        using var diagnostics = new StringWriter();
        var service = new BriefingServices(http, diagnostics);

        var evidence = await service.RetrieveAsync([Briefing.BuildQueries("Energy", Start, End)[0]],
            4, "GB", "web-test", null, CancellationToken.None);
        var body = await service.GenerateAsync(Model, "model-test", "Energy", Start, End, evidence, CancellationToken.None);
        var report = Briefing.Render("Energy", Start, End, body, evidence);

        Assert.Equal(["/v3/search/web", "/v3/search/news", "/openai/deployments/briefing/chat/completions"], calls);
        Assert.Equal(["Demand [analysis]", "News first", "Follow-up"], evidence.Select(source => source.Title));
        Assert.Contains("Demand rose [[2]](#source-2).", report);
        Assert.Contains("""2. <a id="source-2"></a>[News first](https://example.com/repeated) - Market Desk""", report);
        Assert.Contains(@"Demand \[analysis\]", report);
        Assert.DoesNotContain("Related evidence", report);
        Assert.Contains("service=azure-openai request_id=model-request", diagnostics.ToString());
        Assert.DoesNotContain("model-test", diagnostics.ToString());
        Assert.DoesNotContain("web-test", diagnostics.ToString());
    }

    [Fact]
    public async Task EntraUsesWebIqScopeAndDoesNotSendAnApiKey()
    {
        var credential = new StubCredential();
        using var http = new HttpClient(new Stub(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("token", request.Headers.Authorization?.Parameter);
            Assert.False(request.Headers.Contains("x-apikey"));
            return Task.FromResult(Json("{}"));
        }));

        Assert.Empty(await new BriefingServices(http)
            .RetrieveAsync(["energy"], 5, "US", null, credential, CancellationToken.None));
    }

    [Fact]
    public async Task DoesNotRetryEarlierThanLongServiceGuidance()
    {
        var attempts = 0;
        using var http = new HttpClient(new Stub(_ =>
        {
            attempts++;
            return Task.FromResult(Json("""{"error":{"code":"Throttled"},"retryAfter":"120s"}""",
                HttpStatusCode.TooManyRequests));
        }));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new BriefingServices(http).RetrieveAsync(["energy"], 5, "US", "test", null, CancellationToken.None));
        Assert.Contains("HTTP 429 (Throttled)", error.Message);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RejectsTruncatedModelResponseEvenWhenTextHasValidCitation()
    {
        using var http = new HttpClient(new Stub(_ => Task.FromResult(
            ModelResponse("length", "Claim [1]."))));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new BriefingServices(http).GenerateAsync(Model, "test", "Energy", Start, End,
                [Source(0)], CancellationToken.None));
    }

    [Fact]
    public async Task RetriesWebIqThrottlingAndLogsHeaderTraceAndBodyRequestIds()
    {
        var calls = 0;
        using var diagnostics = new StringWriter();
        using var http = new HttpClient(new Stub(_ =>
        {
            var response = calls++ == 0
                ? Json("""{"errorCode":"Throttled","requestId":"web-request","userMessage":"PRIVATE-ERROR"}""",
                    (HttpStatusCode)430)
                : Json("{}");
            response.Headers.Add("x-traceid", "web-trace");
            return Task.FromResult(response);
        }));

        await new BriefingServices(http, diagnostics).RetrieveAsync(["energy"], 5, "US", "test",
            null, CancellationToken.None);

        Assert.Equal(3, calls);
        var log = diagnostics.ToString();
        Assert.Contains("status=430 request_id=web-request trace_id=web-trace error_code=Throttled", log);
        Assert.Contains("retry=1 delay_seconds=", log);
        Assert.DoesNotContain("PRIVATE-ERROR", log);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, 2)]
    [InlineData(HttpStatusCode.Unauthorized, 1)]
    [InlineData(HttpStatusCode.InternalServerError, 3)]
    public async Task SdkRetriesTransientFailuresAndSanitizesFinalDiagnostics(HttpStatusCode status, int expectedCalls)
    {
        using var diagnostics = new StringWriter();
        var attempts = 0;
        using var http = new HttpClient(new Stub(_ =>
        {
            attempts++;
            if (status == HttpStatusCode.Conflict && attempts == 2)
                return Task.FromResult(ModelResponse("stop", "Claim [1]."));

            var response = Json("""{"error":{"code":"ServiceError","message":"PRIVATE-RESPONSE"}}""", status);
            response.Headers.Add("x-request-id", "model-error-request");
            return Task.FromResult(response);
        }));
        var service = new BriefingServices(http, diagnostics);

        if (status != HttpStatusCode.Conflict)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await service.GenerateAsync(Model, "key", "Energy", Start, End, [Source(0)], CancellationToken.None));
            Assert.Contains($"HTTP {(int)status} (ServiceError)", error.Message);
            Assert.DoesNotContain("PRIVATE-RESPONSE", error.Message);
            Assert.Contains("request_id=model-error-request error_code=ServiceError", diagnostics.ToString());
        }
        else
        {
            Assert.Equal("Claim [1].", await service.GenerateAsync(Model, "key", "Energy", Start, End, [Source(0)],
                CancellationToken.None));
        }

        Assert.Equal(expectedCalls, attempts);
        Assert.DoesNotContain("PRIVATE-RESPONSE", diagnostics.ToString());
    }

    [Fact]
    public async Task SdkRetriesConnectionsAndReportsExhaustionWithoutTransportDetails()
    {
        using var diagnostics = new StringWriter();
        var attempts = 0;
        using var http = new HttpClient(new Stub(_ =>
        {
            attempts++;
            throw new HttpRequestException("PRIVATE-TRANSPORT");
        }));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new BriefingServices(http, diagnostics).GenerateAsync(Model, "key", "Energy", Start, End,
                [Source(0)], CancellationToken.None));

        Assert.Equal(3, attempts);
        Assert.Contains("connection failed", error.Message);
        Assert.DoesNotContain("PRIVATE-TRANSPORT", diagnostics.ToString());
    }

    [Fact]
    public void CapsUniqueSourcesWithoutLettingOneGroupDominate()
    {
        var selected = Briefing.SelectSources(
            [[], Enumerable.Range(0, 20).Select(Source).ToList(), Enumerable.Range(20, 2).Select(Source).ToList()]);
        Assert.Equal(18, selected.Count);
        Assert.Equal([Source(0), Source(20), Source(1), Source(21), Source(2)], selected.Take(5));
        Assert.Equal(Source(15), selected[^1]);
    }

    [Theory]
    [InlineData("No citations")]
    [InlineData("Unknown [2]")]
    [InlineData("Unknown [0]")]
    [InlineData("Claim [1] and [link](https://example.com)")]
    [InlineData("Claim [1] <img src=x>")]
    [InlineData("Claim [1].\n\n![chart][img]\n\n[img]: https://example.invalid/pixel")]
    [InlineData("Claim [1].\n\n![chart][]\n\n[chart]: https://example.invalid/pixel")]
    [InlineData("Claim [1].\n\n![chart]\n\n[chart]: https://example.invalid/pixel")]
    [InlineData("Claim [1].\n\n[chart][img]\n\n[img]: https://example.invalid/chart")]
    [InlineData("Claim [1].\n\n[1]: https://example.invalid/")]
    [InlineData("Claim [1].\n\n![1]")]
    public void RejectsMissingUnknownOrUnsafeCitations(string body) =>
        Assert.Throws<InvalidOperationException>(() => Briefing.Render("Energy", Start, End, body, [Source(0)]));

    [Fact]
    public void PreservesApostrophesAndEscapesMetadataMarkup()
    {
        var source = Source(0) with { Title = "OPEC's [outlook] <draft>", Publisher = "Oil & Gas's desk" };
        var report = Briefing.Render("OPEC's outlook", Start, End, "Claim [1].", [source]);

        Assert.StartsWith("# OPEC's outlook Briefing", report);
        Assert.Contains(@"[OPEC's \[outlook\] &lt;draft&gt;](https://example.com/0)", report);
        Assert.Contains("Oil &amp; Gas's desk", report);
    }

    [Fact]
    public void LinksAdjacentRepeatedAndMultiDigitSources()
    {
        var report = Briefing.Render("Energy", Start, End, "Summary.[1][2][10]\n\nRepeated.[1]",
            Enumerable.Range(1, 10).Select(Source).ToArray());
        Assert.Contains("Summary. [[1]](#source-1) [[2]](#source-2) [[10]](#source-10)", report);
        Assert.Contains("Repeated. [[1]](#source-1)", report);
        Assert.Contains("""10. <a id="source-10"></a>""", report);
    }

    [Theory]
    [InlineData("Uncited")]
    [InlineData("Claim [1].\n\n![chart][img]\n\n[img]: https://example.invalid/pixel")]
    public async Task InvalidReportLeavesExistingOutputUnchanged(string body)
    {
        var output = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(output, "Previous report");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Briefing.WriteAsync(new FileInfo(output), "Energy", Start, End, body, [Source(0)], CancellationToken.None));
            Assert.Equal("Previous report", await File.ReadAllTextAsync(output));
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void ConfigurationRequiresConcreteValuesAndPreservesApiVersion()
    {
        static IConfiguration Settings(string endpoint, string apiVersion) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AZURE_OPENAI_ENDPOINT"] = endpoint,
                ["AZURE_OPENAI_DEPLOYMENT"] = " briefing ",
                ["AZURE_OPENAI_API_VERSION"] = apiVersion,
            })
            .Build();

        Assert.Equal(Model, ModelSettings.Load(Settings("https://sample.openai.azure.com", "2025-01-01-preview")));
        Assert.Contains("AZURE_OPENAI_API_VERSION", Assert.Throws<ArgumentException>(() =>
            ModelSettings.Load(Settings("https://sample.openai.azure.com", "<your-api-version>"))).Message);
        Assert.Contains("AZURE_OPENAI_API_VERSION", Assert.Throws<ArgumentException>(() =>
            ModelSettings.Load(Settings("https://sample.openai.azure.com", " "))).Message);
        Assert.Contains("AZURE_OPENAI_ENDPOINT", Assert.Throws<ArgumentException>(() =>
            ModelSettings.Load(Settings("http://sample.openai.azure.com", "2025-01-01-preview"))).Message);
    }

    [Fact]
    public void LaterConfigurationSourcesWinAndBlankEnvironmentValuesOverrideSecrets()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var settings = Path.Combine(directory.FullName, "appsettings.json");
            var secrets = Path.Combine(directory.FullName, "secrets.json");
            File.WriteAllText(settings, """
                {"AZURE_OPENAI_ENDPOINT":"https://file.openai.azure.com/","AZURE_OPENAI_DEPLOYMENT":"file",
                 "AZURE_OPENAI_API_VERSION":"2024-10-21","WEBIQ_API_KEY":""}
                """);
            File.WriteAllText(secrets, """
                {"AZURE_OPENAI_ENDPOINT":"https://secret.openai.azure.com/","AZURE_OPENAI_DEPLOYMENT":"secret",
                 "WEBIQ_API_KEY":"secret-key"}
                """);

            var config = Settings.Build(settings, secrets, new Dictionary<string, string?>
            {
                ["AZURE_OPENAI_DEPLOYMENT"] = "environment",
                ["WEBIQ_API_KEY"] = " ",
            });
            Assert.Equal(new ModelSettings(new("https://secret.openai.azure.com/"), "environment", "2024-10-21"),
                ModelSettings.Load(config));
            Assert.Contains("WEBIQ_API_KEY", Assert.Throws<ArgumentException>(() =>
                Settings.Require(config, "WEBIQ_API_KEY")).Message);

            var passwords = Settings.Build(settings, secrets, new Dictionary<string, string?>
            {
                ["SPACE_PASSWORD"] = " ",
                ["EMPTY_PASSWORD"] = "",
            });
            Assert.Equal(" ", Settings.Password(passwords, "SPACE_PASSWORD"));
            Assert.Null(Settings.Password(passwords, "EMPTY_PASSWORD"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void MalformedSecretsReportAFriendlyErrorEvenWhenTheEnvironmentHasEveryValue()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var settings = Path.Combine(directory.FullName, "appsettings.json");
            var secrets = Path.Combine(directory.FullName, "secrets.json");
            File.WriteAllText(settings, "{}");
            File.WriteAllText(secrets, "{ not json");
            var environment = new Dictionary<string, string?>
            {
                ["WEBIQ_API_KEY"] = "key",
                ["AZURE_OPENAI_API_KEY"] = "key",
                ["AZURE_OPENAI_ENDPOINT"] = "https://sample.openai.azure.com/",
                ["AZURE_OPENAI_DEPLOYMENT"] = "briefing",
                ["AZURE_OPENAI_API_VERSION"] = "2024-10-21",
            };

            var error = Assert.Throws<ArgumentException>(() => Settings.Build(settings, secrets, environment));
            Assert.Contains("valid JSON", error.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void LoadsAProtectedPfxAndRejectsAnIncorrectPassword()
    {
        const string password = "offline-test-only";
        var path = Path.GetTempFileName();
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=MarketBriefingTest", rsa, HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            using var original = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
            File.WriteAllBytes(path, original.Export(X509ContentType.Pkcs12, password));
            using var loaded = CertificateFile.Load(path, password);
            Assert.True(loaded.HasPrivateKey);
            Assert.Equal(original.Thumbprint, loaded.Thumbprint);
            Assert.ThrowsAny<CryptographicException>(() => CertificateFile.Load(path, "incorrect"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParsesExplicitQueriesAndRejectsAnInvalidLimit()
    {
        var options = Options.Parse(["Energy", "--query", "news", "--query", "risks", "--max-results", "10",
            "--webiq-auth", "entra"]);
        Assert.Equal(["news", "risks"], options.Queries);
        Assert.Equal(10, options.MaxResults);
        Assert.Equal("entra", options.Auth);
        Assert.True(options.Preview);
        Assert.False(Options.Parse(["Energy", "--no-preview", "--region", "GB"]).Preview);
        Assert.Throws<ArgumentException>(() => Options.Parse(["--max-results", "11"]));
    }

    [Fact]
    public void ConsolePreviewRendersReportTextLiterallyWithoutAnchorsOrEntities()
    {
        var console = new TestConsole().Width(200);
        new BriefingConsole(console, animate: false).Preview("""
            # Energy Briefing

            - **Supply** [red]not markup[/] grew [[1]](#source-1).

            1. <a id="source-1"></a>[Grid &amp; Gas &lt;Weekly&gt; \[Q4\]](https://example.com/1)
            """);

        var output = console.Output;
        Assert.Contains("Energy Briefing", output);
        Assert.Contains("[red]not markup[/]", output);
        Assert.Contains("[1]", output);
        Assert.Contains("Grid & Gas <Weekly> [Q4]", output);
        Assert.DoesNotContain("<a id=", output);
        Assert.DoesNotContain("&amp;", output);
        Assert.DoesNotContain("HtmlEntityInline", output);
    }

    [Fact]
    public void ConsolePreviewKeepsCodeUnlinksPercentEncodedUrlsAndStripsControlCharacters()
    {
        var markdown = "Code `P&amp;L` and \u001b[2Jtitle.\n\n" +
            "[energy outlook](https://example.com/energy%20outlook) and [plain](https://example.com/plain)\n\n" +
            "Bare https://example.com/bare%20link here.\n\n" +
            "[entity](https://example.com/?q=&#27;c)\n";
        var prepared = BriefingConsole.ForConsole(markdown);

        Assert.Contains("`P&amp;L`", prepared);
        Assert.DoesNotContain('\u001b', prepared);
        Assert.Contains("[2Jtitle", prepared);
        Assert.DoesNotContain("](https://example.com/energy%20outlook)", prepared);
        Assert.Contains("energy outlook", prepared);
        Assert.Contains("[plain](https://example.com/plain)", prepared);

        var console = new TestConsole().Width(200).EmitAnsiSequences();
        new BriefingConsole(console, animate: false).Preview(markdown);
        Assert.DoesNotContain("%2520", console.Output);
        Assert.Contains("https://example.com/bare%20link", console.Output);
        Assert.DoesNotContain("?q=\u001b", console.Output, StringComparison.Ordinal);
        Assert.Contains("entity", console.Output);
        Assert.DoesNotContain("\u001b[2J", console.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConsoleSummaryAndResultShowUntrustedTextLiterally()
    {
        var console = new TestConsole().Width(200);
        var ui = new BriefingConsole(console, animate: false);
        ui.Summary(Options.Parse(["Energy [bold]", "--query", "[link=x]q[/]"]), ["[link=x]q[/]"], Start, End);
        Assert.Equal(3, await ui.StepAsync("Searching Web IQ", () => Task.FromResult(3)));
        var path = Path.Combine(Path.GetTempPath(), "brief [1].md");
        ui.Done(path, 3, TimeSpan.FromSeconds(2));
        BriefingConsole.Error(console, "bad [value]");

        var output = console.Output;
        Assert.Contains("Energy [bold]", output);
        Assert.Contains("[link=x]q[/]", output);
        Assert.Contains("Searching Web IQ", output);
        Assert.Contains(path, output);
        Assert.Contains("3 sources", output);
        Assert.Contains("Error: bad [value]", output);

        var escaped = new TestConsole().Width(200).EmitAnsiSequences();
        new BriefingConsole(escaped, animate: false).Done(Path.Combine(Path.GetTempPath(), "a\u001b[2Jb.md"), 1, TimeSpan.Zero);
        Assert.DoesNotContain("\u001b[2J", escaped.Output, StringComparison.Ordinal);
        Assert.Contains("a[2Jb.md", escaped.Output);
    }

    private static Evidence Source(int id) => new($"Source {id}", $"https://example.com/{id}", "Passage",
        "energy", "web", null, null);

    private static HttpResponseMessage Json(string content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage ModelResponse(string finishReason, string text)
    {
        var response = Json(JsonSerializer.Serialize(new
        {
            id = "completion", @object = "chat.completion", created = 0, model = "briefing",
            choices = new[]
            {
                new { index = 0, finish_reason = finishReason, message = new { role = "assistant", content = text } }
            }
        }));
        response.Headers.Add("x-request-id", "model-request");
        return response;
    }

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request);
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.microsoft.ai/.default", Assert.Single(context.Scopes));
            return new("token", DateTimeOffset.UtcNow.AddMinutes(5));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(context, cancellationToken));
    }
}
