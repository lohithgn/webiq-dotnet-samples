// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using static WebIqVendorQuestionnaire.Questionnaire;

namespace WebIqVendorQuestionnaire.Tests;

public sealed class QuestionnaireTests
{
    private static readonly Page Residency = new("https://example.com/residency", "Data residency",
        "Contoso stores customer data in the region you choose. ... Backups stay in the same geography.", null, null);
    private static readonly Page Encryption = new("https://example.com/encryption", "Encryption",
        "Customer data is encrypted at rest with AES-256 and in transit with TLS 1.2 or later.", null, null);
    private static readonly Page Careers = new("https://example.com/careers", "Careers",
        "Join our team. We value customer data and curiosity.", null, null);

    [Fact]
    public void KeywordsRemoveCommonQuestionnaireWordsAndStemTheRest()
    {
        Assert.Equal(["stor"], Keywords("Where is customer data stored?"));
        Assert.Contains("encrypt", Keywords("Is data encrypted?"));
        Assert.Contains("encrypt", Keywords("encryption keys"));
    }

    [Fact]
    public void RankingFavorsDistinctiveWordsAndRejectsIrrelevantPages()
    {
        Assert.Equal(Encryption, Assert.Single(RankSources("Is customer data encrypted in transit?",
            [Residency, Encryption, Careers])).Page);
        Assert.Empty(RankSources("Which certifications do you hold?", [Residency, Encryption]));
        var shared = Careers with { Content = "All records are encrypted." };
        var distinctive = Encryption with { Content = "Records are encrypted with rotated keys." };
        Assert.Equal(distinctive, Assert.Single(RankSources("Are records encrypted with rotated keys?",
            [shared, distinctive])).Page);
    }

    [Theory]
    [InlineData("Is customer information encrypted?", "Customer information is encrypted.", "All records are encrypted.")]
    [InlineData("Is customer data encrypted at rest?", "Customer information is encrypted at rest.", "All records are encrypted at rest.")]
    public void SharedTermsStillCountAndTiesKeepInputOrder(string question, string first, string second)
    {
        Page[] pages = [Residency with { Content = first }, Encryption with { Content = second }, Careers with { Content = first }];
        Assert.Equal(pages[..2], RankSources(question, pages).Select(source => source.Page));
    }

    [Fact]
    public void BestQuoteSkipsTheTitleAndStaysInsideTheMostRelevantSegment()
    {
        var page = Residency with
        {
            Title = "Data deletion overview",
            Content = "Data deletion overview Some navigation. ... To request deletion, open a support request."
        };
        Assert.Equal(("To request deletion, open a support request.", true, false),
            BestQuote("How can a customer request deletion?", page, 200));
        var quote = BestQuote("Where are backups kept in the same geography?", Residency, 42);
        Assert.StartsWith("Backups stay in the same geography", quote.Text);
        Assert.True(quote.CutBefore);
        Assert.True(quote.Text.Length <= 42);
        Assert.Equal(("", false, false), BestQuote("q", page, 0));
    }

    [Theory]
    [InlineData(200, "Connections are TLS-encrypted and protected in-transit.", false)]
    [InlineData(32, "Connections are TLS-encrypted", true)]
    public void BestQuoteScoresHyphenatedKeywordsWithoutClippingTheWords(int limit, string expected, bool cutAfter)
    {
        const string question = "Is customer data encrypted in transit?";
        var page = Encryption with
        {
            Content = "Welcome to our trust center. ... Connections are TLS-encrypted and protected in-transit."
        };

        Assert.Equal(page, Assert.Single(RankSources(question, [page])).Page);
        Assert.Equal((expected, true, cutAfter), BestQuote(question, page, limit));
    }

    [Fact]
    public void QuoteLimitCountsUnicodeCharactersAndKeepsWholeWords()
    {
        const string content = "Storage \U0001F510 region.";
        Assert.Equal((content, false, false), BestQuote("storage region", Residency with { Content = content }, 17));
    }

