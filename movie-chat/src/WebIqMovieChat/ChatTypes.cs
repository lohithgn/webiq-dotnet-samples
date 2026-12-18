using System.Text.RegularExpressions;

namespace WebIqMovieChat;

public sealed record Preferences
{
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> DislikedGenres { get; init; } = [];
    public IReadOnlyList<string> FavoriteMovies { get; init; } = [];
    public IReadOnlyList<string> Actors { get; init; } = [];
    public IReadOnlyList<string> Critics { get; init; } = [];
    public string? Location { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
}

public sealed record ConversationMessage(string Role, string Content);
public sealed record Media(string Type, string? ImageUrl = null, string? ThumbnailUrl = null, string? EmbeddingUrl = null);
public sealed record Passage(string Query, string Content, string? Fingerprint = null);
public sealed record Evidence(int Id, string Title, string Url, string Content, string Query,
    string? ContentSource = null, string? UpdatedAt = null, Media? Media = null, IReadOnlyList<Passage>? Passages = null,
    IReadOnlyList<string>? AssociatedQueries = null)
{
    public SourceMetadata Metadata() => new(Id, Title, Url, ContentSource, UpdatedAt, Media);
    public IReadOnlyList<string> Queries() => AssociatedQueries ??
        (Passages?.Select(passage => passage.Query) ?? []).Prepend(Query).Distinct().ToArray();
}

// The UI only receives these metadata projections, never Evidence or Passage.
public sealed record SourceMetadata(int Id, string Title, string Url, string? ContentSource, string? UpdatedAt, Media? Media);
public sealed record EvidenceMetadata(SourceMetadata Source, IReadOnlyList<string> Queries);
public sealed record PlannedQuery(string Query, string Purpose, string AutoMode, int Iteration);
public sealed record QueryPlan(IReadOnlyList<PlannedQuery> Queries, bool UseStoredPreferences);
public sealed record ModelCall(string Stage, string Purpose, int? Iteration, long DurationMs);
public sealed record SearchCall(PlannedQuery Plan, long DurationMs, string? TraceId, int Attempt, int? Status);
public sealed record SearchResult(IReadOnlyList<Evidence> Sources, IReadOnlyList<SearchCall> Calls);
public sealed record ModelAnswer(string Message, Preferences Preferences, IReadOnlyList<long> Durations);
public sealed record ChatDebug(bool UseStoredPreferences, bool RetrievalIncomplete, IReadOnlyList<ModelCall> ModelCalls,
    IReadOnlyList<SearchCall> WebIqCalls, IReadOnlyList<EvidenceMetadata> Evidence);
public sealed record ChatTurn(Guid SessionId, string Message, Preferences Preferences, IReadOnlyList<SourceMetadata> Sources, ChatDebug Debug);

public static partial class SafeUrls
{
    public static Uri? Http(string? value, bool httpsOnly = false) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 &&
        (uri.Scheme == "https" || !httpsOnly && uri.Scheme == "http") ? uri : null;

    public static Uri? Media(string? value)
    {
        var uri = Http(value, httpsOnly: true);
        var host = uri?.IdnHost.TrimEnd('.');
        return uri is { IsDefaultPort: true, HostNameType: UriHostNameType.Dns } && host is not null &&
            host.Contains('.') && !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            ? uri : null;
    }

    public static Uri? Player(string? value)
    {
        var uri = Media(value);
        return uri?.Host switch
        {
            "youtube.com" or "www.youtube.com" or "youtube-nocookie.com" or "www.youtube-nocookie.com"
                when YouTubePath().IsMatch(uri.AbsolutePath) => uri,
            "player.vimeo.com" when VimeoPath().IsMatch(uri.AbsolutePath) => uri,
            _ => null
        };
    }

    public static string Domain(string value) => Http(value)?.Host is { } host
        ? host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host : "Source";

    [GeneratedRegex(@"^/embed/[A-Za-z0-9_-]{11}$")] private static partial Regex YouTubePath();
    [GeneratedRegex(@"^/video/[0-9]+$")] private static partial Regex VimeoPath();
}
