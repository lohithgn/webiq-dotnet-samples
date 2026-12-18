using System.Text.Json;

namespace WebIqMovieChat.Tests;

public sealed class PlannerAndModelTests
{
    [Fact]
    public void PlannerValidatesCapsAndDeduplicatesAcrossModes()
    {
        const string output = """
            {"mode":"initial","use_stored_preferences":true,"queries":[
                {"query":" top   films ","purpose":"original","auto_mode":"advanced"},
                {"query":"Top films","purpose":"duplicate"},
                {"query":"different","purpose":"not in budget"}
            ]}
            """;
        var initial = QueryPlanner.Parse(output, "initial", 1, 1);
        Assert.True(initial.UseStoredPreferences);
        Assert.Equal(new PlannedQuery("top   films", "original", "advanced", 1), Assert.Single(initial.Queries));
        var next = QueryPlanner.Parse(output.Replace("\"initial\"", "\"follow_up\""), "follow_up", 2, 1, false, initial.Queries);
        Assert.False(next.UseStoredPreferences);
        Assert.Equal("different", Assert.Single(next.Queries).Query);
        Assert.Throws<InvalidDataException>(() => QueryPlanner.Parse(output.Replace("true", "\"true\""), "initial", 1, 1));
        Assert.Throws<InvalidDataException>(() => QueryPlanner.Parse(output.Replace("advanced", "unknown"), "initial", 1, 1));
        Assert.Empty(QueryPlanner.Parse(TestData.Stop, "follow_up", 2, 1).Queries);
    }

    [Fact]
    public async Task FollowUpIncludesBoundedHistoryBudgetAndCompleteRetainedEvidenceButNoOptedOutPreferences()
    {
        var model = new TestData.FakeModel(TestData.Initial, TestData.Stop);
        var planner = new QueryPlanner(model, "guidance", new("iterative", 5, 5, 8), new TestData.FakeTime());
        var history = Enumerable.Range(1, 8).Select(i => new ConversationMessage("user", $"turn-{i} " + new string('a', 2500))).ToArray();
        var prefs = new Preferences { Location = "private-location" };
        var initial = await planner.PlanInitialAsync("request", prefs, 8, history, TestContextToken);
        var source = TestData.Source(new string('e', 2900) + "late evidence marker");
        await planner.PlanFollowUpAsync("request", prefs, initial.Queries, [source], 2, 2, history, false, TestContextToken);
        foreach (var request in model.Requests)
        {
            using var json = JsonDocument.Parse(request[1].Content);
            var conversation = json.RootElement.GetProperty("supplied_context").GetProperty("conversation_context");
            Assert.Equal(6, conversation.GetArrayLength());
            Assert.StartsWith("turn-3", conversation[0].GetProperty("content").GetString());
            Assert.All(conversation.EnumerateArray(), entry => Assert.Equal(2000, entry.GetProperty("content").GetString()?.Length));
        }
        var payload = model.Requests[1][1].Content;
        Assert.DoesNotContain("private-location", payload);
        Assert.Contains("late evidence marker", payload);
        Assert.Contains("\"max_queries_this_pass\":2", payload);
        Assert.Contains("\"auto_mode\":\"advanced\"", payload);
    }

    [Fact]
    public void CopyCheckAggregatesFragmentLinksAndAllowsOriginalSummaries()
    {
        const string first = "The original footage was assembled from several archived reels recovered after the production company transferred the camera negatives.";
        const string second = "The retrospective screening included a separate interview and featured an illustrated timeline explaining years of development work.";
        var sources = new[] { TestData.Source(first, path: "review#first"), TestData.Source(second, path: "review#second") };
        var copy = $"{first.ToUpperInvariant()} [1] -- {second}";
        Assert.True(MovieModel.HasExcessiveCopying(copy, sources));
        Assert.False(MovieModel.HasExcessiveCopying(copy, [sources[0], sources[1] with { Url = "https://other.example/review" }]));
        Assert.False(MovieModel.HasExcessiveCopying("Archivists helped reconstruct the film, and a special showing explored its origins.", sources));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyingTriggersOneRewriteAndSecondFailureWithholdsAnswer(bool rewriteSucceeds)
    {
        var content = string.Concat(Enumerable.Repeat("Here is a distinct synthetic source sentence to test copying. ", 8)).Trim();
        var copied = JsonSerializer.Serialize(new { message = content });
        var model = new TestData.FakeModel(copied, rewriteSucceeds ? TestData.Answer : copied);
        var movieModel = new MovieModel(model);
        var task = movieModel.RespondAsync("question", [], new() { Location = "Seattle" }, [TestData.Source(content)],
            false, false, true, TestContextToken);
        if (rewriteSucceeds)
        {
            var result = await task;
            Assert.Contains("Follow-up retrieval failed.", result.Message);
            Assert.DoesNotContain("Search limit reached", result.Message);
            Assert.Equal("Seattle", result.Preferences.Location);
            Assert.Equal(2, result.Durations.Count);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ExcessiveCopyingException>(() => task);
            Assert.DoesNotContain(content, error.Message);
        }
        Assert.Equal(2, model.Requests.Count);
    }

    private static CancellationToken TestContextToken => CancellationToken.None;
}
