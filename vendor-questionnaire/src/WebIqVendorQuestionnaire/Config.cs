// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;

namespace WebIqVendorQuestionnaire;

internal sealed record VendorPage(string Title, string Url);
internal sealed record Vendor(string Name, IReadOnlyList<VendorPage> Pages);

internal static class Config
{
    private const int MaxPages = 10;
    private const int MaxQuestions = 20;
    private const int MaxRequests = 100;
    internal const int MaxQuestionLength = 1_000;

    internal static Vendor LoadVendor(string path)
    {
        var data = ReadJson(path);
        var file = Path.GetFileName(path);
        var name = data.Get("name").Text();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException($"{file}: set \"name\" to the vendor's name.");

        var pages = data.Get("pages");
        if (pages.ValueKind != JsonValueKind.Array || pages.GetArrayLength() is < 1 or > MaxPages)
            throw new ArgumentException($"{file}: list between 1 and {MaxPages} pages.");

        List<VendorPage> result = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var page in pages.EnumerateArray())
        {
            var index = result.Count + 1;
            if (page.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"{file}: page {index} must be an object with a url.");

            var url = page.Get("url").Text();
            if (url is null || !url.StartsWith("https://", StringComparison.Ordinal) || url.Any(char.IsWhiteSpace))
                throw new ArgumentException($"{file}: page {index} needs an https:// url.");

            var fragment = url.IndexOf('#');
            if (fragment >= 0)
                url = url[..fragment];
            if (!seen.Add(url))
                throw new ArgumentException($"{file}: page {index} repeats {url}.");

            var title = page.Get("title");
            if (title.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
                throw new ArgumentException($"{file}: page {index} title must be text.");
            result.Add(new VendorPage(title.Text()?.Trim() ?? "", url));
        }

        return new Vendor(name.Trim(), result);
    }

    internal static string[] LoadQuestions(string path)
    {
        var data = ReadJson(path);
        var file = Path.GetFileName(path);
        var questions = data.Get("questions");
        if (questions.ValueKind != JsonValueKind.Array || questions.GetArrayLength() is < 1 or > MaxQuestions)
            throw new ArgumentException($"{file}: list between 1 and {MaxQuestions} questions.");

        var result = new string[questions.GetArrayLength()];
        var index = 0;
        foreach (var item in questions.EnumerateArray())
        {
            var question = item.Text()?.Trim();
            if (question is null || question.CharacterCount() is < 1 or > MaxQuestionLength)
                throw new ArgumentException($"{file}: question {index + 1} must contain between 1 and 1,000 characters.");
            result[index++] = question;
        }

        return result;
    }

    internal static int CheckRequestCount(Vendor vendor, IReadOnlyList<string> questions)
    {
        var count = vendor.Pages.Count * questions.Count;
        if (count > MaxRequests)
            throw new ArgumentException(
                $"{questions.Count} questions x {vendor.Pages.Count} pages is {count} Browse requests; " +
                $"this sample allows at most {MaxRequests} per run.");
        return count;
    }

    private static JsonElement ReadJson(string path)
    {
        JsonElement data;
        try
        {
            using var stream = File.OpenRead(path);
            data = JsonSerializer.Deserialize<JsonElement>(stream);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ArgumentException($"{path} was not found. Run from the sample's directory.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ArgumentException($"{Path.GetFileName(path)} is not valid JSON.");
        }

        if (data.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"{Path.GetFileName(path)} must contain a JSON object.");
        return data;
    }
}

internal static class JsonFields
{
    internal static JsonElement Get(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
            ? property : default;

    internal static string? Text(this JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
