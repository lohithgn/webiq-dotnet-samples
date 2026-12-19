using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebIqClaimCheck.Tests;

public sealed class EvidenceTests
{
    internal static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private const string A = "https://a.example/1";
    private const string B = "https://b.example/2";

    [Fact]
    public void TextEvidenceKeepsItsOwnCitationsInServiceOrder()
    {
        var selection = Evidence.Select(Results(Result("First", A, B), Result("Second", B)));
        Assert.Equal(2, selection.SourceCount);
        Assert.Equal(new[] { A, B }, selection.Items[0].Citations.Select(c => c.Url));
        Assert.Equal(B, Assert.Single(selection.Items[1].Citations).Url);
    }

    [Fact]
    public void SharedBudgetChargesEveryDistinctCitationAndPreservesReturnedLength()
    {
        var selection = Evidence.Select(Results(Result(new string('A', 2500), A),
            Result(new string('B', 1000), A, B, B), Result("C", A), Result(new string('D', 5154), B)));
        Assert.Equal(3, selection.Items.Count);
        Assert.Equal(500, selection.Items[1].Content.Length);
        Assert.Equal(1000, selection.Items[1].ReturnedLength);
        Assert.Equal(2500, selection.Items[2].Content.Length);
        Assert.Equal(5154, selection.Items[2].ReturnedLength);
        Assert.Contains("budget is exhausted", Assert.Single(selection.Warnings));
    }

    [Fact]
    public void UnusableResultsAreSkippedWithWarningsWithoutDroppingIndividualCitations()
    {
        var selection = Evidence.Select(Results(
            new { evidence = new { type = "media/image", content = "Image" }, citations = new[] { Source(A) } },
            Result("Unsafe link", A, "javascript:alert(1)"),
            Result("No citations"),
            Result("   ", B),
            new { evidence = new { type = "text", content = "Invalid metadata" }, citations = new[] { new { url = A, crawledAt = 42 } } }));
        Assert.Empty(selection.Items);
        Assert.Equal(5, selection.Warnings.Count);
        Assert.Contains("invalid text metadata", selection.Warnings[^1]);
    }

    [Theory]
    [InlineData("https://@a.example")]
    [InlineData("https://user:pass@a.example")]
    [InlineData("https://a.example:0")]
    [InlineData("https://a.example:65536")]
    [InlineData("https://a.example/\u001b[31m")]
    [InlineData("https://a.example/\u202e")]
    [InlineData("https://[1.2.3.4]/")]
    [InlineData("https://exa\uff0fmple.com/")]
    public void UnsafeUrlsAreNotRendered(string url)
    {
        var selection = Evidence.Select(Results(Result("Text", url)));
        Assert.Empty(selection.Items);
        Assert.Contains("valid HTTP(S) URL", Assert.Single(selection.Warnings));
    }

    [Theory]
    [InlineData("https://a.example/a\\b")]
    [InlineData("https://[::1]:8080/")]
    [InlineData("https://a.example:080/")]
    [InlineData("https://[v1.x]/")]
    public void UrlsThatUrlsplitAcceptsAreKept(string url) =>
        Assert.Single(Evidence.Select(Results(Result("Text", url))).Items);

    [Fact]
    public void UnpairedSurrogatesAndInformationSeparatorsFollowPython()
    {
        var selection = Evidence.Select(JsonSerializer.Deserialize<JsonElement>(
            """{"results":[{"evidence":{"type":"text","content":"\u001fA\ud800B\u001c"},"citations":[{"url":"https://a.example/","title":"T\udc00"}]}]}"""));
        var item = Assert.Single(selection.Items);
        Assert.Equal("A\ud800B", item.Content);
        var text = Render("c", selection);
        Assert.Contains("(3 characters returned, 2 shown)", text);
        Assert.Contains("\"AB\"", text);
        Assert.Matches(@"Source 1\s+T\s*│", text);
    }

