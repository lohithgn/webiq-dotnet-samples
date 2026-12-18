// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WebIqVendorQuestionnaire;

internal abstract record PageOutcome(string Url);
internal sealed record Page(string Url, string Title, string Content, string? LastUpdatedAt, string? CrawledAt)
    : PageOutcome(Url);
internal sealed record PageProblem(string Url, string Reason, bool NotIndexed = false) : PageOutcome(Url);
internal sealed class BrowseException(string message) : Exception(message);

internal sealed record BrowseRequest(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("contentFormat")] string ContentFormat,
    [property: JsonPropertyName("maxLength")] int MaxLength,
    [property: JsonPropertyName("liveCrawl")] string LiveCrawl);

internal sealed class BrowseClient
{
    internal const string Endpoint = "https://api.microsoft.ai/v3/browse";
    private const int MaxRetries = 2;
    private const int MaxCrawlPolls = 3;
    private const int MaxRetryDelaySeconds = 60;
    private const string CrawlPending = "The live crawl didn't finish during this run. Try again later.";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MinRequestInterval = TimeSpan.FromMilliseconds(100);
    private static readonly Regex TraceId = new(@"\A(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\z");
    private static readonly Regex RetryHeaderSeconds = new(@"\A[0-9]+(?:\.[0-9]+)?\z");
    private static readonly Regex RetryBodySeconds = new(@"\A[0-9]+(?:\.[0-9]+)?s\z");
    private static readonly string[] HttpDateFormats =
        ["ddd, dd MMM yyyy HH:mm:ss 'GMT'", "dddd, dd-MMM-yy HH:mm:ss 'GMT'"];
    private static readonly HashSet<string> PageBlockedCodes = new(StringComparer.Ordinal)
    {
        "BrowseApiIsFilteredOut", "BrowseApiIsUrlExcluded", "URLFilteredOutSpamAdult",
        "URLFilteredOutEncumbrance", "URLFilteredOutSource403Forbidden"
    };
    private static readonly HashSet<string> KnownErrorCodes = new(StringComparer.Ordinal)
    {
        "AuthNoToken", "AuthInvalidApiKey", "AuthExpiredTrial", "AuthenticationFailed",
        "AuthUnauthorizedService", "AuthContentFormatForbidden", "AuthUserThrottled",
        "AuthUserDailyUsageExceeded", "HandlerInvalidInput", "InternalServerError",
        "RequestInvalidFormat", "RequestUnsupportedMediaType"
    };

    private readonly string apiKey;
    private readonly HttpClient http;
    private readonly TimeSpan minInterval;
    private readonly TimeProvider clock;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly object scheduleLock = new();
    private TimeSpan nextStart;
    private readonly long scheduleOrigin;

    internal BrowseClient(
        string apiKey, HttpClient http, TimeSpan? minInterval = null, TimeProvider? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("Set WEBIQ_API_KEY to a Web IQ API key with Browse access.");
        apiKey = apiKey.Trim();
        if (apiKey.Any(character => character is < '!' or > '~'))
            throw new ArgumentException("WEBIQ_API_KEY contains whitespace or invalid header characters.");

        this.apiKey = apiKey;
        this.http = http;
        this.minInterval = minInterval ?? MinRequestInterval;
        this.clock = clock ?? TimeProvider.System;
        this.delay = delay ?? Task.Delay;
        scheduleOrigin = this.clock.GetTimestamp();
    }

