using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace FoundryVoiceAgent;

public sealed record Source(string Id, string Title, string Url, string Excerpt);

public sealed record WebIqResult(IReadOnlyList<Source> Sources, double DurationMs);

public interface IWebIqClient
{
    Task<WebIqResult> SearchAsync(string query, CancellationToken ct);
}

public sealed class WebIqClient(HttpClient http, SampleSettings settings) : IWebIqClient
{
    private const int MaxResponseBytes = 512_000;
    private const int MaxCitations = 5;

    public async Task<WebIqResult> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 1000)
            throw new SampleException("invalid_query", "The search query must contain 1 to 1000 characters.");

        if (settings.WebIqApiKey.Length == 0 || settings.WebIqApiKey.Contains('<'))
            throw new SampleException("webiq_not_configured", "Set WEBIQ_API_KEY privately before searching.");

        if (settings.WebIqApiKey.Any(char.IsControl))
            throw new SampleException("webiq_not_configured", "WEBIQ_API_KEY is not a valid header value.");

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.WebIqEndpoint)
        {
            Content = JsonContent.Create(new
            {
                query,
                language = "en",
                region = "US",
                mode = "lite",
                responseFilter = new[] { "web", "news" },
                maxResponseLength = 3000,
                maxCitations = MaxCitations
            })
        };
        try
        {
            request.Headers.Add("x-apikey", settings.WebIqApiKey);
        }
        catch (FormatException)
        {
            throw new SampleException("webiq_not_configured", "WEBIQ_API_KEY is not a valid header value.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var start = Stopwatch.GetTimestamp();
        SampleException TimedError(string code, string message) =>
            new(code, message) { DurationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds };
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw StatusError((int)response.StatusCode);

            var payload = await ReadBodyAsync(response.Content, deadline.Token);
            var durationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            using var document = JsonDocument.Parse(payload);
            return new WebIqResult(ParseSources(document.RootElement), durationMs);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw TimedError("webiq_timeout", "Web IQ Auto timed out. Please try again.");
        }
        catch (TimeoutException)
        {
            throw TimedError("webiq_timeout", "Web IQ Auto timed out. Please try again.");
        }
        catch (JsonException)
        {
            throw TimedError("webiq_schema", "Web IQ Auto returned invalid result JSON.");
        }
        catch (SampleException ex)
        {
            throw TimedError(ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw TimedError("webiq_auto", "Web IQ Auto could not complete the request. Please reconnect.");
        }
    }

    private static SampleException StatusError(int status)
    {
        var message = status switch
        {
            401 => "Web IQ Auto rejected the API key. Update WEBIQ_API_KEY privately.",
            403 => "Web IQ AppID is not enabled for Auto. Contact your Web IQ provider.",
            429 => "Web IQ Auto hit a rate or quota limit. Check retry guidance before trying again.",
            _ => $"Web IQ Auto failed (HTTP {status}). No alternative search was used."
        };
        return new SampleException($"webiq_http_{status}", message);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
            throw SizeError();

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxResponseBytes - (int)body.Length + 1)), ct);
            if (count == 0)
                return body.ToArray();
            if (body.Length + count > MaxResponseBytes)
                throw SizeError();
            body.Write(buffer, 0, count);
        }
    }

    private static IReadOnlyList<Source> ParseSources(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || payload.TryGetProperty("error", out _)
            || payload.TryGetProperty("errorCode", out _) || !payload.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Array)
        {
            throw SchemaError("Web IQ Auto returned an unexpected response format.");
        }

        List<Source> sources = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var result in results.EnumerateArray())
        {
            if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("evidence", out var evidence)
                || evidence.ValueKind != JsonValueKind.Object)
            {
                throw SchemaError("Web IQ Auto returned an invalid result.");
            }

            if (Text(evidence, "type") != "text")
                continue;
            if (Text(evidence, "content") is not string content || !result.TryGetProperty("citations", out var citations)
                || citations.ValueKind != JsonValueKind.Array)
            {
                throw SchemaError("Web IQ Auto returned invalid text evidence.");
            }

            var excerpt = Limit(content, 3000);
            if (excerpt.Length == 0)
                continue;
            foreach (var citation in citations.EnumerateArray())
            {
                if (citation.ValueKind != JsonValueKind.Object)
                    throw SchemaError("Web IQ Auto returned an invalid citation.");
                var url = Text(citation, "url");
                var title = Limit(Text(citation, "title") ?? string.Empty, 200);
                if (url is null || !IsSafeUrl(url) || title.Length == 0
                    || (citation.TryGetProperty("isAdult", out var adult) && adult.ValueKind == JsonValueKind.True)
                    || !seen.Add(url))
                {
                    continue;
                }

                sources.Add(new Source($"s{sources.Count + 1}", title, url, excerpt));
                if (sources.Count == MaxCitations)
                    return sources.AsReadOnly();
            }
        }

        return sources.AsReadOnly();
    }

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Limit(string text, int limit)
    {
        if (text.Length <= limit)
            return text.Trim();
        var length = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..length].Trim();
    }

    private static bool IsSafeUrl(string value)
    {
        if (value.Length > 2048 || value.Contains('\\') || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            || !Uri.TryCreate(value, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp)
            || url.Port is not (80 or 443)
            || url.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4))
        {
            return false;
        }

        // Check the original authority before Uri's normalization of legacy numeric hosts.
        var authorityStart = value.IndexOf("://", StringComparison.Ordinal) + 3;
        if (authorityStart != url.Scheme.Length + 3)
            return false;
        var authority = value.AsSpan(authorityStart);
        var end = authority.IndexOfAny('/', '?', '#');
        if (end >= 0)
            authority = authority[..end];
        if (authority.Contains('@') || authority.Contains('%'))
            return false;
        var colon = authority.IndexOf(':');
        var rawHost = (colon < 0 ? authority : authority[..colon]).ToString();

        string host;
        try
        {
            host = url.IdnHost.TrimEnd('.');
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (!host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var address))
            return address.AddressFamily == AddressFamily.InterNetwork && rawHost == address.ToString() && IsGlobalIpv4(address);
        return !host.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !host.All(c => c is '.' or (>= '0' and <= '9'));
    }

    private static bool IsGlobalIpv4(IPAddress address) => address.GetAddressBytes() switch
    {
        [0 or 10 or 127 or >= 224, ..] => false,
        [100, >= 64 and <= 127, ..] => false,
        [169, 254, ..] => false,
        [172, >= 16 and <= 31, ..] => false,
        [192, 0, 0, 9 or 10] => true,
        [192, 0, 0 or 2, _] => false,
        [192, 88, 99, _] => false,
        [192, 168, ..] => false,
        [198, 18 or 19, ..] => false,
        [198, 51, 100, _] => false,
        [203, 0, 113, _] => false,
        _ => true
    };

    private static SampleException SchemaError(string message) => new("webiq_schema", message);

    private static SampleException SizeError() => new("webiq_size", "Web IQ exceeded the demo response-size limit.");
}
