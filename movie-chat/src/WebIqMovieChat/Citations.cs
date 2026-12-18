using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Renderers.Html.Inlines;
using Markdig.Syntax.Inlines;

namespace WebIqMovieChat;

public static partial class Citations
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseSoftlineBreakAsHardlineBreak().Build();

    public static HashSet<int> Ids(string text) => Markers().Matches(text)
        .SelectMany(match => ReadIds(match.Value)).ToHashSet();

    public static string Render(string text, IReadOnlyList<SourceMetadata> sources)
    {
        using var output = new StringWriter();
        var renderer = new HtmlRenderer(output);
        Pipeline.Setup(renderer);
        var valid = sources.Where(source => SafeUrls.Http(source.Url) is not null).ToDictionary(source => source.Id);
        renderer.ObjectRenderers.Replace<LiteralInlineRenderer>(new CitationTextRenderer(valid));
        renderer.ObjectRenderers.Replace<LinkInlineRenderer>(new SafeLinkRenderer(valid));
        renderer.ObjectRenderers.Replace<AutolinkInlineRenderer>(new SafeAutolinkRenderer());
        renderer.Render(Markdown.Parse(text, Pipeline));
        return output.ToString();
    }

    private static IEnumerable<int> ReadIds(string text)
    {
        foreach (Match match in Digits().Matches(text))
        {
            if (int.TryParse(match.Value, out var id))
                yield return id;
        }
    }

    private static void RenderCitations(HtmlRenderer renderer, string markers, IReadOnlyDictionary<int, SourceMetadata> sources)
    {
        var ids = ReadIds(markers).Distinct().ToArray();
        var linked = ids.Where(sources.ContainsKey).Select(id => sources[id]).ToArray();
        if (linked.Length == 0)
        {
            renderer.WriteEscape(markers);
            return;
        }
        renderer.Write("<span class=\"citation\"><button type=\"button\" class=\"citation-pill\" aria-expanded=\"false\" aria-label=\"View sources: ");
        renderer.WriteEscape(string.Join("; ", linked.Select(source => source.Title)));
        renderer.Write("\"><span class=\"citation-domain\">");
        renderer.WriteEscape(SafeUrls.Domain(linked[0].Url));
        renderer.Write("</span>");
        if (linked.Length > 1)
            renderer.Write($"<span class=\"citation-count\">+{linked.Length - 1}</span>");
        renderer.Write("</button><span class=\"citation-preview\" hidden><span class=\"citation-preview-header\">");
        renderer.Write(linked.Length == 1 ? "Source" : $"{linked.Length} sources");
        renderer.Write("<button type=\"button\" class=\"citation-close\">Close</button></span><span class=\"citation-preview-list\">");
        foreach (var source in linked)
        {
            StartLink(renderer, source.Url);
            renderer.Write("<span class=\"citation-source\"><span class=\"citation-title\">");
            renderer.WriteEscape(source.Title);
            renderer.Write("</span><span class=\"citation-url\">");
            renderer.WriteEscape(source.Url);
            renderer.Write("</span>");
            if (source.UpdatedAt is { } date)
            {
                renderer.Write("<span class=\"citation-date\">");
                renderer.WriteEscape(date);
                renderer.Write("</span>");
            }
            renderer.Write("</span></a>");
        }
        renderer.Write("</span></span></span>");
        foreach (var unknown in ids.Where(id => !sources.ContainsKey(id)))
            renderer.Write($" [{unknown}]");
    }

    private static void StartLink(HtmlRenderer renderer, string url)
    {
        renderer.Write("<a target=\"_blank\" rel=\"noopener noreferrer\" href=\"");
        renderer.WriteEscapeUrl(url);
        renderer.Write("\">");
    }

    private sealed class CitationTextRenderer(IReadOnlyDictionary<int, SourceMetadata> sources) : HtmlObjectRenderer<LiteralInline>
    {
        protected override void Write(HtmlRenderer renderer, LiteralInline literal)
        {
            if (!renderer.EnableHtmlForInline)
            {
                renderer.WriteEscape(literal.Content.ToString());
                return;
            }
            // Unresolved Markdown links can split a single citation across several literal nodes.
            if (literal.PreviousSibling is LiteralInline)
                return;
            var run = new StringBuilder(literal.Content.ToString());
            for (var next = literal.NextSibling; next is LiteralInline part; next = part.NextSibling)
                run.Append(part.Content.ToString());
            var text = run.ToString();
            var offset = 0;
            foreach (Match match in Groups().Matches(text))
            {
                renderer.WriteEscape(text[offset..match.Index]);
                RenderCitations(renderer, match.Value, sources);
                offset = match.Index + match.Length;
            }
            renderer.WriteEscape(text[offset..]);
        }
    }

    private sealed class SafeLinkRenderer(IReadOnlyDictionary<int, SourceMetadata> sources) : HtmlObjectRenderer<LinkInline>
    {
        protected override void Write(HtmlRenderer renderer, LinkInline link)
        {
            if (link.IsImage)
                return;
            if (link.FirstChild is LiteralInline literal && literal.NextSibling is null && NumericLabel().IsMatch(literal.Content.ToString()))
            {
                RenderCitations(renderer, $"[{literal.Content.ToString().Trim('[', ']')}]", sources);
                return;
            }
            var url = SafeUrls.Http(link.GetDynamicUrl?.Invoke() ?? link.Url);
            if (url is null)
            {
                renderer.WriteChildren(link);
                return;
            }
            StartLink(renderer, url.AbsoluteUri);
            // A Markdown link's label is not a second, nested interactive control.
            var html = renderer.EnableHtmlForInline;
            renderer.EnableHtmlForInline = false;
            renderer.WriteChildren(link);
            renderer.EnableHtmlForInline = html;
            renderer.Write("</a>");
        }
    }

    private sealed class SafeAutolinkRenderer : HtmlObjectRenderer<AutolinkInline>
    {
        protected override void Write(HtmlRenderer renderer, AutolinkInline link)
        {
            var url = renderer.EnableHtmlForInline && !link.IsEmail ? SafeUrls.Http(link.Url) : null;
            if (url is not null)
                StartLink(renderer, url.AbsoluteUri);
            renderer.WriteEscape(link.Url);
            if (url is not null)
                renderer.Write("</a>");
        }
    }

    [GeneratedRegex(@"\[[0-9]+(?:[,\s]+[0-9]+)*\]")] internal static partial Regex Markers();
    [GeneratedRegex(@"\[[0-9]+(?:[,\s]+[0-9]+)*\](?:\s*\[[0-9]+(?:[,\s]+[0-9]+)*\])*")] private static partial Regex Groups();
    [GeneratedRegex(@"^\[?[0-9]+(?:[,\s]+[0-9]+)*\]?$")] private static partial Regex NumericLabel();
    [GeneratedRegex(@"[0-9]+")] private static partial Regex Digits();
}
