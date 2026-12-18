using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace WebIqMovieChat.Tests;

public sealed class ChatAndPresentationTests
{
    [Fact]
    public async Task IterativeTurnCountsRetriesAndProjectsMetadataWithoutPassages()
    {
        var config = AppConfig.Parse(TestData.ConfigJson);
        var model = new TestData.FakeModel(TestData.Initial, TestData.FollowUp, TestData.Stop, TestData.Answer);
        var search = new FakeSearch((queries, remaining) =>
        {
            var query = Assert.Single(queries);
            return query.Iteration == 1
                ? new([TestData.Source("private evidence first")], [new(query, 5, "retry-trace", 1, 429), new(query, 15, "first-trace", 2, 200)])
                : new([TestData.Source("private evidence second", query.Query)], [new(query, 8, "second-trace", 1, 200)]);
        });
        using var sessions = new SessionStore(config.Server, TimeProvider.System);
        var result = await Service(config, sessions, search, model).ChatAsync(Guid.Empty, " question ", CancellationToken.None);
        Assert.Equal(new[] { 8, 6 }, search.Budgets);
        Assert.Equal(new[] { "retry-trace", "first-trace", "second-trace" }, result.Debug.WebIqCalls.Select(call => call.TraceId));
        Assert.Equal("Answer generation", result.Debug.ModelCalls[^1].Stage);
        Assert.Equal(new[] { "award winners", "winners' directors" }, Assert.Single(result.Debug.Evidence).Queries);
        Assert.Equal(Assert.Single(result.Debug.Evidence).Source.Id, Assert.Single(result.Sources).Id);
        Assert.DoesNotContain("private evidence", JsonSerializer.Serialize(result));
        Assert.Contains("private evidence second", model.Requests[^1][^1].Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTransientFollowUpCanReturnPartialEvidence(bool quota)
    {
        var config = AppConfig.Parse(TestData.ConfigJson);
        var model = new TestData.FakeModel(TestData.Initial, TestData.FollowUp, TestData.Answer);
        var search = new FakeSearch((queries, _) =>
        {
            var query = Assert.Single(queries);
            if (query.Iteration == 1)
                return new([TestData.Source()], [new(query, 5, "first-trace", 1, 200)]);
            throw quota ? new WebIqDailyQuotaException() : new WebIqTransientException("limited", [new(query, 5, "failed-trace", 1, 429)]);
        });
        using var sessions = new SessionStore(config.Server, TimeProvider.System);
        var response = Service(config, sessions, search, model).ChatAsync(Guid.Empty, "A question", CancellationToken.None);
        if (quota)
        {
            await Assert.ThrowsAsync<WebIqDailyQuotaException>(() => response);
            Assert.Equal(2, model.Requests.Count);
        }
        else
        {
            var turn = await response;
            Assert.True(turn.Debug.RetrievalIncomplete);
            Assert.Contains("Follow-up retrieval failed.", turn.Message);
            Assert.Equal("failed-trace", turn.Debug.WebIqCalls[^1].TraceId);
        }
    }

    [Fact]
    public async Task PreferenceOnlyTurnSkipsSearchAndResetDropsHistory()
    {
        const string noSearch = """{"mode":"initial","use_stored_preferences":false,"queries":[]}""";
        var config = AppConfig.Parse(TestData.ConfigJson);
        var model = new TestData.FakeModel(noSearch, TestData.Answer, noSearch, TestData.Answer, noSearch, TestData.Answer);
        var search = new FakeSearch((_, _) => throw new InvalidOperationException("Unexpected search"));
        using var sessions = new SessionStore(config.Server, TimeProvider.System);
        var service = Service(config, sessions, search, model);
        var first = await service.ChatAsync(Guid.Empty, "I like drama", CancellationToken.None);
        await service.ChatAsync(first.SessionId, "Just a follow-up", CancellationToken.None);
        Assert.Contains("I like drama", model.Requests[2][1].Content);
        service.DeleteSession(first.SessionId);
        var third = await service.ChatAsync(first.SessionId, "New turn", CancellationToken.None);
        Assert.NotEqual(first.SessionId, third.SessionId);
        Assert.DoesNotContain("I like drama", model.Requests[4][1].Content);
        Assert.Empty(search.Budgets);
    }

    [Fact]
    public async Task PendingTurnCannotRestoreDeletedSession()
    {
        const string noSearch = """{"mode":"initial","use_stored_preferences":false,"queries":[]}""";
        var config = AppConfig.Parse(TestData.ConfigJson);
        var model = new TestData.FakeModel(noSearch, TestData.Answer);
        var search = new FakeSearch((_, _) => throw new InvalidOperationException("Unexpected search"));
        using var sessions = new SessionStore(config.Server, TimeProvider.System);
        var session = sessions.GetOrCreate(Guid.Empty);
        var service = Service(config, sessions, search, model);
        model.BeforeComplete = _ =>
        {
            service.DeleteSession(session.Id);
            return Task.CompletedTask;
        };
        await service.ChatAsync(session.Id, "Preference-only turn", CancellationToken.None);
        Assert.Empty(sessions.Snapshot(session).History);
        Assert.NotEqual(session.Id, sessions.GetOrCreate(session.Id).Id);
    }

    [Fact]
    public async Task ConcurrentTurnsReadThePreviousCommittedHistoryAndPreferences()
    {
        const string noSearch = """{"mode":"initial","use_stored_preferences":false,"queries":[]}""";
        const string secondAnswer = """{"message":"Second answer","preferences":{"actors":["Example Actor"]}}""";
        var config = AppConfig.Parse(TestData.ConfigJson);
        var model = new TestData.FakeModel(noSearch, TestData.Answer, noSearch, secondAnswer);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeComplete = ct => model.Requests.Count == 2 ? releaseFirst.Task.WaitAsync(ct) : Task.CompletedTask;
        using var sessions = new SessionStore(config.Server, TimeProvider.System);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var session = sessions.GetOrCreate(Guid.Empty);
        var service = Service(config, sessions,
            new FakeSearch((_, _) => throw new InvalidOperationException("Unexpected search")), model);

        var first = service.ChatAsync(session.Id, "Initial prompt", deadline.Token);
        var second = service.ChatAsync(session.Id, "Second prompt", deadline.Token);
        try
        {
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Equal(2, model.Requests.Count);
        }
        finally
        {
            releaseFirst.SetResult();
        }
        await Task.WhenAll(first, second);

        Assert.Contains("Initial prompt", model.Requests[2][1].Content);
        Assert.Contains("drama", model.Requests[2][1].Content);
        var state = sessions.Snapshot(session);
        Assert.Equal(new[] { "Initial prompt", "The films won awards [1].", "Second prompt", "Second answer" },
            state.History.Select(message => message.Content));
        Assert.Equal("drama", Assert.Single(state.Preferences.Genres));
        Assert.Equal("Example Actor", Assert.Single(state.Preferences.Actors));
    }

    [Fact]
    public void CitationRenderingGroupsKnownSourcesIgnoresUnsafeMarkupAndUsesEvidenceUrls()
    {
        const string markdown = """
            **Grounded** [1] [2, 99]
            Still here. `[1]`

            [1](https://bad.example/) ![tracking image](https://bad.example/image)
            <script>alert('unsafe')</script> [unsafe link](javascript:alert%281%29)
            <javascript:alert(1)> <https://example.com/autolink>
            """;
        var html = Citations.Render(markdown, [TestData.Source().Metadata() with { Title = "Film \"with quotes\" <title>" },
            TestData.Source(path: "second").Metadata() with { Id = 2 }]);
        Assert.Contains("<strong>Grounded</strong>", html);
        Assert.Contains("<span class=\"citation-count\">+1</span>", html);
        Assert.Contains("href=\"https://example.com/second\"", html);
        Assert.Contains("<code>[1]</code>", html);
        Assert.Contains("[99]", html);
        Assert.Contains("<br", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("href=\"javascript:", html);
        Assert.DoesNotContain("bad.example", html);
        Assert.Contains("href=\"https://example.com/autolink\"", html);
        Assert.Contains("aria-label=\"View sources: Film &quot;with quotes&quot; &lt;title&gt;; Example Film\"", html);
    }

    [Theory]
    [InlineData("https://www.youtube.com/embed/abcdefghijk", true)]
    [InlineData("https://player.vimeo.com/video/1234", true)]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk", false)]
    [InlineData("https://www.youtube.com.evil.example/embed/abcdefghijk", false)]
    [InlineData("https://evil.example@www.youtube.com/embed/abcdefghijk", false)]
    [InlineData("https://player.vimeo.com:456/video/1234", false)]
    public void OnlyApprovedPlayerUrlsEmbed(string value, bool expected) =>
        Assert.Equal(expected, SafeUrls.Player(value) is not null);

    private static MovieChatService Service(AppConfig config, SessionStore sessions, FakeSearch search, IModelCompletion model) =>
        new(sessions, search, new QueryPlanner(model, "guidance", config.Planning, TimeProvider.System), new MovieModel(model),
            config, new(false), NullLogger<MovieChatService>.Instance);

    private sealed class FakeSearch(Func<IReadOnlyList<PlannedQuery>, int, SearchResult> search) : IWebIqSearch
    {
        public List<int> Budgets { get; } = [];
        public Task<SearchResult> SearchAsync(IReadOnlyList<PlannedQuery> queries, int callBudget, CancellationToken cancellationToken)
        {
            Budgets.Add(callBudget);
            return Task.FromResult(search(queries, callBudget));
        }
    }
}