    internal static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        Timeout = RequestTimeout
    };

    internal static BrowseRequest BuildRequest(string url, string query, bool liveCrawl = false)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal))
            throw new ArgumentException("Page URLs must start with https://.");
        var trimmed = query.Trim();
        if (trimmed.CharacterCount() is < 1 or > Config.MaxQuestionLength)
            throw new ArgumentException("Each question must contain between 1 and 1,000 characters.");
        return new BrowseRequest(url, trimmed, "passage", 3_000, liveCrawl ? "fallback" : "none");
    }

    internal async Task<PageOutcome> BrowseAsync(
        string url, string query, bool liveCrawl = false,
        CancellationToken cancellationToken = default, CancellationToken? stopWaiting = null)
    {
        var payload = BuildRequest(url, query, liveCrawl);
        var waitToken = stopWaiting ?? cancellationToken;
        var attempt = 0;
        var polls = 0;
        while (true)
        {
            await WaitForSlotAsync(waitToken);
            waitToken.ThrowIfCancellationRequested();

            Reply reply;
            try
            {
                reply = await SendAsync(payload, cancellationToken);
            }
            catch (Exception error) when (
                !cancellationToken.IsCancellationRequested &&
                error is HttpRequestException or IOException or OperationCanceledException)
            {
                if (attempt == MaxRetries)
                {
                    var message = IsTimeout(error) ? "The Web IQ request timed out." :
                        "Could not reach Web IQ. Check network, TLS, and proxy settings.";
                    throw new BrowseException($"{message} Stopped after {attempt + 1} attempts.");
                }
                await delay(Backoff(attempt++), waitToken);
                continue;
            }

            var (status, body, retryAfter) = reply;
            if (status == 200)
                return ReadPage(url, body);

            if (status == 202)
            {
                var wait = polls >= MaxCrawlPolls ? null : OptionalDelay(body.Get("retryAfter"), attempt);
                if (wait is null || wait.Value.TotalSeconds > MaxRetryDelaySeconds)
                    return new PageProblem(url, CrawlPending);

                if (body.Get("url").Text() is { } retryUrl && retryUrl.StartsWith("https://", StringComparison.Ordinal))
                    payload = payload with { Url = retryUrl };
                await delay(wait.Value, waitToken);
                polls++;
                continue;
            }

            var code = body.Get("errorCode").Text();
            if (GetPageProblem(url, status, code, liveCrawl) is { } problem)
                return problem;

            if (status == 430 || code is "TooManyOnDemandCrawls" or "BrowseApiTooManyOnDemandCrawls")
            {
                var wait = attempt == MaxRetries ? null : OptionalDelay(body.Get("retryAfter"), attempt);
                if (wait is null || wait.Value.TotalSeconds > MaxRetryDelaySeconds)
                    return new PageProblem(url, "Too many live crawl requests right now. Try this page again later.");

                await delay(wait.Value, waitToken);
                attempt++;
                continue;
            }

            var failure = FailureMessage(status, code, body.Get("traceId").Text());
            if (status is not (408 or 429 or 500 or 502 or 503 or 504) ||
                code == "AuthUserDailyUsageExceeded" || attempt == MaxRetries)
                throw new BrowseException($"{failure} Stopped after {attempt + 1} attempt(s).");

            var seconds = Backoff(attempt).TotalSeconds;
            var now = clock.GetUtcNow();
            var bodyGuidance = body.Get("retryAfter");
            try
            {
                if (retryAfter is not null)
                    seconds = Math.Max(seconds, ParseRetryAfter(retryAfter, now, httpHeader: true));
                if (bodyGuidance.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    seconds = Math.Max(seconds, ParseRetryAfter(bodyGuidance.Text(), now, httpHeader: false));
            }
            catch (FormatException)
            {
                throw new BrowseException($"{failure} Retry guidance was invalid; no automatic retry was made.");
            }

            if (seconds > MaxRetryDelaySeconds)
            {
                throw new BrowseException($"{failure} The service requires waiting more than " +
                    $"{MaxRetryDelaySeconds} seconds. Try later; this run will not retry early.");
            }
            await delay(TimeSpan.FromSeconds(seconds), waitToken);
            attempt++;
        }
    }

    private async Task<Reply> SendAsync(BrowseRequest payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("x-apikey", apiKey);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        read.CancelAfter(RequestTimeout);
        var content = await response.Content.ReadAsByteArrayAsync(read.Token);
        var status = (int)response.StatusCode;
        JsonElement body = default;
        try
        {
            body = JsonSerializer.Deserialize<JsonElement>(content);
        }
        catch (JsonException)
        {
            if (status == 200)
                throw new BrowseException("Web IQ returned HTTP 200 with invalid JSON.");
            // Error responses can be empty or non-JSON; status and retry headers still apply.
        }

        return new Reply(status, body,
            response.Headers.NonValidated.TryGetValues("Retry-After", out var guidance) ? guidance.ToString() : null);
    }

    private async Task WaitForSlotAsync(CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (scheduleLock)
        {
            var now = clock.GetElapsedTime(scheduleOrigin);
            var start = nextStart > now ? nextStart : now;
            nextStart = start + minInterval;
            wait = start - now;
        }
        if (wait > TimeSpan.Zero)
            await delay(wait, cancellationToken);
    }

    private static Page ReadPage(string url, JsonElement body)
    {
        if (body.Get("content").Text() is not { } content)
            throw new BrowseException("Web IQ returned an unexpected response object.");
        return new Page(url, body.Get("title").Text() ?? "", content,
            OptionalText(body.Get("lastUpdatedAt").Text()), OptionalText(body.Get("crawledAt").Text()));
    }

    private static PageProblem? GetPageProblem(string url, int status, string? code, bool liveCrawl) =>
        status switch
        {
            404 => new(url, "The page isn't in the Web IQ index." +
                (liveCrawl ? "" : " Run again with --live-crawl to request a crawl."), NotIndexed: true),
            403 when code is not null && PageBlockedCodes.Contains(code) =>
                new(url, "The site's or Web IQ's content policy doesn't allow this page to be returned."),
            520 or 523 or 524 => new(url, "The page couldn't be crawled or processed right now. Try again later."),
            400 when code is "InvalidUrl" or "NotSupported" => new(url, "Browse doesn't support this URL."),
            _ => null
        };

    private string FailureMessage(int status, string? code, string? trace)
    {
        var hint = code == "AuthUserDailyUsageExceeded"
            ? "The daily quota is exhausted. It resets at 00:00 UTC; no automatic retry was made."
            : status switch
            {
                >= 300 and < 400 => "Redirects are not followed, to avoid forwarding credentials.",
                400 => "Check the page URLs and questions.",
                401 => "Check WEBIQ_API_KEY and whether it has expired.",
                403 => "Confirm the key's application is enabled for Browse.",
                415 => "The request content type was rejected.",
                429 => "The service is throttling requests or the application has reached its quota.",
                _ => "The service could not complete the request. Try again later."
            };
        var message = $"Web IQ returned HTTP {status}. {hint}";
        if (code is not null && KnownErrorCodes.Contains(code) && !code.Contains(apiKey, StringComparison.Ordinal))
            message += $" Code: {code}.";
        if (trace is not null && TraceId.IsMatch(trace) && !trace.Contains(apiKey, StringComparison.Ordinal))
            message += $" Trace ID: {trace}.";
        return message;
    }

    private TimeSpan? OptionalDelay(JsonElement guidance, int attempt)
    {
        var backoff = Backoff(attempt);
        if (guidance.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return backoff;
        try
        {
            var seconds = ParseRetryAfter(guidance.Text(), clock.GetUtcNow(), httpHeader: false);
            return seconds > MaxRetryDelaySeconds ? null : TimeSpan.FromSeconds(Math.Max(backoff.TotalSeconds, seconds));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static double ParseRetryAfter(string? value, DateTimeOffset now, bool httpHeader)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new FormatException("Invalid retry guidance.");
        value = value.Trim();
        if ((httpHeader ? RetryHeaderSeconds : RetryBodySeconds).IsMatch(value))
        {
            var seconds = double.Parse(httpHeader ? value.AsSpan() : value.AsSpan(0, value.Length - 1),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            return double.IsFinite(seconds) ? seconds : throw new FormatException("Non-finite retry delay.");
        }

        DateTimeOffset instant;
        var valid = httpHeader
            ? DateTimeOffset.TryParseExact(value, HttpDateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out instant)
            : SampleText.TryParseTimestamp(value, out instant, out var hasTimeZone) && hasTimeZone;
        if (!valid)
            throw new FormatException("Invalid retry timestamp.");
        return Math.Max(0, (instant - now).TotalSeconds);
    }

    private static bool IsTimeout(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
        {
            if (error is OperationCanceledException or TimeoutException)
                return true;
        }
        return false;
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds((0.5 + Random.Shared.NextDouble() * 0.5) * (1 << attempt));

    private static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed record Reply(int Status, JsonElement Body, string? RetryAfter);
}
