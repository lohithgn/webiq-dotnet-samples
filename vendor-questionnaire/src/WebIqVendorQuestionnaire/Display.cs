// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using static System.FormattableString;
using static WebIqVendorQuestionnaire.SampleText;

namespace WebIqVendorQuestionnaire;

internal static class Display
{
    // The limit is shared by all quotes from a URL during the run, not reset per answer.
    internal const int CharacterLimit = 200;
    private const int MinQuoteCharacters = 60;

    internal static int Render(Vendor vendor, Results results, TextWriter output, DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        var labels = vendor.Pages.ToDictionary(page => page.Url, page => page.Title, StringComparer.Ordinal);
        var uses = results.Answers.SelectMany(answer => answer.Sources).GroupBy(source => source.Page.Url)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var remaining = uses.Keys.ToDictionary(url => url, _ => CharacterLimit, StringComparer.Ordinal);

        output.WriteLine($"Vendor: {TerminalText(vendor.Name)} ({vendor.Pages.Count} pages, {results.Answers.Length} questions)");
        output.WriteLine("Pre-filled answers for human review. Check each source before you rely on it.");

        var shownTotal = 0;
        for (var i = 0; i < results.Answers.Length; i++)
        {
            var answer = results.Answers[i];
            output.WriteLine();
            output.WriteLine($"[{i + 1}] {TerminalText(answer.Question)}");
            if (answer.Sources.Length == 0)
                output.WriteLine("  Not found on these pages.");

            for (var j = 0; j < answer.Sources.Length; j++)
            {
                var page = answer.Sources[j].Page;
                var share = Math.Max(MinQuoteCharacters, CharacterLimit / uses[page.Url]);
                var available = Math.Min(share, remaining[page.Url]);
                var (quote, cutBefore, cutAfter) = available >= MinQuoteCharacters
                    ? Questionnaire.BestQuote(answer.Question, page, available) : ("", false, false);
                quote = TerminalText(quote);
                var shown = quote.CharacterCount();
                remaining[page.Url] -= shown;
                shownTotal += shown;

                var title = TerminalText(page.Title);
                if (title.Length == 0)
                    title = TerminalText(labels.GetValueOrDefault(page.Url, ""));
                output.WriteLine($"  Source {j + 1}: {(title.Length > 0 ? title : "(title not provided)")}");
                if (shown > 0)
                    output.WriteLine($"    \"{(cutBefore ? "..." : "")}{quote}{(cutAfter ? "..." : "")}\"");
                else
                    output.WriteLine("    [No quote: this run already showed the most text allowed from this page. Open the page to read it.]");
                output.WriteLine($"    {page.Url}");
                output.WriteLine(Invariant($"    {page.Content.CharacterCount():N0} characters returned, ready for your model; {shown:N0} shown"));
                output.WriteLine($"    Crawled: {TimestampLabel(page.CrawledAt, time)}; last updated: {TimestampLabel(page.LastUpdatedAt, time)}");
            }
        }

        if (results.Problems.Length > 0)
        {
            output.WriteLine();
            output.WriteLine("Pages that returned no passages for some questions:");
            foreach (var problem in results.Problems)
            {
                output.WriteLine($"  {problem.Url}");
                output.WriteLine($"    {problem.Reason}");
            }
        }

        var pagesWithContent = results.Answers.SelectMany(answer => answer.Pages).Select(page => page.Url).Distinct().Count();
        output.WriteLine();
        output.WriteLine(Invariant($"Browse returned {results.Passages} passages ({results.Characters:N0} characters) from {pagesWithContent} page(s), ready as model input in this run; {shownTotal:N0} characters are shown here."));
        output.WriteLine("Nothing was saved. Read the original pages before you answer the questionnaire.");
        return shownTotal;
    }

    internal static string TimestampLabel(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(value))
            return "not provided";
        if (!TryParseTimestamp(value, out var instant, out var hasTimeZone))
            return "unrecognized timestamp";
        if (!hasTimeZone)
            return $"{TerminalText(value)} (no time zone; age unknown)";

        var utc = instant.UtcDateTime;
        var stamp = utc.ToString(utc.Ticks % TimeSpan.TicksPerSecond >= 10
            ? "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'" : "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var age = now - instant;
        if (age < TimeSpan.Zero)
            return $"{stamp} (future timestamp)";
        if (age.Days >= 1)
            return Ago(stamp, age.Days, "day");
        if (age.Hours >= 1)
            return Ago(stamp, age.Hours, "hour");
        return age.Minutes >= 1 ? Ago(stamp, age.Minutes, "minute") : $"{stamp} (less than 1 minute ago)";
    }

    private static string Ago(string stamp, int count, string unit) =>
        $"{stamp} ({count} {unit}{(count == 1 ? "" : "s")} ago)";
}
