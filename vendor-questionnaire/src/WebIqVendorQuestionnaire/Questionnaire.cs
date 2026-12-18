// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.RegularExpressions;

namespace WebIqVendorQuestionnaire;

internal sealed record Source(Page Page, double Score);
internal sealed record Answer(string Question, Source[] Sources, Page[] Pages);
internal sealed record Results(Answer[] Answers, PageProblem[] Problems, int Passages, int Characters);

internal static class Questionnaire
{
    private const int Workers = 4;
    private const int MaxSources = 2;
    private const int MinMatchedWords = 2;
    private const double SecondSourceRatio = 0.75;
    private static readonly Regex Keyword = new("[a-z0-9]+");
    private static readonly Regex Segment = new(@"(?:(?!\s\.\.\.\s).)+", RegexOptions.Singleline);
    private static readonly Regex Word = new("[A-Za-z0-9][A-Za-z0-9'-]*");
    private static readonly string[] Suffixes = ["ations", "ation", "ions", "ion", "ing", "ed", "es", "s", "age"];
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "about", "after", "and", "any", "are", "before", "can", "does", "for", "from",
        "has", "have", "how", "into", "its", "our", "the", "their", "them", "there",
        "they", "this", "that", "used", "use", "uses", "what", "when", "where", "which",
        "who", "will", "with", "would", "you", "your",
        "customer", "customers", "data", "information", "vendor", "vendors"
    };

    internal static async Task<PageOutcome[][]> CollectAsync(
        BrowseClient client, Vendor vendor, IReadOnlyList<string> questions, bool liveCrawl = false,
        Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var pageCount = vendor.Pages.Count;
        var pairs = Enumerable.Range(0, questions.Count)
            .SelectMany(q => Enumerable.Range(0, pageCount).Select(p => (Question: q, Page: p))).ToArray();
        var results = questions.Select(_ => new PageOutcome[pageCount]).ToArray();

        async Task RunAsync((int Question, int Page) pair, bool crawl, CancellationToken stopWaiting)
        {
            // A fatal reply stops queued requests and retry waits; in-flight requests can finish.
            results[pair.Question][pair.Page] = await client.BrowseAsync(
                vendor.Pages[pair.Page].Url, questions[pair.Question], crawl, cancellationToken, stopWaiting);
        }

        progress?.Invoke($"Sending {pairs.Length} Browse requests ({questions.Count} questions x {pageCount} pages)...");
        await Parallel.ForEachAsync(pairs, new ParallelOptions
        {
            MaxDegreeOfParallelism = Workers,
            CancellationToken = cancellationToken
        }, (pair, stopWaiting) => new ValueTask(RunAsync(pair, false, stopWaiting)));

        if (liveCrawl)
        {
            var missing = pairs.Where(pair => results[pair.Question][pair.Page] is PageProblem { NotIndexed: true }).ToArray();
            if (missing.Length > 0)
                progress?.Invoke($"Requesting live crawls for {missing.Length} requests, one at a time...");
            foreach (var pair in missing)
                await RunAsync(pair, true, cancellationToken);
        }

        return results;
    }

    internal static Results BuildResults(IReadOnlyList<string> questions, PageOutcome[][] rows)
    {
        List<Answer> answers = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<PageProblem> problems = [];
        var passages = 0;
        var characters = 0;
        foreach (var (question, row) in questions.Zip(rows))
        {
            var pages = row.OfType<Page>().Where(page => !string.IsNullOrWhiteSpace(page.Content)).ToArray();
            foreach (var problem in row.OfType<PageProblem>())
            {
                if (seen.Add(problem.Url))
                    problems.Add(problem);
            }
            passages += pages.Length;
            characters += pages.Sum(page => page.Content.CharacterCount());
            answers.Add(new Answer(question, RankSources(question, pages), pages));
        }
        return new Results([.. answers], [.. problems], passages, characters);
    }

    internal static Source[] RankSources(string question, IReadOnlyList<Page> pages)
    {
        var terms = Keywords(question);
        if (terms.Count == 0 || pages.Count == 0)
            return [];

        var needed = Math.Min(MinMatchedWords, terms.Count);
        var pageTerms = pages.Select(page => Keywords(page.Content)).ToArray();
        var frequency = terms.ToDictionary(term => term, term => pageTerms.Count(found => found.Contains(term)));
        List<Source> scored = [];
        foreach (var (page, found) in pages.Zip(pageTerms))
        {
            var matches = terms.Where(found.Contains).ToArray();
            if (matches.Length >= needed)
                scored.Add(new Source(page, matches.Sum(term => 1.0 / frequency[term])));
        }

        var ranked = scored.OrderByDescending(source => source.Score).Take(MaxSources).ToArray();
        return ranked.Length == 2 && ranked[1].Score < SecondSourceRatio * ranked[0].Score
            ? [ranked[0]] : ranked;
    }

    internal static (string Text, bool CutBefore, bool CutAfter) BestQuote(string question, Page page, int limit)
    {
        if (limit <= 0)
            return ("", false, false);

        var terms = Keywords(question);
        var content = page.Content;
        var skip = content.StartsWith(page.Title, StringComparison.Ordinal) ? page.Title.Length : 0;
        var best = (Hits: -1, Start: 0, End: 0);
        foreach (Match segment in Segment.Matches(content))
        {
            var words = Word.Matches(segment.Value)
                .Select(match => (Start: segment.Index + match.Index, End: segment.Index + match.Index + match.Length,
                    Term: Stem(match.Value.ToLowerInvariant())))
                .Where(word => word.Start >= skip).ToArray();
            var endIndex = 0;
            for (var startIndex = 0; startIndex < words.Length; startIndex++)
            {
                var start = words[startIndex].Start;
                endIndex = Math.Max(endIndex, startIndex);
                while (endIndex + 1 < words.Length &&
                       content.AsSpan(start, words[endIndex + 1].End - start).CharacterCount() <= limit)
                    endIndex++;
                var end = words[endIndex].End;
                if (content.AsSpan(start, end - start).CharacterCount() > limit)
                    continue;

                var hits = words[startIndex..(endIndex + 1)].Select(word => word.Term)
                    .Where(terms.Contains).Distinct().Count();
                if (hits > best.Hits)
                    best = (hits, start, end);
            }
        }
        if (best.Hits < 0)
            return ("", false, false);

        var quoteEnd = best.End;
        while (quoteEnd < content.Length && ".!?;:,)".Contains(content[quoteEnd]) &&
               content.AsSpan(best.Start, quoteEnd + 1 - best.Start).CharacterCount() <= limit)
            quoteEnd++;
        return (content[best.Start..quoteEnd], best.Start > 0, quoteEnd < content.AsSpan().TrimEnd().Length);
    }

    internal static HashSet<string> Keywords(string text) => Keyword.Matches(text.ToLowerInvariant())
        .Select(match => match.Value).Where(word => word.Length >= 3 && !Stopwords.Contains(word))
        .Select(Stem).ToHashSet(StringComparer.Ordinal);

    private static string Stem(string word)
    {
        foreach (var suffix in Suffixes)
        {
            if (word.Length - suffix.Length >= 4 && word.EndsWith(suffix, StringComparison.Ordinal))
                return word[..^suffix.Length];
        }
        return word;
    }
}
