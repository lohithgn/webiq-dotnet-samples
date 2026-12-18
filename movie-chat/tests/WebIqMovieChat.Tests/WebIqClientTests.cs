using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace WebIqMovieChat.Tests;

public sealed class WebIqClientTests
{
    [Fact]
    public async Task SendsBearerAndSelectedModesAndKeepsEvidenceWithItsOwnCitation()
    {
        var credentials = 0;
        using var http = new HttpClient(new Handler(async (request, ct) =>
        {
            Assert.Equal("https://api.microsoft.ai/v3/auto", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.StartsWith("token-", request.Headers.Authorization?.Parameter);
            Assert.False(request.Headers.Contains("api-key"));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var query = body.RootElement.GetProperty("query").GetString();
            Assert.Equal(query == "first" ? "advanced" : "lite", body.RootElement.GetProperty("mode").GetString());
            Assert.Equal(18000, body.RootElement.GetProperty("maxResponseLength").GetInt32());
            return Response(HttpStatusCode.OK, $$$"""
                {"traceId":"trace-{{{query}}}","results":[
                    {"evidence":{"type":"text/news","content":"{{{query}}} synthetic facts"},"citations":[{"title":"News","url":"https://example.com/{{{query}}}","contentSource":"News"}]},
                    {"evidence":{"type":"media/image","content":{"url":"https://images.example.com/poster.jpg","isAdult":true}},"citations":[{"title":"Omitted","url":"https://example.com/hidden"}]},
                    {"evidence":{"type":"media/video","content":{"embeddingUrl":"https://www.youtube.com/embed/abcdefghijk","allowHttpsEmbedding":false}},"citations":[{"title":"Trailer","url":"https://example.com/{{{query}}}-trailer"}]},
                    {"evidence":{"type":"text","content":"not safe to link"},"citations":[{"title":"Bad","url":"javascript:alert(1)"}]}
                ]}
                """);
        }));
        using var client = Client(http, _ => ValueTask.FromResult($"token-{Interlocked.Increment(ref credentials)}"));
        var result = await client.SearchAsync([Query("first", "advanced"), Query("second")], 2, CancellationToken.None);
        Assert.Equal(2, credentials);
        Assert.Equal(4, result.Sources.Count);
        Assert.Equal(new[] { "first", "second", "first", "second" }, result.Sources.Select(source => source.Query));
        Assert.Equal("News", result.Sources[0].ContentSource);
        Assert.Null(result.Sources[2].Media?.EmbeddingUrl);
        Assert.All(result.Calls, call => Assert.Equal("trace-" + call.Plan.Query, call.TraceId));
    }

    [Fact]
    public async Task DailyQuotaDoesNotRetryAndInvalidResponseIsNotEmptyEvidence()
    {
        int calls = 0;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(++calls == 1
            ? Response(HttpStatusCode.TooManyRequests, """{"errorCode":"AuthUserDailyUsageExceeded","retryAfter":"86400s","details":"private"}""")
            : Response(HttpStatusCode.OK, """{"wrongResults":[]}"""))));
        using var client = Client(http);
        var error = await Assert.ThrowsAsync<WebIqDailyQuotaException>(() => client.SearchAsync([Query("first")], 3, CancellationToken.None));
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(1, calls);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.SearchAsync([Query("second")], 3, CancellationToken.None));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LongRetryHintFailsPromptlyAndCooldownBlocksAnotherDispatch()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            var response = Response(HttpStatusCode.TooManyRequests, """{"traceId":"rate-trace","retryAfter":"2s"}""");
            response.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
            return Task.FromResult(response);
        }));
        using var client = Client(http);
        var failure = await Assert.ThrowsAsync<WebIqTransientException>(() => client.SearchAsync([Query("first")], 3, CancellationToken.None));
        var attempt = Assert.Single(failure.Calls);
        Assert.Equal(429, attempt.Status);
        Assert.Equal("rate-trace", attempt.TraceId);
        var blocked = await Assert.ThrowsAsync<WebIqTransientException>(() => client.SearchAsync([Query("second")], 1, CancellationToken.None));
        Assert.Empty(blocked.Calls);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ReservesBudgetForInitialAttemptsAndCancelsQueuedSiblingsOnFailure()
    {
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var http = new HttpClient(new Handler(async (_, ct) =>
        {
            var order = Interlocked.Increment(ref calls);
            if (order == 1)
            {
                await dispatched.Task.WaitAsync(ct);
                return Response(HttpStatusCode.TooManyRequests, """{"traceId":"first"}""");
            }
            dispatched.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Response(HttpStatusCode.OK, """{"results":[]}""");
        }));
        using var client = Client(http);
        using var testDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var failure = await Assert.ThrowsAsync<WebIqTransientException>(() =>
            client.SearchAsync([Query("first"), Query("second"), Query("queued")], 3, testDeadline.Token));
        Assert.Equal(2, calls);
        Assert.Equal(2, failure.Calls.Count);
        Assert.All(failure.Calls, call => Assert.Equal(1, call.Attempt));
        Assert.Contains(failure.Calls, call => call.Status is null);
    }

    [Fact]
    public async Task NetworkErrorsAreNotRetriedAndTokenErrorsFailBeforeDispatch()
    {
        using var http = new HttpClient(new Handler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("sensitive exception detail"))));
        using var client = Client(http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync([Query("first")], 3, CancellationToken.None));

        using var neverSend = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("Request was dispatched")));
        using var noToken = Client(neverSend, _ => ValueTask.FromException<string>(new UnauthorizedAccessException("sensitive credentials detail")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => noToken.SearchAsync([Query("first")], 3, CancellationToken.None));
    }

    [Theory]
    [InlineData("2s", 2)]
    [InlineData("2", 2)]
    [InlineData("2026-01-01T12:00:02Z", 2)]
    [InlineData("Thu, 01 Jan 2026 12:00:02 GMT", 2)]
    [InlineData("-2s", 0)]
    [InlineData("invalid", 0)]
    public void ReadsOnlyValidRetryHints(string value, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), WebIqClient.RetryDelay(value, new TestData.FakeTime().Now));

    [Fact]
    public void SameUrlMergesBoundedPassagesWithoutLosingFactsOrCoverage()
    {
        var facts = new string('a', 2950) + " original tail";
        var original = TestData.Source(facts);
        var followUp = TestData.Source("short new fact", "follow-up");
        var secondQuery = TestData.Source("another source", "follow-up", "another");
        var merged = EvidenceSet.Merge([original, TestData.Source("other same-query source", path: "other"),
            followUp, secondQuery], 2);
        Assert.Equal(new[] { original.Url, secondQuery.Url }, merged.Select(source => source.Url));
        Assert.Contains("short new fact", merged[0].Content);
        Assert.Equal(new[] { original.Query, followUp.Query }, merged[0].Queries());
        var full = EvidenceSet.Merge([TestData.Source(new string('f', 3000)), followUp], 1);
        Assert.Equal(3000, full[0].Content.Length);
        Assert.Equal(full[0].Content, Assert.Single(EvidenceSet.Merge([full[0], TestData.Source(new string('f', 3000))], 1)).Content);
    }

    [Fact]
    public void IdenticalPassagesShareTextButKeepEveryContributingQueryAcrossMerges()
    {
        var original = TestData.Source();
        var merged = Assert.Single(EvidenceSet.Merge([original, original with { Query = "second query" }], 1));
        var next = Assert.Single(EvidenceSet.Merge([merged, original with { Query = "third query" }], 1));

        Assert.Equal(original.Content, next.Content);
        Assert.NotNull(next.Passages);
        Assert.Single(next.Passages);
        Assert.Equal(new[] { original.Query, "second query", "third query" }, next.Queries());
    }

    [Fact]
    public void EvidenceLimitsKeepUnicodeValidAtNormalizationAndMergeBoundaries()
    {
        var emoji = char.ConvertFromUtf32(0x1F3AC);
        var text = new string('a', 2999) + emoji;
        var normalized = Normalize(text);
        Assert.Equal(text[..2999], normalized.Content);

        var left = normalized with { Content = new string('b', 1498) + emoji + "tail" };
        var right = normalized with { Query = "follow-up", Content = new string('c', 1700) };
        var merged = Assert.Single(EvidenceSet.Merge([left, right], 1));
        Assert.Equal(new string('b', 1498), merged.Content.Split('\n')[0]);
        Assert.False(MovieModel.HasExcessiveCopying("An unrelated answer.", [normalized, merged]));
        var exactFit = new string('d', 2998) + emoji;
        Assert.Equal(exactFit, Normalize(exactFit).Content);

        static Evidence Normalize(string content)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                evidence = new { type = "text", content },
                citations = new[] { new { title = "Film", url = "https://example.com/film" } }
            }));
            return Assert.Single(EvidenceSet.Normalize(json.RootElement, "initial"));
        }
    }

    private static PlannedQuery Query(string query, string mode = "lite") => new(query, "test", mode, 1);
    private static WebIqClient Client(HttpClient http, Func<CancellationToken, ValueTask<string>>? token = null) =>
        new(http, token ?? (_ => ValueTask.FromResult("mock-token")),
            new(new("https://api.microsoft.ai/v3"), 18000, 30), new(false), TimeProvider.System, NullLogger<WebIqClient>.Instance);
    private static HttpResponseMessage Response(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
