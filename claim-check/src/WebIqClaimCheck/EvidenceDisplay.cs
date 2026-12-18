using System.Globalization;

namespace WebIqClaimCheck;

internal static class EvidenceDisplay
{
    private const int DisplayLimit = 200;
    private const int MinimumExcerpt = 40;

    public static void Render(string claim, EvidenceSelection selection, TextWriter output, DateTimeOffset now)
    {
        output.WriteLine($"Claim: {TerminalText.Clean(claim)}");
        output.WriteLine("Retrieved evidence for human review - not an automated verdict.");
        if (selection.Items.Count == 0)
        {
            output.WriteLine("No usable sourced text evidence was returned. This does not confirm or refute the claim.");
            return;
        }

        output.WriteLine($"{selection.Items.Count} evidence item(s), {selection.SourceCount} distinct source URL(s).");
        var shownPerSource = new Dictionary<string, int>(StringComparer.Ordinal);
        long returnedTotal = 0, keptTotal = 0, shownTotal = 0;
        var index = 0;
        foreach (var item in selection.Items)
        {
            var text = TerminalText.Clean(item.Content);
            var urls = item.Citations.Select(c => c.Url).Distinct(StringComparer.Ordinal).ToArray();
            var available = urls.Min(url => DisplayLimit - shownPerSource.GetValueOrDefault(url));
            var shown = Excerpt(text, available);
            var shownLength = TerminalText.Count(shown);
            foreach (var url in urls)
                shownPerSource[url] = shownPerSource.GetValueOrDefault(url) + shownLength;
            returnedTotal += item.ReturnedLength;
            keptTotal += TerminalText.Count(item.Content);
            shownTotal += shownLength;

            output.WriteLine();
            output.WriteLine(FormattableString.Invariant($"[{++index}] Evidence ({item.ReturnedLength:N0} characters returned, {shownLength:N0} shown)"));
            if (shownLength > 0)
                output.WriteLine($"    \"{shown}{(shown.Length < text.Length ? "..." : "")}\"");
            else
                output.WriteLine("    [Not shown: this run already displayed the maximum excerpt from a cited source. Open the source to read it.]");

            var sourceIndex = 0;
            foreach (var source in item.Citations)
            {
                output.WriteLine($"  Source {++sourceIndex}: {TerminalText.Clean(source.Title ?? "(title not provided)")}");
                output.WriteLine($"    URL: {source.Url}");
                output.WriteLine($"    Content source: {TerminalText.Clean(source.ContentSource ?? "not provided")}");
                output.WriteLine($"    Last updated: {TimestampLabel(source.LastUpdatedAt, now)}");
                output.WriteLine($"    Crawled: {TimestampLabel(source.CrawledAt, now)}");
            }
        }

        output.WriteLine();
        output.WriteLine(FormattableString.Invariant(
            $"Auto returned {returnedTotal:N0} characters of evidence from {selection.SourceCount} source(s). This sample keeps {keptTotal:N0} for a model in this run (up to {Evidence.PerSourceBudget:N0} per source) and shows {shownTotal:N0}."));
        output.WriteLine("Review the original sources before publishing. A recent crawl is not a publication date, and neither a timestamp nor the presence of evidence establishes that a claim is true.");
    }

    internal static string Excerpt(string text, int limit)
    {
        if (limit < MinimumExcerpt)
            return "";
        var cut = TerminalText.Take(text, limit);
        if (cut.Length == text.Length)
            return text;
        var boundary = cut.LastIndexOf(' ');
        return (boundary >= 0 && TerminalText.Count(cut[..boundary]) >= limit * 0.6
            ? cut[..boundary]
            : cut).TrimEnd();
    }

    internal static string TimestampLabel(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(value))
            return "not provided (age unknown)";
        if (!PythonCompat.TryParseIsoTimestamp(value, out var local, out var offset))
            return "unrecognized timestamp (age unknown)";
        if (offset is not { } zone)
            return $"{TerminalText.Clean(value)} (timezone not supplied; age unknown)";
        var utcTicks = local.Ticks - zone.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            return "unrecognized timestamp (age unknown)";
        var utc = new DateTime(utcTicks, DateTimeKind.Utc);
        var format = utc.Ticks % TimeSpan.TicksPerSecond == 0
            ? "yyyy-MM-dd'T'HH:mm:ss'Z'"
            : "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
        var stamp = utc.ToString(format, CultureInfo.InvariantCulture);
        var age = PythonCompat.TotalSeconds((now.UtcTicks - utcTicks) / 10);
        if (age < 0)
            return $"{stamp} (future timestamp; verify the source clock)";
        if (age < 60)
            return $"{stamp} (less than 1 minute ago)";
        var (seconds, unit) = age >= 86400 ? (86400, "day") : age >= 3600 ? (3600, "hour") : (60, "minute");
        var count = (long)PythonCompat.FloorDivide(age, seconds);
        return $"{stamp} ({count} {unit}{(count == 1 ? "" : "s")} ago)";
    }
}
