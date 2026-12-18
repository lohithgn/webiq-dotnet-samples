namespace WebIqMovieChat.Tests;

internal static class TestData
{
    public const string ConfigJson = """
        {
          "webiq": {"base_url":"https://api.microsoft.ai/v3","max_response_length":18000,"max_sources":30},
          "azure_openai":{"endpoint":"https://movies.openai.azure.com/","deployment":"example","api_version":"2024-12-01-preview"},
          "query_planning":{"mode":"iterative","max_iterations":5,"max_queries_per_iteration":5},
          "server":{"port":3000,"session_ttl_minutes":120,"max_history_messages":12}
        }
        """;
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
