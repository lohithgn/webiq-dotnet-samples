using System.Diagnostics;
using System.Globalization;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MDView;
using Spectre.Console;

// All text from users, Web IQ, or the model is escaped or passed as plain Text, never as Spectre markup.
internal sealed class BriefingConsole(IAnsiConsole console, bool animate)
{
    internal void Summary(Options options, IReadOnlyList<string> queries, DateOnly start, DateOnly end)
    {
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        grid.AddRow(new Markup("[grey]Topic[/]"), new Text(Clean(options.Topic)));
        grid.AddRow(new Markup("[grey]Window[/]"),
            new Text(string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd}")));
        grid.AddRow(new Markup("[grey]Region[/]"), new Text(Clean(options.Region)));
        grid.AddRow(new Markup("[grey]Web IQ auth[/]"), new Text(options.Auth));
        grid.AddRow(new Markup(options.Queries.Count == 0 ? "[grey]Generated queries[/]" : "[grey]Queries[/]"),
            new Text(string.Join('\n', queries.Select(query => "• " + Clean(query)))));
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
                new Text(Clean(path), new Style(Color.Blue, link: new Uri(path).AbsoluteUri)),
                new Markup(string.Create(CultureInfo.InvariantCulture,
                    $"[grey]{sources} sources · {elapsed.TotalSeconds:F1}s[/]"))))
            .RoundedBorder().BorderColor(Color.Green));

    internal static void Error(IAnsiConsole console, string message) =>
        console.MarkupLine($"[red]Error:[/] {Markup.Escape(Clean(message))}");

    // MDView shows raw HTML tags and entities literally and re-encodes '%' in link targets, so the
    // preview drops inline HTML (the report's source anchors), decodes entities outside code, and
    // unlinks links whose decoded target has percent escapes or control characters (the visible
    // text remains). Control characters are removed so report text can't drive the terminal.
    // The Markdown file is unchanged.
    internal static string ForConsole(string markdown)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        var edits = new List<(int Start, int Length, string Text)>();
        foreach (var inline in document.Descendants<Inline>())
        {
            switch (inline)
            {
                case HtmlInline html:
                    edits.Add((html.Span.Start, html.Span.Length, ""));
                    break;
                case HtmlEntityInline entity:
                    edits.Add((entity.Span.Start, entity.Span.Length, MarkdownLiteral(entity.Transcoded.ToString())));
                    break;
                case LinkInline { IsImage: false } link
                    when link.Url is { } url && (url.Contains('%') || url.Any(char.IsControl)):
                    if (link.IsAutoLink || link.FirstChild is null || link.LastChild is null)
                    {
                        // Escaping the punctuation stops MDView's parser from turning the bare URL back into a link.
                        edits.Add((link.Span.Start, link.Span.Length,
                            link.IsAutoLink ? MarkdownLiteral(markdown.Substring(link.Span.Start, link.Span.Length)) : ""));
                        break;
                    }
                    edits.Add((link.Span.Start, link.FirstChild.Span.Start - link.Span.Start, ""));
                    edits.Add((link.LastChild.Span.End + 1, link.Span.End - link.LastChild.Span.End, ""));
                    break;
            }
        }

        var text = new StringBuilder(markdown);
        foreach (var (start, length, replacement) in edits.OrderByDescending(edit => edit.Start))
            text.Remove(start, length).Insert(start, replacement);
        return Clean(text.ToString());
    }

    internal static string Clean(string text) =>
        string.Concat(text.Where(character => !char.IsControl(character) || character is '\n' or '\r' or '\t'));

    private static string MarkdownLiteral(string text)
    {
        var literal = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character)))
                literal.Append('\\');
            literal.Append(character);
        }
        return literal.ToString();
    }

    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().UsePreciseSourceLocation().Build();
}
