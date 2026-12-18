using System.Net;
using System.Text;
using System.Text.Json;

namespace WebIqClaimCheck.Tests;

public sealed class AutoClientTests
{
    [Fact]
    public void BuildRequestUsesDocumentedDefaults()
    {
        var body = JsonSerializer.Deserialize<JsonElement>(AutoClient.BuildRequest("  The Eiffel Tower is taller than 300 metres. "));
        var expected = JsonSerializer.Deserialize<JsonElement>("""
            {"query":"The Eiffel Tower is taller than 300 metres.","mode":"lite","language":"en","region":"US",
             "maxResponseLength":30000,"responseFilter":["web","news"]}
            """);
        Assert.True(JsonElement.DeepEquals(expected, body));
    }

    [Theory]
    [InlineData("", "lite", "en", "US")]
    [InlineData(" ", "lite", "en", "US")]
    [InlineData("claim", "deep", "en", "US")]
    [InlineData("claim", "lite", "eng", "US")]
    [InlineData("claim", "lite", "en", "USA")]
    public void InvalidInputIsRejected(string claim, string mode, string language, string region) =>
        Assert.Throws<ArgumentException>(() => AutoClient.BuildRequest(claim, mode, language, region));

    [Fact]
    public void ClaimLimitCountsUnicodeCharacters()
    {
        var claim = string.Concat(Enumerable.Repeat("\U0001F680", 1000));
        Assert.Equal(claim, JsonSerializer.Deserialize<JsonElement>(AutoClient.BuildRequest(claim)).GetProperty("query").GetString());
        Assert.Throws<ArgumentException>(() => AutoClient.BuildRequest(claim + "x"));
    }

    [Fact]
    public void RequestBodyMatchesHttpxBytesAndPythonStrip()
    {
        // Expected bytes produced by the original sample: httpx json=, after str.strip() (which removes U+001C-U+001F).
        var body = AutoClient.BuildRequest("\u001f Caf\u00e9 \"q\" </b> \\ \U0001F600\n\u0001 \u001c");
        Assert.Equal("""{"query":"Café \"q\" </b> \\ 😀\n\u0001","mode":"lite","language":"en","region":"US","maxResponseLength":30000,"responseFilter":["web","news"]}""", body);
        Assert.Throws<ArgumentException>(() => AutoClient.BuildRequest("\u001c\u001d"));
    }

