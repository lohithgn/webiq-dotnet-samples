using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MDView;
using Spectre.Console;

// All text from users, Web IQ, or the model is escaped or passed as plain Text, never as Spectre markup.
internal sealed partial class BriefingConsole(IAnsiConsole console, bool animate)
{
    internal void Summary(Options options, IReadOnlyList<string> queries, DateOnly start, DateOnly end)
    {
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        grid.AddRow(new Markup("[grey]Topic[/]"), new Text(options.Topic));
        grid.AddRow(new Markup("[grey]Window[/]"),
            new Text(string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd}")));
        grid.AddRow(new Markup("[grey]Region[/]"), new Text(options.Region));
        grid.AddRow(new Markup("[grey]Web IQ auth[/]"), new Text(options.Auth));
        grid.AddRow(new Markup(options.Queries.Count == 0 ? "[grey]Generated queries[/]" : "[grey]Queries[/]"),
            new Text(string.Join('\n', queries.Select(query => "• " + query))));
        console.Write(new Panel(grid).Header("Web IQ Market Briefing").RoundedBorder().BorderColor(Color.Blue));
    }

    // Diagnostics stream to stderr; animate only when stderr is redirected so the spinner and log lines don't interleave.
    internal async Task<T> StepAsync<T>(string title, Func<Task<T>> action)
    {
        var timer = Stopwatch.StartNew();
        T result;
        if (animate)
        {
            result = await console.Status().Spinner(Spinner.Known.Dots)
                .StartAsync(Markup.Escape(title) + "...", _ => action());
        }
        else
        {
            console.MarkupLine($"[blue]>[/] {Markup.Escape(title)}...");
            result = await action();
        }

        console.MarkupLine(string.Create(CultureInfo.InvariantCulture,
            $"[green]✓[/] {Markup.Escape(title)} [grey]({timer.Elapsed.TotalSeconds:F1}s)[/]"));
        return result;
    }

    internal void Preview(string markdown)
    {
        console.WriteLine();
        console.Write(MarkdownRenderer.Render(ForConsole(markdown)));
        console.WriteLine();
    }

    internal void Done(string path, int sources, TimeSpan elapsed) =>
        console.Write(new Panel(new Rows(
                new Markup("[green]Briefing written[/]"),
                new Text(path, new Style(Color.Blue, link: new Uri(path).AbsoluteUri)),
                new Markup(string.Create(CultureInfo.InvariantCulture,
                    $"[grey]{sources} sources · {elapsed.TotalSeconds:F1}s[/]"))))
            .RoundedBorder().BorderColor(Color.Green));

    internal static void Error(IAnsiConsole console, string message) =>
        console.MarkupLine($"[red]Error:[/] {Markup.Escape(message)}");

    // MDView prints raw HTML and HTML entities literally, so drop the report's source anchors and
    // turn entities back into characters (backslash-escaped so Markdown doesn't reinterpret them).
    // Only the console preview changes; the Markdown file keeps its anchors and entities.
    internal static string ForConsole(string markdown) =>
        Entity().Replace(SourceAnchor().Replace(markdown, ""), match =>
        {
            var decoded = WebUtility.HtmlDecode(match.Value);
            if (decoded == match.Value)
                return match.Value;
            var text = new StringBuilder();
            foreach (var character in decoded)
            {
                if (char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character)))
                    text.Append('\\');
                text.Append(character);
            }
            return text.ToString();
        });

    [GeneratedRegex("""<a id="source-\d+"></a>""")]
    private static partial Regex SourceAnchor();

    [GeneratedRegex("&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});")]
    private static partial Regex Entity();
}