    [Fact]
    public void SourceCapRejectsTheWholeGroupAndAllowsLaterItems()
    {
        var inputs = Enumerable.Range(0, 9).Select(i => Result($"Item {i}", $"https://s{i}.example")).ToList();
        inputs.Add(Result("Too many", A, B));
        inputs.Add(Result("Last source", B));
        inputs.Add(Result("Over cap", A));
        var selection = Evidence.Select(Results(inputs.ToArray()));
        Assert.Equal(10, selection.SourceCount);
        Assert.Equal("Last source", selection.Items[^1].Content);
        Assert.Equal(2, selection.Warnings.Count);
        Assert.All(selection.Warnings, warning => Assert.Contains("10-source limit", warning));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"results":null}""")]
    public void MissingResultsAreEmpty(string body) =>
        Assert.Empty(Evidence.Select(JsonSerializer.Deserialize<JsonElement>(body)).Items);

    [Fact]
    public void InvalidResultsShapeIsAnError() =>
        Assert.Throws<ArgumentException>(() => Evidence.Select(JsonSerializer.Deserialize<JsonElement>("""{"results":{}}""")));

    [Fact]
    public void ShowsAtMostTheDisplayLimitForEachSource()
    {
        var words = string.Concat(Enumerable.Repeat("word ", 600));
        var text = Render(Result(words, A), Result(words, A));
        Assert.InRange(Assert.Single(Excerpts(text)).Length, 1, 200);
        Assert.Contains("Not shown", text);
        Assert.Contains("2,999 characters returned", text);
    }

    [Fact]
    public void SharedDisplayBudgetCountsAgainstAllCitations()
    {
        var text = Render(Result(string.Concat(Enumerable.Repeat("word ", 30)), A, B),
            Result(string.Concat(Enumerable.Repeat("x ", 200)), A), Result(string.Concat(Enumerable.Repeat("y ", 200)), B));
        var excerpts = Excerpts(text);
        Assert.Equal(3, excerpts.Length);
        Assert.InRange(excerpts[0].Length + excerpts[1].Length, 1, 200);
        Assert.InRange(excerpts[0].Length + excerpts[2].Length, 1, 200);
    }

    [Fact]
    public void ShowsSourceMetadataTotalsAndSeparateFreshnessLabels()
    {
        var text = Render(Result("Short synthetic evidence.", A));
        Assert.Contains($"Title {A}", text);
        Assert.Matches($@"URL\s+{Regex.Escape(A)}", text);
        Assert.Matches(@"Content source\s+web", text);
        Assert.Matches(@"Last updated\s+2026-11-05T12:00:00Z \(1 day ago\)", text);
        Assert.Matches(@"Crawled\s+2026-11-06T06:00:00Z \(6 hours ago\)", text);
        Assert.Contains("Auto returned 25 characters of evidence from 1 source(s)", text);
        Assert.Contains("not an automated verdict", text);

        var longText = Render(Result(new string('x', 5154), A));
        Assert.Contains("5,154 characters returned", longText);
        Assert.Contains("keeps 3,000 for a model", longText);
    }

    [Fact]
    public void StripsTerminalControlCharacters()
    {
        var text = Render(Result("Text\u001b[2J\there.", A));
        Assert.DoesNotContain('\u001b', text);
        Assert.Contains("Text[2J here.", text);
    }

    [Fact]
    public void RetrievedTextIsNotInterpretedAsMarkup()
    {
        var selection = Evidence.Select(Results(Result("[red]Evidence[/] [link=https://evil.example]x[/]", A)));
        var text = Render("[bold]Claim[/]", selection);
        Assert.Contains("[red]Evidence[/] [link=https://evil.example]x[/]", text);
        Assert.Contains("[bold]Claim[/]", text);
    }

    [Fact]
    public void SourceUrlsAreRenderedLiterallyWithoutEmojiSubstitution()
    {
        const string url = "https://a.example/:smile:/[x]";
        var text = Render(Result("Evidence.", url));
        Assert.Matches($@"URL\s+{Regex.Escape(url)}", text);
    }

    [Fact]
    public void EmptySelectionDoesNotMakeAClaim() =>
        Assert.Contains("does not confirm or refute", Render());

    [Fact]
    public void ExcerptPrefersWordBoundariesAndDoesNotSplitSurrogatePairs()
    {
        var words = string.Concat(Enumerable.Repeat("alpha beta gamma delta ", 20));
        Assert.Equal("alpha beta gamma delta alpha beta gamma delta", EvidenceDisplay.Excerpt(words, 50));
        Assert.Equal("", EvidenceDisplay.Excerpt("short", 10));
        var symbols = string.Concat(Enumerable.Repeat("\U0001F680", 41));
        Assert.Equal(symbols[..80], EvidenceDisplay.Excerpt(symbols, 40));
    }

    [Theory]
    [InlineData(null, "not provided (age unknown)")]
    [InlineData("2026-11-06T10:00:00", "timezone not supplied; age unknown")]
    [InlineData("2027-01-01T00:00:00Z", "future timestamp")]
    [InlineData("yesterday", "unrecognized timestamp")]
    [InlineData("2026-11-06T12:59:30+01:00", "2026-11-06T11:59:30Z (less than 1 minute ago)")]
    [InlineData("2026-11-06T11:58:00Z", "(2 minutes ago)")]
    [InlineData("20261105T120000Z", "2026-11-05T12:00:00Z (1 day ago)")]
    [InlineData("2026-W45-4T12:00:00+01:00", "2026-11-05T11:00:00Z (1 day ago)")]
    [InlineData("2026-11-05T12:00:00 Z", "2026-11-05T12:00:00Z (1 day ago)")]
    [InlineData("2026-11-05T12.5+00:00", "2026-11-05T12:00:00.500000Z (23 hours ago)")]
    [InlineData("2026-11-05T12", "2026-11-05T12 (timezone not supplied; age unknown)")]
    public void LabelsTimestamps(string? value, string message) =>
        Assert.Contains(message, EvidenceDisplay.TimestampLabel(value, Now));

    internal static JsonElement Results(params object[] results) => JsonSerializer.SerializeToElement(new { results });

    internal static object Result(string content, params string[] urls) =>
        new { evidence = new { type = "text", content }, citations = urls.Select(Source).ToArray() };

    private static object Source(string url) => new
    {
        url,
        title = $"Title {url}",
        contentSource = "web",
        lastUpdatedAt = "2026-11-05T12:00:00Z",
        crawledAt = "2026-11-06T06:00:00Z"
    };

    private static string Render(params object[] results) =>
        Render("Synthetic claim\u001b[31m", Evidence.Select(Results(results)));

    private static string Render(string claim, EvidenceSelection selection)
    {
        using var output = CliTests.Console();
        EvidenceDisplay.Render(claim, selection, output, Now);
        return output.Output;
    }

    private static string[] Excerpts(string text) => Regex.Matches(text, "^│ \"(.*)\"\\s*│\r?$", RegexOptions.Multiline)
        .Select(match => match.Groups[1].Value.TrimEnd('.')).ToArray();
}
