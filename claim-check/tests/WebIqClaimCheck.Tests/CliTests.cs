using Microsoft.Extensions.Configuration;
using Spectre.Console.Testing;

namespace WebIqClaimCheck.Tests;

public sealed class CliTests
{
    internal static TestConsole Console() => new TestConsole().Width(240);

    private static IConfiguration ApiKey(string? key) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [Settings.ApiKeyName] = key }).Build();

    [Theory]
    [InlineData("--help", false, null, 0, "--mode")]
    [InlineData("claim", false, "k", 1, "interactive terminal")]
    [InlineData("@claim", false, "k", 1, "interactive terminal")]
    [InlineData("-", false, "k", 1, "interactive terminal")]
    [InlineData("claim", true, null, 1, "WEBIQ_API_KEY")]
    [InlineData("--mode=deep", true, "k", 1, "Mode must be lite or advanced")]
    [InlineData("--region=US", true, "k", 1, "No claim was entered")]
    public async Task HelpAndInputErrorsDoNotCallTheService(string arg, bool interactive, string? key, int code, string message)
    {
        using var service = new FakeService();
        using var output = Console();
        using var error = Console();
        var result = await ClaimCheckCli.RunAsync([arg], output, error, interactive, ApiKey(key), service.Client);
        Assert.Equal(code, result);
        Assert.Contains(message, code == 0 ? output.Output : error.Output);
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task OptionTyposAndUnquotedClaimsAreRejectedWithoutEchoingTheClaim()
    {
        using var service = new FakeService();
        using var output = Console();
        using var error = Console();
        Assert.Equal(1, await ClaimCheckCli.RunAsync(["--regoin", "US"], output, error, true, ApiKey("k"), service.Client));
        Assert.Contains("Unrecognized option", error.Output);
        Assert.Equal(1, await ClaimCheckCli.RunAsync(["--region", "--help"], output, error, true, ApiKey("k"), service.Client));
        Assert.Equal(1, await ClaimCheckCli.RunAsync(["--region", "-h"], output, error, true, ApiKey("k"), service.Client));
        Assert.Equal(1, await ClaimCheckCli.RunAsync(["-regoin"], output, error, true, ApiKey("k"), service.Client));
        Assert.Equal(1, await ClaimCheckCli.RunAsync(["first", "PRIVATE-WORDS"], output, error, true, ApiKey("k"), service.Client));
        Assert.Contains("Enter only one claim", error.Output);
        Assert.DoesNotContain("PRIVATE", error.Output + output.Output);
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task InteractivePromptProducesAnEvidenceReportFromOneResponse()
    {
        var evidence = string.Concat(Enumerable.Repeat("Synthetic evidence. ", 50));
        var response = EvidenceTests.Results(EvidenceTests.Result(evidence, "https://example.com/synthetic-source"));
        using var service = new FakeService(FakeService.Reply(200, response.GetRawText()));
        using var output = Console().Interactive();
        output.Input.PushTextWithEnter("Synthetic claim");
        using var error = Console();
        var code = await ClaimCheckCli.RunAsync([], output, error, true, ApiKey("test-key"), service.Client);
        Assert.Equal(0, code);
        Assert.Contains("Paste one claim (1-1,000 characters):", output.Output);
        Assert.Contains("Title https://example.com/synthetic-source", output.Output);
        Assert.Contains("999 characters returned, 199 shown", output.Output);
        Assert.Equal("Synthetic claim", Assert.Single(service.Calls).Body.GetProperty("query").GetString());
        Assert.Equal("", error.Output);
    }

    [Fact]
    public async Task PromptRejectsAnOverlongClaimAndAsksAgain()
    {
        var response = EvidenceTests.Results(EvidenceTests.Result("Synthetic evidence.", "https://example.com/synthetic-source"));
        using var service = new FakeService(FakeService.Reply(200, response.GetRawText()));
        using var output = Console().Interactive();
        output.Input.PushTextWithEnter(new string('x', 1001));
        output.Input.PushTextWithEnter("Short claim");
        using var error = Console();
        var code = await ClaimCheckCli.RunAsync([], output, error, true, ApiKey("test-key"), service.Client);
        Assert.Equal(0, code);
        Assert.Contains("between 1 and 1,000 characters", output.Output);
        Assert.Equal("Short claim", Assert.Single(service.Calls).Body.GetProperty("query").GetString());
    }

    [Fact]
    public async Task CancellationIsNotRetried()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var service = new FakeService();
        using var output = Console().Interactive();
        output.Input.PushTextWithEnter("claim");
        using var error = Console();
        var code = await ClaimCheckCli.RunAsync([], output, error, true, ApiKey("test-key"), service.Client, cancellation.Token);
        Assert.Equal(130, code);
        Assert.Contains("Cancelled.", error.Output);
        Assert.Empty(service.Calls);
        Assert.Empty(service.Delays);
    }
}
