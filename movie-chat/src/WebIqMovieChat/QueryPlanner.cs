using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebIqMovieChat;

public sealed partial class QueryPlanner(IModelCompletion model, string guidance, PlanningSettings settings, TimeProvider time)
{
    public Task<QueryPlan> PlanInitialAsync(string message, Preferences preferences, int remaining,
        IReadOnlyList<ConversationMessage> history, CancellationToken cancellationToken) =>
        CompleteAsync(new
        {
            task = "Create the initial Web IQ query plan.",
            current_date = time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            search_budget = Budget(remaining),
            user_request = message,
            supplied_context = Context(preferences, history)
        }, "initial", 1, remaining, false, [], cancellationToken);

    public Task<QueryPlan> PlanFollowUpAsync(string message, Preferences preferences, IReadOnlyList<PlannedQuery> previous,
        IReadOnlyList<Evidence> evidence, int iteration, int remaining, IReadOnlyList<ConversationMessage> history,
        bool useStoredPreferences, CancellationToken cancellationToken) =>
        CompleteAsync(new
        {
            task = "Assess the accumulated evidence at the requested precision. Stop when it supports the answer with appropriate dates and caveats. Only plan targeted retrieval for genuine gaps; group related missing items.",
            original_user_request = message,
            use_stored_preferences = useStoredPreferences,
            search_budget = Budget(remaining),
            supplied_context = Context(useStoredPreferences ? preferences : new(), history),
            previous_queries = previous.Select(query => new { query.Query, query.Purpose, auto_mode = query.AutoMode }),
            accumulated_evidence = evidence.Select(source => new
            {
                source.Title, source.Url, updated_at = source.UpdatedAt, source.Query, queries = source.Queries(), source.Content
            })
        }, "follow_up", iteration, remaining, useStoredPreferences, previous, cancellationToken);

    private object Budget(int remaining) => new
    {
        remaining_calls = remaining, max_queries_this_pass = Math.Min(remaining, settings.MaxQueriesPerIteration)
    };

    private static object Context(Preferences preferences, IReadOnlyList<ConversationMessage> history) => new
    {
        movie_preferences = preferences,
        conversation_context = history.TakeLast(6).Select(message => message with { Content = message.Content.Limit(2000) })
    };

    private async Task<QueryPlan> CompleteAsync(object payload, string mode, int iteration, int remaining,
        bool useStoredPreferences, IReadOnlyList<PlannedQuery> previous, CancellationToken cancellationToken)
    {
        var text = await model.CompleteAsync(
            [new("system", guidance), new("user", JsonSerializer.Serialize(payload, JsonFields.Web))], 1600, cancellationToken);
        return Parse(text, mode, iteration, Math.Min(settings.MaxQueriesPerIteration, remaining), useStoredPreferences, previous);
    }

    public static QueryPlan Parse(string json, string mode, int iteration, int maxQueries,
        bool useStoredPreferences = false, IReadOnlyList<PlannedQuery>? previous = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (mode == "initial")
        {
            var preference = root.Field("use_stored_preferences");
            if (preference.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("The initial plan must contain a boolean use_stored_preferences.");
            useStoredPreferences = preference.GetBoolean();
        }
        var actualMode = root.Text("mode");
        if (mode == "follow_up" && actualMode == "stop")
            return new([], useStoredPreferences);
        var queries = root.Field("queries");
        if (actualMode != mode || queries.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"The query planner must return a {mode} plan with a queries array.");

        var seen = new HashSet<string>((previous ?? []).Select(query => Normalize(query.Query)), StringComparer.OrdinalIgnoreCase);
        var result = new List<PlannedQuery>();
        foreach (var candidate in queries.EnumerateArray())
        {
            var query = candidate.Text("query")?.Trim().Limit(900);
            var purpose = candidate.Text("purpose")?.Trim().Limit(240);
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(purpose))
                throw new InvalidDataException("Every planned query must have nonempty query and purpose strings.");
            var modeField = candidate.Field("auto_mode");
            var autoMode = modeField.ValueKind == JsonValueKind.Undefined ? "lite" : modeField.Text();
            if (autoMode is not ("lite" or "advanced"))
                throw new InvalidDataException("Planned query auto_mode must be lite or advanced.");
            if (seen.Add(Normalize(query)) && result.Count < maxQueries)
                result.Add(new(query, purpose, autoMode, iteration));
        }
        return new(result, useStoredPreferences);
    }

    private static string Normalize(string query) => Whitespace().Replace(query.Trim(), " ");
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
}
