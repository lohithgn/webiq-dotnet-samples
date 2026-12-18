using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

internal sealed record Evidence(string Title, string Url, string Content, string Query, string Kind,
    string? Publisher, string? Updated);

internal static partial class Briefing
{
    internal const int PassageLimit = 3000;
    internal const int SourceLimit = 18;

    internal static IReadOnlyList<string> BuildQueries(string topic, DateOnly start, DateOnly end)
    {
        var window = Window(start, end);
        return [$"{topic} major developments {window}", $"{topic} prices supply demand outlook {window}",
            $"{topic} risks regulation disruptions {window}"];
    }

    internal static string Window(DateOnly start, DateOnly end) =>
        FormattableString.Invariant($"{start:yyyy-MM-dd} through {end:yyyy-MM-dd}");

    internal static List<Evidence> SelectSources(IReadOnlyList<List<Evidence>> groups)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var selected = new List<Evidence>();
        var ranks = groups.Select(group => group.Count).DefaultIfEmpty().Max();
        for (var rank = 0; rank < ranks; rank++)
        {
            foreach (var group in groups)
            {
                if (rank < group.Count && seen.Add(group[rank].Url))
                    selected.Add(group[rank]);
                if (selected.Count == SourceLimit)
                    return selected;
            }
        }
        return selected;
    }

    internal static async Task WriteAsync(FileInfo output, string topic, DateOnly start, DateOnly end, string body,
        IReadOnlyList<Evidence> evidence, CancellationToken cancellationToken)
    {
        var markdown = Render(topic, start, end, body, evidence);
        cancellationToken.ThrowIfCancellationRequested();
        output.Directory?.Create();
        await File.WriteAllTextAsync(output.FullName, markdown, cancellationToken);
    }

    internal static string Render(string topic, DateOnly start, DateOnly end, string body, IReadOnlyList<Evidence> evidence)
    {
        body = body.Trim();
        var matches = Citation().Matches(body);
        if (matches.Count == 0 || matches.Any(match =>
            !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || index < 1 || index > evidence.Count))
            throw new InvalidOperationException("The report contains missing or unknown source citations. No report was written.");
        // Only numeric citations may use square brackets in model output.
        if (UnsupportedMarkup().IsMatch(body) ||
            Citation().Replace(body, "").AsSpan().IndexOfAny('[', ']') >= 0)
            throw new InvalidOperationException("The report contains unsupported links or markup. No report was written.");

        var linked = Citation().Replace(body, match =>
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var space = match.Index == 0 || char.IsWhiteSpace(body[match.Index - 1]) ? "" : " ";
            return $"{space}[[{index}]](#source-{index})";
        });
        var report = new StringBuilder()
            .AppendLine($"# {Escape(topic)} Briefing").AppendLine()
            .AppendLine($"_Reporting window: {Window(start, end)}_  ")
            .AppendLine(FormattableString.Invariant($"_Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC_"))
            .AppendLine().AppendLine(linked).AppendLine().AppendLine("## Sources").AppendLine();
        for (var index = 0; index < evidence.Count; index++)
        {
            var source = evidence[index];
            var link = new Uri(source.Url).AbsoluteUri.Replace("(", "%28").Replace(")", "%29");
            var details = string.Join(" | ", new[] { source.Publisher, source.Updated }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            report.Append($"{index + 1}. <a id=\"source-{index + 1}\"></a>[{Escape(source.Title)}]({link})");
            if (details.Length > 0)
                report.Append($" - {Escape(details)}");
            report.AppendLine("  ").AppendLine($"   [{Escape(source.Url)}]({link})").AppendLine();
        }
        return report.ToString();
    }

    private static string Escape(string value) =>
        MarkdownPunctuation().Replace(value.ReplaceLineEndings(" "), @"\$0")
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    [GeneratedRegex(@"\[([0-9]+)\]")]
    private static partial Regex Citation();

    [GeneratedRegex(@"!\[|\](?:\s*\(|:)|<|```|~~~|(?im)^\s{0,3}#{1,6}\s+Sources\b")]
    private static partial Regex UnsupportedMarkup();

    [GeneratedRegex(@"[\\`*_\[\]{}()#+.!|-]")]
    private static partial Regex MarkdownPunctuation();
}
