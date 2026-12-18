using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WebIqMovieChat;

public interface IWebIqSearch
{
    Task<SearchResult> SearchAsync(IReadOnlyList<PlannedQuery> queries, int callBudget, CancellationToken cancellationToken);
}

public sealed class WebIqClient(HttpClient http, Func<CancellationToken, ValueTask<string>> token,
    WebIqSettings settings, RetrievalLogging detail, TimeProvider time, ILogger<WebIqClient> logger) : IWebIqSearch, IDisposable
{
    private readonly SemaphoreSlim slots = new(2);
    private readonly Uri auto = new(settings.BaseUrl.AbsoluteUri.TrimEnd('/') + "/auto");
    private long retryNotBefore;
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(60);

    public async Task<SearchResult> SearchAsync(IReadOnlyList<PlannedQuery> queries, int callBudget, CancellationToken cancellationToken)
    {
        if (callBudget < queries.Count)
            throw new ArgumentOutOfRangeException(nameof(callBudget), "The budget must cover every initial query.");
        var retryBudget = callBudget - queries.Count;
        using var timeout = new CancellationTokenSource(BatchTimeout, time);
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        var deadline = time.GetUtcNow() + BatchTimeout;
        var calls = new ConcurrentQueue<SearchCall>();
        var requests = queries.Select(RunAsync).ToArray();
        try
        {
            var results = await Task.WhenAll(requests);
            return new(EvidenceSet.Merge(results.SelectMany(set => set), settings.MaxSources), calls.ToArray());
        }
        catch (Exception) when (requests.Any(request => request.IsFaulted || request.IsCanceled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var errors = requests.SelectMany(request => request.Exception?.InnerExceptions ?? Enumerable.Empty<Exception>()).ToArray();
            if (errors.FirstOrDefault(error => error is not WebIqTransientException) is { } permanent)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(permanent);
            if (errors.Length > 0 || timeout.IsCancellationRequested)
                throw new WebIqTransientException("Web IQ retrieval failed or exceeded its time limit.", calls.ToArray());
            throw;
        }

        async Task<IReadOnlyList<Evidence>> RunAsync(PlannedQuery query)
        {
            await slots.WaitAsync(batch.Token);
            try
            {
                return await SearchOneAsync(query, calls, deadline,
                    () => Interlocked.Decrement(ref retryBudget) >= 0, batch.Token);
            }
            catch
            {
                // Cancel while still holding the slot so queued work cannot take it.
                await batch.CancelAsync();
                throw;
            }
            finally
            {
                slots.Release();
            }
        }
    }

    private async Task<IReadOnlyList<Evidence>> SearchOneAsync(PlannedQuery query, ConcurrentQueue<SearchCall> calls,
        DateTimeOffset deadline, Func<bool> takeRetry, CancellationToken cancellationToken)
    {
        DateTimeOffset retryAt = default;
        for (var attempt = 1; ; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            int? status = null, resultCount = null, sourceCount = null;
            string? trace = null, errorType = null;
            var dispatched = false;
            var success = false;
            try
            {
                await DelayUntilAsync(retryAt, cancellationToken);
                await WaitForCooldownAsync(deadline, cancellationToken);
                var accessToken = await token(cancellationToken);
                await WaitForCooldownAsync(deadline, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Post, auto)
                {
                    Content = JsonContent.Create(new
                    {
                        query = query.Query, mode = query.AutoMode, contentType = "passage", maxLength = EvidenceSet.MaxContent,
                        maxResponseLength = settings.MaxResponseLength, responseFilter = new[] { "web", "news", "images", "videos" },
                        language = "en", region = "US"
                    })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                dispatched = true;
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                status = (int)response.StatusCode;
                using var body = await ReadBodyAsync(response, cancellationToken);
                var payload = body?.RootElement ?? default;
                trace = payload.Text("traceId");
                if (!response.IsSuccessStatusCode)
                {
                    if (string.Equals(payload.Text("errorCode"), "AuthUserDailyUsageExceeded", StringComparison.OrdinalIgnoreCase))
                        throw new WebIqDailyQuotaException();
                    if (status is not (429 or 500))
                        throw new HttpRequestException($"Web IQ Auto returned HTTP {status}.");

                    var now = time.GetUtcNow();
                    var backoff = TimeSpan.FromSeconds(status == 500 ? 30 : 1 << (attempt - 1));
                    var header = response.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null;
                    var retryDelay = new[] { backoff, RetryDelay(header, now), RetryDelay(payload.Text("retryAfter"), now) }.Max();
                    // Saturate extreme hints without reducing them below any feasible deadline.
                    retryAt = retryDelay > TimeSpan.FromDays(365) ? DateTimeOffset.MaxValue :
                        now + retryDelay + TimeSpan.FromMilliseconds(Random.Shared.Next(250));
                    if (status == 429)
                        PublishCooldown(retryAt.UtcTicks);
                    if (attempt < 3 && retryAt < deadline && takeRetry())
                    {
                        errorType = nameof(WebIqTransientException);
                        continue;
                    }
                    throw new WebIqTransientException($"Web IQ Auto returned HTTP {status}.");
                }

                var results = payload.Field("results");
                if (results.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("Web IQ Auto returned an invalid results array.");
                resultCount = results.GetArrayLength();
                var sources = results.EnumerateArray().SelectMany(result => EvidenceSet.Normalize(result, query.Query)).ToArray();
                sourceCount = sources.Length;
                success = true;
                return sources;
            }
            catch (Exception error)
            {
                errorType = error.GetType().Name;
                throw;
            }
            finally
            {
                var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (dispatched)
                    calls.Enqueue(new(query, elapsed, trace, attempt, status));
                using var scope = detail.Enabled ? logger.BeginScope(new Dictionary<string, object> { ["Query"] = query.Query }) : null;
                logger.Log(success ? LogLevel.Information : LogLevel.Error,
                    "webiq_request {AutoMode} {Status} {TraceId} {Attempt} {DurationMs} {ResultCount} {SourceCount} {Outcome} {ErrorType}",
                    query.AutoMode, status, trace, attempt, elapsed, resultCount, sourceCount, success ? "success" : "error", errorType);
            }
        }
    }

    private static async Task<JsonDocument?> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
            // Error status and Retry-After headers remain authoritative for non-JSON responses.
            return null;
        }
    }

    private void PublishCooldown(long value)
    {
        long current;
        do
        {
            current = Volatile.Read(ref retryNotBefore);
            if (current >= value)
                return;
        } while (Interlocked.CompareExchange(ref retryNotBefore, value, current) != current);
    }

    private async Task WaitForCooldownAsync(DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        while (true)
        {
            var until = new DateTimeOffset(Volatile.Read(ref retryNotBefore), TimeSpan.Zero);
            if (until <= time.GetUtcNow())
                return;
            if (until >= deadline)
                throw new WebIqTransientException("Web IQ is rate limited beyond this request's time limit.");
            await DelayUntilAsync(until, cancellationToken);
        }
    }

    private async Task DelayUntilAsync(DateTimeOffset until, CancellationToken cancellationToken)
    {
        var delay = until - time.GetUtcNow();
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, time, cancellationToken);
    }

    public static TimeSpan RetryDelay(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value))
            return TimeSpan.Zero;
        value = value.Trim();
        if (double.TryParse(value.TrimEnd('s', 'S'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds >= 0)
            return TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromDays(366).TotalSeconds));
        if ((value.Contains('T') || value.Contains(',')) && DateTimeOffset.TryParse(value,
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp) && timestamp > now)
            return timestamp - now;
        return TimeSpan.Zero;
    }

    public void Dispose() => slots.Dispose();
}

public sealed record RetrievalLogging(bool Enabled);
public sealed class WebIqDailyQuotaException() : Exception(
    "The app's Web IQ daily request quota has been reached. Please try again later or contact the app administrator.");
public sealed class WebIqTransientException(string message, IReadOnlyList<SearchCall>? calls = null) : Exception(message)
{
    public IReadOnlyList<SearchCall> Calls { get; } = calls ?? [];
}
