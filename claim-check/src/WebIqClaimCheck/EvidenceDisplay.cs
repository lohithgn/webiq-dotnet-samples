using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace WebIqClaimCheck;

internal static class EvidenceDisplay
{
    private const int DisplayLimit = 200;
    private const int MinimumExcerpt = 40;

    public static void Render(string claim, EvidenceSelection selection, IAnsiConsole output, DateTimeOffset now)
    {
        output.Write(new Rule("[bold deepskyblue1]Web IQ claim check[/]").LeftJustified());
        output.Write(new Panel(new Text(TerminalText.Clean(claim)))
            .Header("Claim").Border(BoxBorder.Rounded).BorderColor(Color.Grey).Expand());
        output.MarkupLine("[yellow]Retrieved evidence for human review - not an automated verdict.[/]");
        if (selection.Items.Count == 0)
        {
            output.MarkupLine("[grey]No usable sourced text evidence was returned. This does not confirm or refute the claim.[/]");
            return;
        }

        output.MarkupLine($"[bold]{selection.Items.Count}[/] evidence item(s), [bold]{selection.SourceCount}[/] distinct source URL(s).");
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

            var parts = new List<IRenderable>
            {
                shownLength > 0
                    ? new Text($"\"{shown}{(shown.Length < text.Length ? "..." : "")}\"")
                    : new Markup("[grey italic]Not shown: this run already displayed the maximum excerpt from a cited source. Open the source to read it.[/]")
            };
            var sourceIndex = 0;
            foreach (var source in item.Citations)
            {
                var sources = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();
                sources.AddRow(new Markup($"[bold]Source {++sourceIndex}[/]"),
                    new Text(TerminalText.Clean(source.Title ?? "(title not provided)"), new Style(decoration: Decoration.Bold)));
                sources.AddRow(new Markup("[grey]URL[/]"), new Markup($"[deepskyblue1 link={Markup.Escape(source.Url)}]{Markup.Escape(source.Url)}[/]"));
                sources.AddRow(new Markup("[grey]Content source[/]"), new Text(TerminalText.Clean(source.ContentSource ?? "not provided")));
                sources.AddRow(new Markup("[grey]Last updated[/]"), Freshness(source.LastUpdatedAt, now));
                sources.AddRow(new Markup("[grey]Crawled[/]"), Freshness(source.CrawledAt, now));
                parts.Add(new Text(""));
                parts.Add(sources);
            }

            output.WriteLine();
            output.Write(new Panel(new Rows(parts))
                .Header(FormattableString.Invariant($"[bold][[{++index}]] Evidence[/] [grey]({item.ReturnedLength:N0} characters returned, {shownLength:N0} shown)[/]"))
                .Border(BoxBorder.Rounded).BorderColor(Color.DeepSkyBlue4).Expand());
        }

        output.WriteLine();
        output.Write(new Panel(new Rows(
                new Text(FormattableString.Invariant(
                    $"Auto returned {returnedTotal:N0} characters of evidence from {selection.SourceCount} source(s). This sample keeps {keptTotal:N0} for a model in this run (up to {Evidence.PerSourceBudget:N0} per source) and shows {shownTotal:N0}.")),
                new Markup("[yellow]Review the original sources before publishing. A recent crawl is not a publication date, and neither a timestamp nor the presence of evidence establishes that a claim is true.[/]")))
            .Header("Summary").Border(BoxBorder.Rounded).BorderColor(Color.Grey).Expand());
    }

    private static Text Freshness(string? value, DateTimeOffset now)
    {
        var (label, age) = Timestamp(value, now);
        var color = age switch
        {
            null => Color.Grey,
            < 0 => Color.Red,
            < 30 * 86400 => Color.Green,
            < 365 * 86400 => Color.Yellow,
            _ => Color.Red
        };
        return new Text(label, new Style(color));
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

    internal static string TimestampLabel(string? value, DateTimeOffset now) => Timestamp(value, now).Label;

    private static (string Label, double? AgeSeconds) Timestamp(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(value))
            return ("not provided (age unknown)", null);
        if (!PythonCompat.TryParseIsoTimestamp(value, out var local, out var offset))
            return ("unrecognized timestamp (age unknown)", null);
        if (offset is not { } zone)
            return ($"{TerminalText.Clean(value)} (timezone not supplied; age unknown)", null);
        var utcTicks = local.Ticks - zone.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            return ("unrecognized timestamp (age unknown)", null);
        var utc = new DateTime(utcTicks, DateTimeKind.Utc);
        var format = utc.Ticks % TimeSpan.TicksPerSecond == 0
            ? "yyyy-MM-dd'T'HH:mm:ss'Z'"
            : "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
        var stamp = utc.ToString(format, CultureInfo.InvariantCulture);
        var age = PythonCompat.TotalSeconds((now.UtcTicks - utcTicks) / 10);
        if (age < 0)
            return ($"{stamp} (future timestamp; verify the source clock)", age);
        if (age < 60)
            return ($"{stamp} (less than 1 minute ago)", age);
        var (seconds, unit) = age >= 86400 ? (86400, "day") : age >= 3600 ? (3600, "hour") : (60, "minute");
        var count = (long)PythonCompat.FloorDivide(age, seconds);
        return ($"{stamp} ({count} {unit}{(count == 1 ? "" : "s")} ago)", age);
    }
}