    [Fact]
    public void ResultsCountNonemptyPassagesAndDeduplicatePageProblems()
    {
        var problem = new PageProblem(Careers.Url, "blocked");
        var results = BuildResults(["Is data encrypted at rest?", "Where is data stored?"],
            [[Encryption, Residency, problem, Careers with { Content = " " }], [Encryption, Residency, problem]]);

        Assert.Equal(4, results.Passages);
        Assert.Equal(2 * (Encryption.Content.Length + Residency.Content.Length), results.Characters);
        Assert.Equal(problem, Assert.Single(results.Problems));
        Assert.Equal(Encryption, Assert.Single(results.Answers[0].Sources).Page);
        Assert.Equal(Residency, Assert.Single(results.Answers[1].Sources).Page);
        Assert.Equal(new[] { Encryption, Residency }, results.Answers[0].Pages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyUnindexedPairsGetSequentialLiveCrawls(bool liveCrawl)
    {
        ConcurrentQueue<BrowseRequest> calls = new();
        var activeCrawls = 0;
        using var http = new HttpClient(new FakeHttp(async (request, token) =>
        {
            var body = await FakeHttp.ReadPayloadAsync(request, token);
            calls.Enqueue(body);
            if (body.LiveCrawl == "fallback")
            {
                Assert.Equal(1, Interlocked.Increment(ref activeCrawls));
                try
                {
                    await Task.Yield();
                    return FakeHttp.Page(body.Query);
                }
                finally
                {
                    Interlocked.Decrement(ref activeCrawls);
                }
            }
            return body.Url == Encryption.Url ? FakeHttp.Reply(404) : FakeHttp.Page(body.Query);
        }));
        var client = new BrowseClient("k", http, TimeSpan.Zero);
        var vendor = new Vendor("Contoso", [new("", Residency.Url), new("", Encryption.Url)]);
        var rows = await CollectAsync(client, vendor, ["First question?", "Second question?"], liveCrawl);

        Assert.Equal(2, rows.Length);
        Assert.Equal(4, calls.Count(call => call.LiveCrawl == "none"));
        Assert.All(rows, row => Assert.Equal(Residency.Url, Assert.IsType<Page>(row[0]).Url));
        if (liveCrawl)
        {
            Assert.Equal(["First question?", "Second question?"],
                calls.Where(call => call.LiveCrawl == "fallback" && call.Url == Encryption.Url).Select(call => call.Query));
            Assert.Equal(6, calls.Count);
            Assert.All(rows, row => Assert.Equal(Encryption.Url, Assert.IsType<Page>(row[1]).Url));
        }
        else
        {
            Assert.Equal(4, calls.Count);
            Assert.All(rows, row => Assert.True(Assert.IsType<PageProblem>(row[1]).NotIndexed));
        }
    }

    [Fact]
    public async Task IndexedRequestsUseFourWorkersAndKeepQuestionPageOrder()
    {
        var started = 0;
        TaskCompletionSource allWorkersStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new FakeHttp(async (request, token) =>
        {
            var body = await FakeHttp.ReadPayloadAsync(request, token);
            if (Interlocked.Increment(ref started) == 4)
                allWorkersStarted.SetResult();
            await allWorkersStarted.Task.WaitAsync(token);
            return FakeHttp.Page(body.Query, body.Url);
        }));
        var vendor = new Vendor("Contoso", [new("", Residency.Url), new("", Encryption.Url)]);
        var questions = new[] { "First question?", "Second question?", "Third question?" };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var rows = await CollectAsync(new BrowseClient("k", http, TimeSpan.Zero), vendor, questions,
            cancellationToken: timeout.Token);

        Assert.Equal(6, started);
        Assert.Equal(questions, rows.Select(row => Assert.IsType<Page>(row[0]).Content));
        Assert.All(rows, row => Assert.Equal(new[] { Residency.Url, Encryption.Url }, row.Select(page => page.Url)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FatalRepliesStopQueuedRequestsEvenBehindASlowerRequest(bool slowFirst)
    {
        var calls = 0;
        TaskCompletionSource retryWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource retryStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        async Task WaitForRetry(TimeSpan _, CancellationToken token)
        {
            retryWaiting.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                retryStopped.TrySetResult();
            }
        }

        using var http = new HttpClient(new FakeHttp(async (request, token) =>
        {
            Interlocked.Increment(ref calls);
            var body = await FakeHttp.ReadPayloadAsync(request, token);
            if (!slowFirst)
                return FakeHttp.Reply(401);
            if (body.Url == "https://example.com/0")
            {
                await retryStopped.Task.WaitAsync(token);
                return FakeHttp.Page();
            }
            if (body.Url == "https://example.com/1")
            {
                await retryWaiting.Task.WaitAsync(token);
                return FakeHttp.Reply(401);
            }
            return FakeHttp.Reply(503);
        }));
        var vendor = new Vendor("Contoso", Enumerable.Range(0, 10)
            .Select(i => new VendorPage("", $"https://example.com/{i}")).ToArray());
        var questions = Enumerable.Range(0, 10).Select(i => $"Question {i}?").ToArray();

        var error = await Assert.ThrowsAsync<BrowseException>(() =>
            CollectAsync(new BrowseClient("k", http, TimeSpan.Zero, delay: WaitForRetry), vendor, questions,
                cancellationToken: timeout.Token));

        Assert.Contains("HTTP 401", error.Message);
        Assert.InRange(calls, 1, 4);
    }
}
