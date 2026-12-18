// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using static WebIqVendorQuestionnaire.Tests.FakeHttp;

namespace WebIqVendorQuestionnaire.Tests;

public sealed class BrowseClientTests
{
    private const string Url = "https://example.com/trust";

    [Fact]
    public async Task SendsTheExactBrowseRequestAndReadsPageMetadata()
    {
        using var script = new Script([() => Reply(200, new
        {
            url = "https://example.com/ignored-response-url",
            title = "Trust",
            content = "Synthetic passage.",
            lastUpdatedAt = "2026-11-01T00:00:00Z",
            crawledAt = "2026-11-02T00:00:00Z"
        })], key: " test-key ");

        var page = await script.Client.BrowseAsync(Url, "  Where is data stored? ");

        Assert.Equal(new Page(Url, "Trust", "Synthetic passage.", "2026-11-01T00:00:00Z", "2026-11-02T00:00:00Z"), page);
        var request = Assert.Single(script.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.microsoft.ai/v3/browse", request.Url);
        Assert.Equal("test-key", request.Key);
        Assert.Equal("application/json", request.Accept);
        Assert.Equal("application/json", request.ContentType);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(5, body.RootElement.EnumerateObject().Count());
        Assert.Equal(Url, body.RootElement.GetProperty("url").GetString());
        Assert.Equal("Where is data stored?", body.RootElement.GetProperty("query").GetString());
        Assert.Equal("passage", body.RootElement.GetProperty("contentFormat").GetString());
        Assert.Equal(3000, body.RootElement.GetProperty("maxLength").GetInt32());
        Assert.Equal("none", body.RootElement.GetProperty("liveCrawl").GetString());
    }

    [Theory]
    [InlineData("http://example.com", 1)]
    [InlineData(Url, 0)]
    [InlineData(Url, 1001)]
    public void InvalidRequestsFailBeforeSending(string url, int queryLength)
    {
        Assert.Throws<ArgumentException>(() => BrowseClient.BuildRequest(url, new string('x', queryLength)));
        Assert.Throws<ArgumentException>(() => BrowseClient.BuildRequest(Url, "   "));
    }

    [Fact]
    public void KeysWithInternalWhitespaceAreRejected()
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() => new BrowseClient("bad key", http));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingPagesOnlySuggestLiveCrawlWhenNotAlreadyRequested(bool liveCrawl)
    {
        using var script = new Script([() => Reply(404, new { errorCode = "DocNotFound" })]);
        var problem = Assert.IsType<PageProblem>(await script.Client.BrowseAsync(Url, "q", liveCrawl));
        Assert.True(problem.NotIndexed);
        Assert.Equal(!liveCrawl, problem.Reason.Contains("--live-crawl", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(Assert.Single(script.Requests).Body);
        Assert.Equal(liveCrawl ? "fallback" : "none", body.RootElement.GetProperty("liveCrawl").GetString());
    }

    [Theory]
    [InlineData(403, "BrowseApiIsUrlExcluded", "policy")]
    [InlineData(403, "URLFilteredOutEncumbrance", "policy")]
    [InlineData(403, "URLFilteredOutSource403Forbidden", "policy")]
    [InlineData(403, "BrowseApiIsFilteredOut", "policy")]
    [InlineData(403, "URLFilteredOutSpamAdult", "policy")]
    [InlineData(400, "InvalidUrl", "support")]
    [InlineData(400, "NotSupported", "support")]
    [InlineData(520, null, "crawled")]
    [InlineData(523, null, "crawled")]
    [InlineData(524, null, "crawled")]
    public async Task PageSpecificErrorsAreReportedWithoutRetry(int status, string? code, string reason)
    {
        using var script = new Script([() => Reply(status, new { errorCode = code, retryAfter = "300s" })]);
        var problem = Assert.IsType<PageProblem>(await script.Client.BrowseAsync(Url, "q"));
        Assert.Contains(reason, problem.Reason);
        Assert.Single(script.Requests);
        Assert.Empty(script.Delays);
    }

    [Fact]
    public async Task PendingCrawlPollsWithSameQueryAtReturnedUrlButKeepsOriginalCitation()
    {
        const string retryUrl = "https://example.com/canonical";
        using var script = new Script([
            () => Reply(202, new { url = retryUrl, retryAfter = Script.Now.AddSeconds(5).ToString("O") }),
            () => Page()
        ]);
        var page = Assert.IsType<Page>(await script.Client.BrowseAsync(Url, "q", liveCrawl: true));
        Assert.Equal(Url, page.Url);
        Assert.Equal(TimeSpan.FromSeconds(5), Assert.Single(script.Delays));
        Assert.Equal(2, script.Requests.Count);
        using var body = JsonDocument.Parse(script.Requests[1].Body);
        Assert.Equal(retryUrl, body.RootElement.GetProperty("url").GetString());
        Assert.Equal("q", body.RootElement.GetProperty("query").GetString());
        Assert.Equal("fallback", body.RootElement.GetProperty("liveCrawl").GetString());
    }

    [Theory]
    [InlineData("1s", 4)]
    [InlineData("600s", 1)]
    [InlineData("invalid", 1)]
    public async Task PendingCrawlIsReportedWhenPollingWouldExceedItsBounds(string guidance, int expectedRequests)
    {
        using var script = new Script(Enumerable.Repeat<Func<HttpResponseMessage>>(
            () => Reply(202, new { retryAfter = guidance }), expectedRequests).ToArray());
        var problem = Assert.IsType<PageProblem>(await script.Client.BrowseAsync(Url, "q", liveCrawl: true));
        Assert.Contains("didn't finish", problem.Reason);
        Assert.Equal(expectedRequests, script.Requests.Count);
        Assert.Equal(expectedRequests - 1, script.Delays.Count);
    }

    [Theory]
    [InlineData(429, "TooManyOnDemandCrawls")]
    [InlineData(429, "BrowseApiTooManyOnDemandCrawls")]
    [InlineData(430, null)]
    public async Task LiveCrawlThrottlingIsRetriedThenReportedForThePage(int status, string? code)
    {
        using var script = new Script(Enumerable.Repeat<Func<HttpResponseMessage>>(
            () => Reply(status, new { errorCode = code, retryAfter = "2s" }), 3).ToArray());
        var problem = Assert.IsType<PageProblem>(await script.Client.BrowseAsync(Url, "q", liveCrawl: true));
        Assert.Contains("Too many live crawl requests", problem.Reason);
        Assert.Equal(3, script.Requests.Count);
        Assert.All(script.Delays, delay => Assert.Equal(TimeSpan.FromSeconds(2), delay));
    }

    [Theory]
    [InlineData(202, null, "60", "2s", 60)]
    [InlineData(202, null, "2", "30s", 30)]
    [InlineData(202, null, "61", "2s", null)]
    [InlineData(202, null, "tomorrow", "2s", null)]
    [InlineData(429, "TooManyOnDemandCrawls", "60", "2s", 60)]
    [InlineData(429, "BrowseApiTooManyOnDemandCrawls", "tomorrow", "2s", null)]
    [InlineData(430, null, "20", null, 20)]
    [InlineData(430, null, "2", "61s", null)]
    [InlineData(430, null, "2", "tomorrow", null)]
    public async Task LiveCrawlUsesBothRetryGuidanceValuesOrReportsThePage(
        int status, string? code, string header, string? body, int? expectedSeconds)
    {
        using var script = new Script([
            () => WithRetryHeader(Reply(status, new { errorCode = code, retryAfter = body }), header),
            () => Page()
        ]);
        var outcome = await script.Client.BrowseAsync(Url, "q", liveCrawl: true);

        if (expectedSeconds is { } seconds)
        {
            Assert.IsType<Page>(outcome);
            Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.Single(script.Delays));
            Assert.Equal(2, script.Requests.Count);
        }
        else
        {
            var problem = Assert.IsType<PageProblem>(outcome);
            Assert.Contains(status == 202 ? "didn't finish" : "Too many live crawl requests", problem.Reason);
            Assert.Empty(script.Delays);
            Assert.Single(script.Requests);
        }
    }

    [Theory]
    [InlineData("45", "30s", 45)]
    [InlineData("5", "30s", 30)]
    [InlineData("Fri, 06 Nov 2026 12:00:10 GMT", null, 10)]
    [InlineData(null, "2026-11-06T12:00:20Z", 20)]
    [InlineData("60", "1s", 60)]
    public async Task ThrottlingRespectsTheLongerRetryGuidance(string? header, string? body, int expectedSeconds)
    {
        using var script = new Script([() => WithRetryHeader(Reply(429, new
            { errorCode = "AuthUserThrottled", retryAfter = body }), header), () => Page()]);

        Assert.IsType<Page>(await script.Client.BrowseAsync(Url, "q"));
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), Assert.Single(script.Delays));
        Assert.Equal(2, script.Requests.Count);
    }

    [Theory]
    [InlineData("61", null, "more than 60 seconds")]
    [InlineData("tomorrow", "1s", "guidance was invalid")]
    [InlineData("1", "2026-11-06T12:00:01", "guidance was invalid")]
    public async Task InvalidOrExcessiveGuidanceNeverRetriesEarly(string header, string? body, string message)
    {
        using var script = new Script([() => WithRetryHeader(Reply(429, new { retryAfter = body }), header)]);
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Contains(message, error.Message);
        Assert.Single(script.Requests);
        Assert.Empty(script.Delays);
    }

    [Theory]
    [InlineData(429, "AuthUserDailyUsageExceeded", "00:00 UTC")]
    [InlineData(403, "AuthUnauthorizedService", "enabled for Browse")]
    [InlineData(302, null, "Redirects are not followed")]
    public async Task FatalErrorsAreNotRetried(int status, string? code, string message)
    {
        using var script = new Script([() =>
        {
            var response = Reply(status, new { errorCode = code });
            response.Headers.Location = new Uri("https://elsewhere.example/");
            return response;
        }]);
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Contains(message, error.Message);
        Assert.Single(script.Requests);
    }

    [Theory]
    [InlineData("test-key", "0123456789abcdef0123456789abcdef", true, true)]
    [InlineData("0123456789abcdef", "0123456789abcdef0123456789abcdef", true, false)]
    [InlineData("AuthInvalidApiKey", "<invalid trace>", false, false)]
    public async Task AuthErrorsReportOnlySafeDiagnosticFields(string key, string traceId, bool showCode, bool showTrace)
    {
        using var script = new Script([() => Reply(401, new
        {
            errorCode = "AuthInvalidApiKey", traceId, userMessage = "request or response details"
        })], key: key);
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Equal(showCode, error.Message.Contains("Code: AuthInvalidApiKey", StringComparison.Ordinal));
        Assert.Equal(showTrace, error.Message.Contains("Trace ID:", StringComparison.Ordinal));
        Assert.DoesNotContain("request or response details", error.Message);
        Assert.DoesNotContain(key, error.Message);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task TransientStatusesStopAfterThreeAttempts(int status)
    {
        using var script = new Script(Enumerable.Repeat<Func<HttpResponseMessage>>(
            () => Reply(status, new { errorCode = new[] { "not a string" } }), 3).ToArray());
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Contains("3 attempt", error.Message);
        Assert.Equal(3, script.Requests.Count);
        Assert.InRange(script.Delays[0].TotalSeconds, 0.5, 1);
        Assert.InRange(script.Delays[1].TotalSeconds, 1, 2);
    }

    [Theory]
    [InlineData(true, "timed out")]
    [InlineData(false, "Check network, TLS, and proxy settings")]
    public async Task TransportErrorsAreRetriedAndSanitized(bool timeout, string message)
    {
        using var script = new Script(Enumerable.Repeat<Func<HttpResponseMessage>>(
            () => { throw timeout ? new TaskCanceledException("secret request") : new HttpRequestException("secret request"); },
            3).ToArray());
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("secret request", error.Message);
        Assert.Equal(3, script.Requests.Count);
    }

    [Theory]
    [InlineData("not json", "invalid JSON")]
    [InlineData("[]", "unexpected response object")]
    [InlineData("""{"content": []}""", "unexpected response object")]
    public async Task SuccessfulResponsesStillRequireValidPassages(string body, string message)
    {
        using var script = new Script([() => Raw(200, body)]);
        var error = await Assert.ThrowsAsync<BrowseException>(() => script.Client.BrowseAsync(Url, "q"));
        Assert.Contains(message, error.Message);
        Assert.Single(script.Requests);
    }

    [Fact]
    public async Task StoppedRequestSendsNothing()
    {
        using var script = new Script([]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => script.Client.BrowseAsync(Url, "q", cancellationToken: new CancellationToken(canceled: true)));
        Assert.Empty(script.Requests);
    }

    [Fact]
    public async Task RequestsAreSpaced()
    {
        var spacing = TimeSpan.FromSeconds(10);
        using var script = new Script([() => Page(), () => Page()], spacing);
        await script.Client.BrowseAsync(Url, "q");
        await script.Client.BrowseAsync(Url, "q");
        Assert.InRange(Assert.Single(script.Delays), TimeSpan.FromTicks(1), spacing);
    }

    private static HttpResponseMessage WithRetryHeader(HttpResponseMessage response, string? value)
    {
        if (value is not null)
            Assert.True(response.Headers.TryAddWithoutValidation("Retry-After", value));
        return response;
    }
}
