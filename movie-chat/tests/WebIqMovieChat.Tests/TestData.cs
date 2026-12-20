using Microsoft.Extensions.Configuration;

namespace WebIqMovieChat.Tests;

internal static class TestData
{
    public static Dictionary<string, string?> Settings() => new()
    {
        ["WebIq:BaseUrl"] = "https://api.microsoft.ai/v3",
        ["WebIq:MaxResponseLength"] = "18000",
        ["WebIq:MaxSources"] = "30",
        ["AzureOpenAI:Endpoint"] = "https://movies.openai.azure.com/",
        ["AzureOpenAI:Deployment"] = "example",
        ["AzureOpenAI:ApiVersion"] = "2024-12-01-preview",
        ["QueryPlanning:Mode"] = "iterative",
        ["QueryPlanning:MaxIterations"] = "5",
        ["QueryPlanning:MaxQueriesPerIteration"] = "5",
        ["Server:Port"] = "3000",
        ["Server:SessionTtlMinutes"] = "120",
        ["Server:MaxHistoryMessages"] = "12"
    };

    public static AppConfig Config(Action<Dictionary<string, string?>>? change = null)
    {
        var settings = Settings();
        change?.Invoke(settings);
        return AppConfig.From(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    public const string Initial = """
        {"mode":"initial","use_stored_preferences":false,"queries":[{"query":"award winners","purpose":"retrieve award results","auto_mode":"advanced"}]}
        """;
    public const string FollowUp = """
        {"mode":"follow_up","queries":[{"query":"winners' directors","purpose":"resolve missing directors"}]}
        """;
    public const string Stop = """{"mode":"stop"}""";
    public const string Answer = """{"message":"The films won awards [1].","preferences":{"genres":["drama"]}}""";

    public static Evidence Source(string text = "synthetic passage", string query = "award winners", string path = "movie") =>
        new(1, "Example Film", $"https://example.com/{path}", text, query, "Web");

    public sealed class FakeModel(params string[] replies) : IModelCompletion
    {
        private readonly Queue<string> queue = new(replies);
        public List<IReadOnlyList<ConversationMessage>> Requests { get; } = [];
        public Func<CancellationToken, Task>? BeforeComplete { get; set; }

        public async Task<string> CompleteAsync(IReadOnlyList<ConversationMessage> messages, int maxTokens, CancellationToken cancellationToken)
        {
            Requests.Add(messages.ToArray());
            if (BeforeComplete is not null)
                await BeforeComplete(cancellationToken);
            return queue.Dequeue();
        }
    }

    public sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
