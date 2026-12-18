namespace WebIqClaimCheck.Tests;

public sealed class CliTests
{
    [Theory]
    [InlineData("--help", false, null, 0, "--mode")]
    [InlineData("claim", false, "k", 1, "interactive terminal")]
    [InlineData("claim", true, null, 1, "WEBIQ_API_KEY")]
    [InlineData("--mode=deep", true, "k", 2, "Mode must be lite or advanced")]
    [InlineData("--region=US", true, "k", 1, "No claim was entered")]
    public async Task HelpAndInputErrorsDoNotCallTheService(string arg, bool interactive, string? key, int code, string message)
    {
        using var service = new FakeService();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = await ClaimCheckCli.RunAsync([arg], TextReader.Null, output, error, interactive, () => key, service.Client);
        Assert.Equal(code, result);
        Assert.Contains(message, code == 0 ? output.ToString() : error.ToString());
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task InteractivePromptProducesAnEvidenceReportFromOneResponse()
    {
        var evidence = string.Concat(Enumerable.Repeat("Synthetic evidence. ", 50));
        var response = EvidenceTests.Results(EvidenceTests.Result(evidence, "https://example.com/synthetic-source"));
        using var service = new FakeService(FakeService.Reply(200, response.GetRawText()));
        using var input = new StringReader("Synthetic claim");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await ClaimCheckCli.RunAsync([], input, output, error, true, () => "test-key", service.Client);
        Assert.Equal(0, code);
        Assert.Contains("Paste one claim (1-1,000 characters): ", output.ToString());
        Assert.Contains("Title https://example.com/synthetic-source", output.ToString());
        Assert.Contains("999 characters returned, 199 shown", output.ToString());
        Assert.Equal("Synthetic claim", Assert.Single(service.Calls).Body.GetProperty("query").GetString());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task CancellationIsNotRetried()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var service = new FakeService();
        using var input = new StringReader("claim");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await ClaimCheckCli.RunAsync([], input, output, error, true, () => "test-key", service.Client, cancellation.Token);
        Assert.Equal(130, code);
        Assert.Contains("Cancelled.", error.ToString());
        Assert.Empty(service.Calls);
        Assert.Empty(service.Delays);
    }
}
