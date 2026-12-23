// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Spectre.Console.Testing;

namespace WebIqVendorQuestionnaire.Tests;

public sealed class CliConfigTests
{
    private static string VendorFile => Path.Combine(AppContext.BaseDirectory, "vendor.json");
    private static string QuestionsFile => Path.Combine(AppContext.BaseDirectory, "questions.json");

    [Fact]
    public void CheckedInFilesProduceFortyRequests()
    {
        Assert.Equal(40, Config.CheckRequestCount(Config.LoadVendor(VendorFile), Config.LoadQuestions(QuestionsFile)));
    }

    [Fact]
    public void VendorNamesAndTitlesAreTrimmedAndFragmentsRemoved()
    {
        using var file = new JsonFile("""
            {"name":" Contoso ", "pages":[{"title":" Trust ", "url":"https://example.com/trust#summary"}]}
            """);
        var vendor = Config.LoadVendor(file.Path);
        Assert.Equal("Contoso", vendor.Name);
        Assert.Equal(new VendorPage("Trust", "https://example.com/trust"), Assert.Single(vendor.Pages));
    }

    [Theory]
    [InlineData("""{"pages":[{"url":"https://example.com"}]}""")]
    [InlineData("""{"name":"Vendor","pages":[]}""")]
    [InlineData("""{"name":"Vendor","pages":[{"url":"http://example.com"}]}""")]
    [InlineData("""{"name":"Vendor","pages":[{"url":"https://example.com/a b"}]}""")]
    [InlineData("""{"name":"Vendor","pages":[{"url":"https://example.com#a"},{"url":"https://example.com#b"}]}""")]
    [InlineData("""{"name":"Vendor","pages":["https://example.com"]}""")]
    [InlineData("""{"name":"Vendor","pages":[{"url":"https://example.com","title":null}]}""")]
    public void InvalidVendorFilesAreRejected(string json)
    {
        using var file = new JsonFile(json);
        Assert.Throws<ArgumentException>(() => Config.LoadVendor(file.Path));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"questions":[]}""")]
    [InlineData("""{"questions":["  "]}""")]
    [InlineData("""{"questions":[42]}""")]
    public void InvalidQuestionFilesAreRejected(string json)
    {
        using var file = new JsonFile(json);
        Assert.Throws<ArgumentException>(() => Config.LoadQuestions(file.Path));
    }

    [Fact]
    public void QuestionsAreLimitedByCharactersNotUtf16CodeUnits()
    {
        var question = string.Concat(Enumerable.Repeat("\U0001F510", 1000));
        using var valid = new JsonFile(JsonSerializer.Serialize(new { questions = new[] { " " + question + " " } }));
        using var invalid = new JsonFile(JsonSerializer.Serialize(new { questions = new[] { question + "x" } }));
        Assert.Equal(question, Assert.Single(Config.LoadQuestions(valid.Path)));
        Assert.Contains("1,000 characters", Assert.Throws<ArgumentException>(() => Config.LoadQuestions(invalid.Path)).Message);
    }

    [Fact]
    public void MissingMalformedAndNonobjectFilesHaveUsefulErrors()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        Assert.Contains("not found", Assert.Throws<ArgumentException>(() => Config.LoadVendor(missing)).Message);
        using var bad = new JsonFile("{");
        Assert.Contains("not valid JSON", Assert.Throws<ArgumentException>(() => Config.LoadQuestions(bad.Path)).Message);
        using var array = new JsonFile("[]");
        Assert.Contains("must contain a JSON object", Assert.Throws<ArgumentException>(() => Config.LoadQuestions(array.Path)).Message);
    }

    [Fact]
    public void RequestCountAllowsOneHundredButNotMore()
    {
        var vendor = new Vendor("Contoso", Enumerable.Range(0, 10).Select(i =>
            new VendorPage("", $"https://example.com/{i}")).ToArray());
        var questions = Enumerable.Repeat("q", 11).ToArray();
        Assert.Equal(100, Config.CheckRequestCount(vendor, questions[..10]));
        Assert.Contains("at most 100", Assert.Throws<ArgumentException>(() => Config.CheckRequestCount(vendor, questions)).Message);
    }

    [Theory]
    [InlineData("--help", 0, "--live-crawl")]
    [InlineData("-h", 0, "--live-crawl")]
    [InlineData("--unknown", 1, "Unrecognized option")]
    [InlineData("--vendor", 1, "--vendor expects a file path")]
    [InlineData("--vendor --live-crawl", 1, "Unrecognized option")]
    public async Task HelpAndInvalidOptionsDoNotRequireTheKeyOrOpenHttp(string option, int expected, string message)
    {
        var (output, error) = (Terminal(), Terminal());
        Assert.Equal(expected, await Cli.RunAsync(option.Split(' '), false, ApiKey(null),
            output, error, NoHttp));
        Assert.Contains(message, (expected == 0 ? output : error).Output);
    }

    [Theory]
    [InlineData(false, "k", "interactive terminal")]
    [InlineData(true, null, "WEBIQ_API_KEY")]
    [InlineData(true, " ", "WEBIQ_API_KEY")]
    public async Task RefusesRedirectedOutputAndMissingKeysBeforeAnyCall(bool interactive, string? key, string reason)
    {
        var (output, error) = (Terminal(), Terminal());
        Assert.Equal(1, await Cli.RunAsync([], interactive, ApiKey(key), output, error, NoHttp));
        Assert.Contains(reason, error.Output);
        Assert.Equal("", output.Output);
    }

    [Fact]
    public async Task CliRunsTheExampleAgainstMockedBrowse()
    {
        var calls = 0;
        var (output, error) = (Terminal(), Terminal());
        int exitCode = await Cli.RunAsync(["--vendor=" + VendorFile, "--questions", QuestionsFile], true, ApiKey("k"),
            output, error, () => new HttpClient(new FakeHttp((_, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(FakeHttp.Page("Customer data is stored in the region you choose."));
            })));

        Assert.Equal(0, exitCode);
        Assert.Equal(40, calls);
        Assert.Contains("Sending 40 Browse requests", error.Output);
        var text = output.Output;
        Assert.Contains("Vendor: Microsoft (5 pages, 8 questions)", text);
        Assert.Contains("[1] Where is customer data stored", text);
        Assert.Contains("Nothing was saved.", text);
    }

    [Fact]
    public async Task CliReportsCancellationWithoutSendingRequests()
    {
        var (output, error) = (Terminal(), Terminal());
        Assert.Equal(130, await Cli.RunAsync(["--vendor", VendorFile, "--questions", QuestionsFile], true, ApiKey("k"),
            output, error, () => new HttpClient(new FakeHttp((_, _) => throw new InvalidOperationException())),
            new CancellationToken(canceled: true)));
        Assert.Contains("Cancelled.", error.Output);
        Assert.Equal("", output.Output);
    }

    internal static TestConsole Terminal() => new TestConsole().Width(1000);

    private static IConfiguration ApiKey(string? key) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [Settings.ApiKeyName] = key }).Build();

    private static HttpClient NoHttp() => throw new InvalidOperationException("This input must not create an HTTP client.");

    private sealed class JsonFile : IDisposable
    {
        internal JsonFile(string json)
        {
            Path = System.IO.Path.GetTempFileName();
            File.WriteAllText(Path, json);
        }

        internal string Path { get; }
        public void Dispose() => File.Delete(Path);
    }
}
