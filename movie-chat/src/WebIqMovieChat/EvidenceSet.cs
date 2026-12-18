using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WebIqMovieChat;

public static class EvidenceSet
{
    public const int MaxContent = 3000;

    public static IReadOnlyList<Evidence> Merge(IEnumerable<Evidence> sources, int maxSources)
    {
        var byUrl = new Dictionary<string, Evidence>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (!byUrl.TryGetValue(source.Url, out var previous))
            {
                byUrl.Add(source.Url, source);
                continue;
            }

            var distinct = new Dictionary<string, Passage>(StringComparer.Ordinal);
            foreach (var item in new[] { previous, source })
            foreach (var passage in item.Passages ?? [new(item.Query, item.Content)])
            {
                var fingerprint = passage.Fingerprint ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passage.Content)));
                distinct.TryAdd(fingerprint, passage with { Fingerprint = fingerprint });
            }

            var retained = distinct.Values.TakeLast(8).ToArray();
            var remaining = MaxContent - (retained.Length - 1) * 2;
            var byLength = Enumerable.Range(0, retained.Length).OrderBy(i => retained[i].Content.Length).ToArray();
            for (var i = 0; i < byLength.Length; i++)
            {
                var index = byLength[i];
                var content = retained[index].Content.Limit(remaining / (byLength.Length - i));
                retained[index] = retained[index] with { Content = content };
                remaining -= content.Length;
            }
            byUrl[source.Url] = previous with
            {
                Content = string.Join("\n\n", retained.Select(passage => passage.Content)),
                Passages = retained,
                AssociatedQueries = previous.Queries().Union(source.Queries(), StringComparer.Ordinal).ToArray(),
                Media = previous.Media ?? source.Media,
                ContentSource = previous.ContentSource ?? source.ContentSource,
                UpdatedAt = source.UpdatedAt ?? previous.UpdatedAt
            };
        }

        var groups = byUrl.Values.GroupBy(source => source.Query).Select(group => group.ToArray()).ToArray();
        var selected = new List<Evidence>();
        for (var row = 0; selected.Count < maxSources && groups.Any(group => row < group.Length); row++)
        {
            foreach (var group in groups)
            {
                if (row < group.Length)
                    selected.Add(group[row] with { Id = selected.Count + 1 });
                if (selected.Count == maxSources)
                    break;
            }
        }
        return selected;
    }

    public static IEnumerable<Evidence> Normalize(JsonElement result, string query)
    {
        var evidence = result.Field("evidence");
        var citations = result.Field("citations");
        var type = evidence.Text("type");
        var content = evidence.Field("content");
        var prose = content.Text();
        if (citations.ValueKind != JsonValueKind.Array || content.Field("isAdult").ValueKind == JsonValueKind.True)
            yield break;
        if (type is "text" or "text/news" ? string.IsNullOrWhiteSpace(prose) :
            type is not ("media/image" or "media/video") || content.ValueKind != JsonValueKind.Object)
            yield break;

        foreach (var citation in citations.EnumerateArray())
        {
            var title = citation.Text("title")?.Trim();
            var url = SafeUrls.Http(citation.Text("url"));
            if (string.IsNullOrEmpty(title) || url is null || citation.Field("isAdult").ValueKind == JsonValueKind.True)
                continue;

            Media? media = null;
            if (type is "media/image" or "media/video")
            {
                var thumbnail = SafeUrls.Media(content.Text("thumbnailUrl"))?.AbsoluteUri;
                if (type == "media/image")
                {
                    var image = SafeUrls.Media(content.Text("url") ?? url.AbsoluteUri);
                    if (image is null)
                        continue;
                    url = SafeUrls.Http(citation.Text("hostPageUrl")) ?? url;
                    media = new("image", ImageUrl: image.AbsoluteUri, ThumbnailUrl: thumbnail);
                }
                else
                {
                    var player = content.Field("allowHttpsEmbedding").ValueKind == JsonValueKind.False ? null :
                        SafeUrls.Player(content.Text("embeddingUrl"))?.AbsoluteUri;
                    media = new("video", ThumbnailUrl: thumbnail, EmbeddingUrl: player);
                }
            }
            var text = prose ?? string.Join("\n",
                new[] { content.Text("caption"), content.Text("description"), content.Text("summary") }
                    .OfType<string>().Prepend($"{type}: {title}"));
            yield return new(0, title, url.AbsoluteUri, text.Trim().Limit(MaxContent), query,
                citation.Text("contentSource"), citation.Text("lastUpdatedAt"), media);
        }
    }
}
