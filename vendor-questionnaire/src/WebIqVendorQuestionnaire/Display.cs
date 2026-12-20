// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;
using static System.FormattableString;
using static WebIqVendorQuestionnaire.SampleText;

namespace WebIqVendorQuestionnaire;

internal static class Display
{
    // The limit is shared by all quotes from a URL during the run, not reset per answer.
    internal const int CharacterLimit = 200;
    private const int MinQuoteCharacters = 60;

    internal static int Render(Vendor vendor, Results results, IAnsiConsole output, bool liveCrawl = false,
        DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        var labels = vendor.Pages.ToDictionary(page => page.Url, page => page.Title, StringComparer.Ordinal);
        var uses = results.Answers.SelectMany(answer => answer.Sources).GroupBy(source => source.Page.Url)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var remaining = uses.Keys.ToDictionary(url => url, _ => CharacterLimit, StringComparer.Ordinal);

        output.Write(new Panel(new Rows(
                Line(($"Vendor: {TerminalText(vendor.Name)} ({vendor.Pages.Count} pages, {results.Answers.Length} questions)", Bold)),
                Line(("Initial Browse requests: ", Dim), (Invariant($"{vendor.Pages.Count * results.Answers.Length:N0}"), Plain),
                    ("; live crawl: ", Dim), (liveCrawl ? "on" : "off", Plain)),
                Line(("Pre-filled answers for human review. Check each source before you rely on it.", Warning))))
            .Header("Vendor security questionnaire").Border(BoxBorder.Rounded).BorderColor(Color.Blue));

        var shownTotal = 0;
        for (var i = 0; i < results.Answers.Length; i++)
        {
            var answer = results.Answers[i];
            output.WriteLine();
            output.Write(new Rule().RuleStyle(Dim));
            output.Write(Line(($"[{i + 1}] ", Accent), (TerminalText(answer.Question), Bold)));
            output.WriteLine();
            if (answer.Sources.Length == 0)
                output.Write(Indent(Line(("Not found on these pages.", Warning)), 2));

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
                output.Write(Indent(Line(($"Source {j + 1}: ", Success),
                    (title.Length > 0 ? title : "(title not provided)", Bold, new Link(page.Url))), 2));
                output.Write(Indent(new Rows(
                    shown > 0
                        ? Line(($"\"{(cutBefore ? "..." : "")}{quote}{(cutAfter ? "..." : "")}\"", Quote))
                        : Line(("[No quote: this run already showed the most text allowed from this page. Open the page to read it.]", Warning)),
                    Line((page.Url, new Style(Color.DeepSkyBlue1), new Link(page.Url))),
                    Line((Invariant($"{page.Content.CharacterCount():N0} characters returned, ready for your model; {shown:N0} shown"), Dim)),
                    Line(("Crawled: ", Dim), (TimestampLabel(page.CrawledAt, time), Plain),
                        ("; last updated: ", Dim), (TimestampLabel(page.LastUpdatedAt, time), Plain))), 4));
            }
        }

        if (results.Problems.Length > 0)
        {
            output.WriteLine();
            var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Yellow)
                .Title("Pages that returned no passages for some questions")
                .AddColumn("Page").AddColumn("Reason");
            foreach (var problem in results.Problems)
                table.AddRow(new Text(TerminalText(problem.Url)), new Text(TerminalText(problem.Reason)));
            output.Write(table);
        }

        var pagesWithContent = results.Answers.SelectMany(answer => answer.Pages).Select(page => page.Url).Distinct().Count();
        output.WriteLine();
        output.Write(new Panel(new Rows(
                Line((Invariant($"Browse returned {results.Passages} passages ({results.Characters:N0} characters) from {pagesWithContent} page(s), ready as model input in this run; {shownTotal:N0} characters are shown here."), Plain)),
                Line(("Nothing was saved. Read the original pages before you answer the questionnaire.", Warning))))
            .Header("Summary").Border(BoxBorder.Rounded).BorderColor(Color.Green));
        return shownTotal;
    }

    private static readonly Style Plain = Style.Plain;
    private static readonly Style Bold = new(decoration: Decoration.Bold);
    private static readonly Style Dim = new(Color.Grey);
    private static readonly Style Accent = new(Color.Aqua, decoration: Decoration.Bold);
    private static readonly Style Success = new(Color.Green);
    private static readonly Style Warning = new(Color.Yellow);
    private static readonly Style Quote = new(decoration: Decoration.Italic);

    // Paragraph segments are plain text, so untrusted content can't inject Spectre markup.
    private static Paragraph Line(params Part[] parts)
    {
        var line = new Paragraph();
        foreach (var (text, style, link) in parts)
        {
            if (link is null)
                line.Append(text, style);
            else
                line.Append(text, style, link);
        }
        return line;
    }

    private readonly record struct Part(string Text, Style Style, Link? Link = null)
    {
        public static implicit operator Part((string Text, Style Style) part) => new(part.Text, part.Style);
        public static implicit operator Part((string Text, Style Style, Link Link) part) => new(part.Text, part.Style, part.Link);
    }

    private static Padder Indent(IRenderable content, int left) => new(content, new Padding(left, 0, 0, 0));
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
