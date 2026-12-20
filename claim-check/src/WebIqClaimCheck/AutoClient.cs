using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebIqClaimCheck;

internal sealed class AutoException(string message) : Exception(message);

internal sealed class AutoClient(
    HttpClient http,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    TimeProvider? clock = null,
    Func<double>? jitter = null)
{
    internal const string Endpoint = "https://api.microsoft.ai/v3/auto";
    internal const string MissingKey = "Set WEBIQ_API_KEY to an API key with Auto access, as a .NET user secret, an environment variable, or in appsettings.json.";
    private const int MaxAttempts = 3;
    private const int MaxRetryDelaySeconds = 60;
    private const string DailyQuota = "AuthUserDailyUsageExceeded";
    private static readonly HashSet<string> KnownCodes =
    [
        "AuthNoToken", "AuthInvalidApiKey", "AuthExpiredTrial", "AuthenticationFailed",
        "AuthUnauthorizedService", "AuthUserThrottled", DailyQuota, "HandlerInvalidInput",
        "InternalServerError", "RequestInvalidFormat", "RequestUnsupportedMediaType"
    ];

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    internal static string BuildRequest(string claim, string mode = "lite", string language = "en", string region = "US")
    {
        claim = PythonCompat.Strip(claim);
        if (TerminalText.Count(claim) is < 1 or > 1000)
            throw new ArgumentException("The claim must contain between 1 and 1,000 characters.");
        if (mode is not ("lite" or "advanced"))
            throw new ArgumentException("Mode must be lite or advanced.");
        if (language.Length != 2 || !language.All(char.IsAsciiLetter))
            throw new ArgumentException("Language must be a two-letter code, such as en.");
        if (region.Length != 2 || !region.All(char.IsAsciiLetter))
            throw new ArgumentException("Region must be a two-letter code, such as US.");
        // Byte-for-byte what httpx sends for json=: json.dumps(ensure_ascii=False, separators=(",", ":")).
        return $$"""{"query":{{PythonCompat.JsonString(claim)}},"mode":"{{mode}}","language":"{{language.ToLowerInvariant()}}","region":"{{region.ToUpperInvariant()}}","maxResponseLength":30000,"responseFilter":["web","news"]}""";
    }

    public async Task<JsonElement> SearchAsync(
        string apiKey, string claim, string mode = "lite", string language = "en", string region = "US",
        CancellationToken cancellationToken = default)
    {
        var payload = BuildRequest(claim, mode, language, region);
        apiKey = PythonCompat.Strip(apiKey);
        if (apiKey.Length == 0)
            throw new ArgumentException(MissingKey);
        if (apiKey.Any(c => c is < '!' or > '~'))
            throw new ArgumentException("WEBIQ_API_KEY contains whitespace or invalid header characters.");

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            request.Content = new StringContent(payload, Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("x-apikey", apiKey);

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException ||
                (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (attempt == MaxAttempts)
                {
                    var message = ex is OperationCanceledException
                        ? "The Web IQ request timed out."
                        : "Could not reach Web IQ. Check network, TLS, and proxy settings.";
                    throw new AutoException($"{message} Stopped after {attempt} attempts.");
                }
                await WaitAsync(Backoff(attempt), cancellationToken);
                continue;
            }

            double retryDelay;
            using (response)
            {
                var body = ReadJson(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    if (body.ValueKind == JsonValueKind.Undefined)
                        throw new AutoException("Web IQ returned HTTP 200 with invalid JSON.");
                    if (body.ValueKind != JsonValueKind.Object || body.TryGetProperty("errorCode", out _))
                        throw new AutoException("Web IQ returned an unexpected response object.");
                    return body;
                }

                var status = (int)response.StatusCode;
                var code = body.Property("errorCode").StringValue();
                var failure = FailureMessage(status, code, body.Property("traceId").StringValue(), apiKey);
                if (status is not (408 or 429 or 500 or 502 or 503 or 504) || code == DailyQuota || attempt == MaxAttempts)
                    throw new AutoException($"{failure} Stopped after {attempt} attempt(s).");

                var header = RetryAfterHeader(response);
                var bodyValue = body.Property("retryAfter");
                var now = (clock ?? TimeProvider.System).GetUtcNow();
                retryDelay = Backoff(attempt);
                if (header is not null)
                    retryDelay = Math.Max(retryDelay, ParseRetryAfter(header, true, now));
                if (bodyValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                    retryDelay = Math.Max(retryDelay, ParseRetryAfter(bodyValue.StringValue(), false, now));
                if (double.IsNaN(retryDelay))
                    throw new AutoException($"{failure} Retry guidance was invalid; no automatic retry was made.");
                if (retryDelay > MaxRetryDelaySeconds)
                    throw new AutoException($"{failure} The service requires waiting more than 60 seconds. Try later; this run will not retry early.");
            }

            await WaitAsync(retryDelay, cancellationToken);
        }

        throw new InvalidOperationException("Unreachable retry state.");
    }

    private Task WaitAsync(double seconds, CancellationToken token) =>
        (delay ?? Task.Delay)(TimeSpan.FromSeconds(seconds), token);

    private double Backoff(int attempt) =>
        (0.5 + (jitter ?? Random.Shared.NextDouble)() / 2) * (1 << (attempt - 1));

    internal static JsonElement ReadJson(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(PythonCompat.DecodeJsonBytes(bytes));
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return default;
        }
    }

    private static string FailureMessage(int status, string? code, string? trace, string apiKey)
    {
        var hint = code == DailyQuota
            ? "The daily quota is exhausted. It resets at 00:00 UTC; no automatic retry was made."
            : status switch
            {
                400 => "Check the claim and documented request parameters.",
                401 => "Check WEBIQ_API_KEY and whether it has expired.",
                403 => "Confirm the key's application is enabled for Auto and the requested answer types.",
                429 => "The service is throttling requests or the application has reached its quota.",
                >= 300 and < 400 => "Redirects are not followed, to avoid forwarding credentials.",
                _ => "The service could not complete the request. Try again later."
            };
        var message = $"Web IQ returned HTTP {status}. {hint}";
        if (code is not null && KnownCodes.Contains(code) && !code.Contains(apiKey, StringComparison.Ordinal))
            message += $" Code: {code}.";
        if (trace is not null &&
            Regex.IsMatch(trace, @"\A(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\z") &&
            !trace.Contains(apiKey, StringComparison.Ordinal))
            message += $" Trace ID: {trace}.";
        return message;
    }

    internal static string? RetryAfterHeader(HttpResponseMessage response) =>
        // Read the raw values: the typed Retry-After parser would rewrite dates the original sample rejects.
        response.Headers.NonValidated.TryGetValues("Retry-After", out var values) ? values.ToString() : null;

    internal static double ParseRetryAfter(string? value, bool httpHeader, DateTimeOffset now)
    {
        if (PythonCompat.IsBlank(value))
            return double.NaN;
        value = PythonCompat.Strip(value!);
        if (Regex.IsMatch(value, httpHeader ? @"\A[0-9]+(?:\.[0-9]+)?\z" : @"\A[0-9]+(?:\.[0-9]+)?s\z"))
        {
            var number = httpHeader ? value : value[..^1];
            return double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) &&
                double.IsFinite(seconds) ? seconds : double.NaN;
        }

        var parsed = httpHeader
            ? PythonCompat.TryParseHttpDate(value, out var local, out var offset)
            : PythonCompat.TryParseIsoTimestamp(value, out local, out offset);
        if (!parsed || offset is not { } zone)
            return double.NaN;
        return Math.Max(0, PythonCompat.TotalSeconds((local.Ticks - zone.Ticks - now.UtcTicks) / 10));
    }
}
