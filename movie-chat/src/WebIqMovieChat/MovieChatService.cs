using System.Diagnostics;
using System.Text.Json;

namespace WebIqMovieChat;

public sealed class MovieChatService(SessionStore sessions, IWebIqSearch webIq, QueryPlanner planner, MovieModel model,
    AppConfig config, RetrievalLogging detail, ILogger<MovieChatService> logger)
{
    public async Task<ChatTurn> ChatAsync(Guid sessionId, string message, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (message.Length > 2000)
            throw new ArgumentException("Message must be 2,000 characters or fewer.", nameof(message));
        message = message.Trim();

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["RequestId"] = Guid.NewGuid() });
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var turn = await sessions.BeginTurnAsync(sessionId, cancellationToken);
            var session = turn.Session;
            var (history, preferences) = sessions.Snapshot(session);
            var remaining = config.Planning.MaxTotalQueries;
            var planningStart = Stopwatch.GetTimestamp();
            var plan = await planner.PlanInitialAsync(message, preferences, remaining, history, cancellationToken);
            var modelCalls = new List<ModelCall> { new("Query planning", "Plan focused Web IQ queries.", 1, Elapsed(planningStart)) };
            var issued = plan.Queries.ToList();
            var calls = new List<SearchCall>();
            IReadOnlyList<Evidence> sources = [];
            var incomplete = false;
            if (issued.Count > 0)
            {
                var initial = await webIq.SearchAsync(issued.ToArray(), remaining, cancellationToken);
                Record(initial.Calls);
                sources = initial.Sources;
                for (var iteration = 2; config.Planning.Mode == "iterative" && iteration <= config.Planning.MaxIterations && remaining > 0; iteration++)
                {
                    var assessmentStart = Stopwatch.GetTimestamp();
                    var next = await planner.PlanFollowUpAsync(message, preferences, issued, sources,
                        iteration, remaining, history, plan.UseStoredPreferences, cancellationToken);
                    modelCalls.Add(new("Evidence assessment", "Assess coverage and plan only necessary follow-up retrieval.",
                        iteration, Elapsed(assessmentStart)));
                    if (next.Queries.Count == 0)
                        break;
                    issued.AddRange(next.Queries);
                    try
                    {
                        var additional = await webIq.SearchAsync(next.Queries, remaining, cancellationToken);
                        Record(additional.Calls);
                        sources = EvidenceSet.Merge(sources.Concat(additional.Sources), config.WebIq.MaxSources);
                    }
                    catch (WebIqTransientException error) when (sources.Count > 0)
                    {
                        Record(error.Calls);
                        incomplete = true;
                        logger.LogError("chat_retrieval_incomplete {Iteration} {ErrorType} {FailedBatchCalls} {RetainedSourceCount}",
                            iteration, error.GetType().Name, error.Calls.Count, sources.Count);
                        break;
                    }
                }
            }

            var answer = await model.RespondAsync(message, history, preferences, sources, remaining == 0,
                plan.UseStoredPreferences, incomplete, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            modelCalls.AddRange(answer.Durations.Select((duration, index) => new ModelCall("Answer generation",
                index == 0 ? "Generate a grounded response." : "Rewrite to avoid excessive source copying.", null, duration)));
            sessions.Update(session, history.Concat([new("user", message), new("assistant", answer.Message)]), answer.Preferences);

            var cited = Citations.Ids(answer.Message);
            var citedUrls = sources.Where(source => cited.Contains(source.Id)).Select(source => source.Url).Distinct().ToArray();
            using (detail.Enabled ? logger.BeginScope(new Dictionary<string, object> { ["CitedUrls"] = JsonSerializer.Serialize(citedUrls) }) : null)
                logger.LogInformation("chat_citations {CitedUrlCount}", citedUrls.Length);
            logger.LogInformation("chat_request {Outcome} {DurationMs} {ModelCalls} {WebIqCalls} {ModelDurationMs} {WebIqDurationMs}",
                "success", Elapsed(started), modelCalls.Count, calls.Count, modelCalls.Sum(call => call.DurationMs), calls.Sum(call => call.DurationMs));
            return new(session.Id, answer.Message, answer.Preferences,
                sources.Where(source => cited.Contains(source.Id) || source.Media is not null).Select(source => source.Metadata()).ToArray(),
                new(plan.UseStoredPreferences, incomplete, modelCalls, calls,
                    sources.Select(source => new EvidenceMetadata(source.Metadata(), source.Queries())).ToArray()));

            void Record(IReadOnlyList<SearchCall> batch)
            {
                calls.AddRange(batch);
                remaining -= batch.Count;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("chat_request {Outcome} {DurationMs}", "canceled", Elapsed(started));
            throw;
        }
        catch (Exception error)
        {
            // SDK exception details can contain request data or authorization details.
            logger.LogError("chat_request {Outcome} {DurationMs} {ErrorType}", "error", Elapsed(started), error.GetType().Name);
            throw;
        }
    }

    public void DeleteSession(Guid id) => sessions.Delete(id);

    private static long Elapsed(long start) => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
