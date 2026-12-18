using System.Text.Json;

namespace WebIqClaimCheck;

internal sealed record Citation(string Url, string? Title, string? ContentSource, string? LastUpdatedAt, string? CrawledAt);

internal sealed record EvidenceItem(string Content, IReadOnlyList<Citation> Citations, int ReturnedLength);

internal sealed record EvidenceSelection(IReadOnlyList<EvidenceItem> Items, IReadOnlyList<string> Warnings, int SourceCount);

internal static class Evidence
{
    private const int MaxSources = 10;
    internal const int PerSourceBudget = 3000;

    public static EvidenceSelection Select(JsonElement response)
    {
        var results = response.Property("results");
        if (results.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return new([], [], 0);
        if (results.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("The Auto response has an invalid results field; expected an array.");

        var items = new List<EvidenceItem>();
        var warnings = new List<string>();
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var result in results.EnumerateArray())
        {
            index++;
            string content;
            Citation[] citations;
            try
            {
                (content, citations) = ParseResult(result);
            }
            catch (FormatException ex)
            {
                warnings.Add($"Result {index} skipped: {ex.Message}");
                continue;
            }

            var urls = citations.Select(c => c.Url).Distinct(StringComparer.Ordinal).ToArray();
            if (used.Count + urls.Count(url => !used.ContainsKey(url)) > MaxSources)
            {
                warnings.Add($"Result {index} skipped: its complete citation group exceeds the {MaxSources}-source limit.");
                continue;
            }

            var available = urls.Min(url => PerSourceBudget - used.GetValueOrDefault(url));
            if (available == 0)
            {
                warnings.Add($"Result {index} skipped: a cited source's character budget is exhausted.");
                continue;
            }

            var returned = TerminalText.Count(content);
            var kept = Math.Min(available, returned);
            foreach (var url in urls)
                used[url] = used.GetValueOrDefault(url) + kept;
            items.Add(new(TerminalText.Take(content, kept), citations, returned));
        }

        return new(items, warnings, used.Count);
    }

    private static (string Content, Citation[] Citations) ParseResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            throw new FormatException("expected an evidence result object.");
        var evidence = result.Property("evidence");
        if (evidence.Property("type").StringValue() != "text")
            throw new FormatException("expected text evidence for the web/news filter.");
        var content = evidence.Property("content").StringValue();
        if (string.IsNullOrWhiteSpace(content))
            throw new FormatException("no nonempty text evidence was supplied.");
        var citations = result.Property("citations");
        if (citations.ValueKind != JsonValueKind.Array || citations.GetArrayLength() == 0)
            throw new FormatException("no usable source citations were supplied.");
        return (content.Trim(), citations.EnumerateArray().Select(ParseCitation).ToArray());
    }

    private static Citation ParseCitation(JsonElement source)
    {
        if (source.ValueKind != JsonValueKind.Object)
            throw new FormatException("a citation is not an object; the whole result was omitted.");
        var url = source.Property("url").StringValue();
        if (url is null || !TerminalText.IsSourceUrl(url))
            throw new FormatException("a citation lacks a valid HTTP(S) URL; the whole result was omitted.");
        return new(url, Metadata(source, "title"), Metadata(source, "contentSource"),
            Metadata(source, "lastUpdatedAt"), Metadata(source, "crawledAt"));
    }

    private static string? Metadata(JsonElement source, string name)
    {
        var field = source.Property(name);
        if (field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return null;
        if (field.StringValue() is not { } text)
            throw new FormatException("a citation has invalid text metadata; the whole result was omitted.");
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}

internal static class JsonFields
{
    public static JsonElement Property(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    public static string? StringValue(this JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