    [Fact]
    public async Task ResponseEncodingIsDetectedLikePythonJson()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("""{"results":[]}""")).ToArray();
        using var service = new FakeService(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        var response = await service.Client.SearchAsync("k", "claim");
        Assert.Equal(0, response.GetProperty("results").GetArrayLength());
    }

    [Fact]
    public async Task SearchSendsTheExpectedRequestOnce()
    {
        using var service = new FakeService(FakeService.Reply(200, """{"results":[]}"""));
        var response = await service.Client.SearchAsync(" test-key ", " claim ", "advanced", "EN", "us");
        Assert.Equal(0, response.GetProperty("results").GetArrayLength());
        var request = Assert.Single(service.Calls);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(AutoClient.Endpoint, request.Url);
        Assert.Equal("test-key", request.Key);
        Assert.Equal("application/json", request.Accept);
        Assert.Equal("application/json", request.ContentType);

        var expected = JsonSerializer.Deserialize<JsonElement>("""
            {"query":"claim","mode":"advanced","language":"en","region":"US","maxResponseLength":30000,"responseFilter":["web","news"]}
            """);
        Assert.True(JsonElement.DeepEquals(expected, request.Body));
    }

    [Fact]
    public async Task InvalidKeyNeverReachesService()
    {
        using var service = new FakeService();
        await Assert.ThrowsAsync<ArgumentException>(() => service.Client.SearchAsync("bad key", "claim"));
        Assert.Empty(service.Calls);
    }

    [Theory]
    [InlineData(null, "\"30s\"", 30)]
    [InlineData("40", "\"30s\"", 40)]
    [InlineData("Fri, 06 Nov 2026 12:00:20 GMT", "\"2026-11-06T14:00:30+02:00\"", 30)]
    [InlineData("30.5", "null", 30.5)]
    [InlineData("Fri, 06 Nov 2026 07:00:30 EST", "null", 30)]
    public async Task RetryHonorsTheLongerServiceDelay(string? header, string bodyValue, double seconds)
    {
        using var service = new FakeService(FakeService.Reply(429, $$"""{"errorCode":"AuthUserThrottled","retryAfter":{{bodyValue}}}""", header),
            FakeService.Reply(200, """{"results":[]}"""));
        await service.Client.SearchAsync("k", "claim");
        Assert.Equal(2, service.Calls.Count);
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.Single(service.Delays));
    }

    [Theory]
    [InlineData(429, """{"retryAfter":"120s"}""", null, "more than 60 seconds")]
    [InlineData(429, """{"retryAfter":30}""", "20", "Retry guidance was invalid")]
    [InlineData(429, """{"retryAfter":"30s"}""", "tomorrow", "Retry guidance was invalid")]
    [InlineData(429, """{"retryAfter":"2026-11-06T12:00:30"}""", null, "Retry guidance was invalid")]
    [InlineData(429, "{}", "Fri Nov  6 12:00:30 2026", "Retry guidance was invalid")]
    [InlineData(429, """{"errorCode":"AuthUserDailyUsageExceeded"}""", null, "00:00 UTC")]
    [InlineData(302, "", null, "Redirects are not followed")]
    [InlineData(200, "not json", null, "invalid JSON")]
    [InlineData(200, "[]", null, "unexpected response object")]
    [InlineData(200, """{"errorCode":null}""", null, "unexpected response object")]
    public async Task FailureDoesNotRetry(int status, string body, string? header, string message)
    {
        var reply = FakeService.Reply(status, body, header);
        if (status == 302)
            reply.Headers.Location = new Uri("https://elsewhere.example/");
        using var service = new FakeService(reply);
        var error = await Assert.ThrowsAsync<AutoException>(() => service.Client.SearchAsync("k", "claim"));
        Assert.Contains(message, error.Message);
        Assert.Single(service.Calls);
        Assert.Empty(service.Delays);
    }

    [Fact]
    public async Task UnauthorizedShowsOnlySafeDiagnostics()
    {
        const string trace = "0123456789abcdef0123456789abcdef";
        const string key = "test-key";
        using var service = new FakeService(FakeService.Reply(401, $$"""
            {"errorCode":"AuthInvalidApiKey","traceId":"{{trace}}","message":"secret claim text {{key}}"}
            """));
        var error = await Assert.ThrowsAsync<AutoException>(() => service.Client.SearchAsync(key, "secret claim text"));
        Assert.Contains("Code: AuthInvalidApiKey", error.Message);
        Assert.Contains(trace, error.Message);
        Assert.DoesNotContain("secret claim text", error.Message);
        Assert.DoesNotContain(key, error.Message);
        Assert.Single(service.Calls);
    }

    [Theory]
    [InlineData("status", "HTTP 503")]
    [InlineData("timeout", "timed out")]
    [InlineData("network", "Could not reach Web IQ")]
    public async Task TransientFailuresStopAfterThreeAttempts(string kind, string message)
    {
        object Failure() => kind switch
        {
            "timeout" => new TaskCanceledException("private details"),
            "network" => new HttpRequestException("private details"),
            _ => FakeService.Reply(503)
        };
        using var service = new FakeService(Failure(), Failure(), Failure());
        var error = await Assert.ThrowsAsync<AutoException>(() => service.Client.SearchAsync("k", "claim"));
        Assert.Contains(message, error.Message);
        Assert.Contains("3 attempt", error.Message);
        Assert.DoesNotContain("private details", error.Message);
        Assert.Equal(3, service.Calls.Count);
        Assert.Equal(2, service.Delays.Count);
    }

}

internal sealed class FakeService : HttpMessageHandler
{
    private readonly Queue<object> replies;
    private readonly HttpClient http;

    public FakeService(params object[] replies)
    {
        this.replies = new(replies);
        http = new(this, disposeHandler: false);
        Client = new(http, (delay, _) =>
        {
            Delays.Add(delay);
            return Task.CompletedTask;
        }, new FixedClock());
    }

    public AutoClient Client { get; }
    public List<TimeSpan> Delays { get; } = [];
    public List<Request> Calls { get; } = [];

    public static HttpResponseMessage Reply(int status, string body = "", string? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (retryAfter is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var content = request.Content ?? throw new InvalidOperationException("Request has no body.");
        var body = JsonSerializer.Deserialize<JsonElement>(await content.ReadAsStringAsync(cancellationToken));
        Calls.Add(new(request.Method, request.RequestUri?.AbsoluteUri, request.Headers.GetValues("x-apikey").Single(),
            request.Headers.Accept.ToString(), content.Headers.ContentType?.ToString(), body));
        var reply = replies.Dequeue();
        return reply is Exception ex ? throw ex : (HttpResponseMessage)reply;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            http.Dispose();
            foreach (var reply in replies.OfType<HttpResponseMessage>())
                reply.Dispose();
        }
        base.Dispose(disposing);
    }

    internal sealed record Request(HttpMethod Method, string? Url, string Key, string Accept, string? ContentType, JsonElement Body);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => EvidenceTests.Now;
    }
}
