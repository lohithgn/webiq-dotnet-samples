using System.CommandLine;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace WebIqClaimCheck;

internal static class ClaimCheckCli
{
    public static Task<int> RunAsync(
        string[] args, IAnsiConsole output, IAnsiConsole error, bool interactive,
        IConfiguration config, AutoClient client, CancellationToken cancellationToken = default)
    {
        var claim = new Argument<string?>("claim")
        {
            Description = "A statement to inspect; omitted means prompt for it.",
            Arity = ArgumentArity.ZeroOrOne
        };
        claim.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string?>() is { } value && value.StartsWith('-'))
                result.AddError($"Unrecognized option '{value}'.");
        });
        var mode = new Option<string>("--mode")
        {
            Description = "lite prioritizes speed; advanced prioritizes comprehensiveness.",
            DefaultValueFactory = _ => "lite"
        };
        mode.AcceptOnlyFromAmong("lite", "advanced");
        var language = new Option<string>("--language")
        {
            Description = "Two-letter interface language.",
            DefaultValueFactory = _ => "en"
        };
        var region = new Option<string>("--region")
        {
            Description = "Two-letter market region.",
            DefaultValueFactory = _ => "US"
        };

        var command = new RootCommand("Inspect current Auto evidence for a claim without a model or saved results.")
        {
            claim, mode, language, region
        };
        // The library would echo extra words of an unquoted claim; report a fixed message instead.
        command.TreatUnmatchedTokensAsErrors = false;
        command.SetAction((result, token) =>
        {
            if (result.UnmatchedTokens.Count > 0)
            {
                error.MarkupLine("[red]Error:[/] Enter only one claim. Put quotes around a claim that contains spaces.");
                return Task.FromResult(1);
            }
            return InspectAsync(
                result.GetValue(claim), result.GetValue(mode)!, result.GetValue(language)!, result.GetValue(region)!,
                output, error, interactive, config, client, token);
        });

        var invocation = new InvocationConfiguration { Output = output.Profile.Out.Writer, Error = error.Profile.Out.Writer };
        return command.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null })
            .InvokeAsync(invocation, cancellationToken);
    }

    private static async Task<int> InspectAsync(
        string? claim, string mode, string language, string region, IAnsiConsole output, IAnsiConsole error,
        bool interactive, IConfiguration config, AutoClient client, CancellationToken cancellationToken)
    {
        try
        {
            if (!interactive)
                throw new ArgumentException("Run in an interactive terminal. Redirecting or piping retrieved evidence is disabled; this sample does not save results.");
            var apiKey = config[Settings.ApiKeyName];
            if (PythonCompat.IsBlank(apiKey))
                throw new ArgumentException(AutoClient.MissingKey);
            if (claim is null)
            {
                if (!output.Profile.Capabilities.Interactive)
                    throw new ArgumentException("No claim was entered. Run again in an interactive terminal.");
                claim = await new TextPrompt<string>("Paste one claim [grey](1-1,000 characters)[/]:")
                    .Validate(text => TerminalText.Count(PythonCompat.Strip(text)) is >= 1 and <= 1000
                        ? ValidationResult.Success()
                        : ValidationResult.Error("[red]The claim must contain between 1 and 1,000 characters.[/]"))
                    .ShowAsync(output, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            var response = await output.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync($"Searching Web IQ Auto ({mode})...",
                    _ => client.SearchAsync(apiKey, claim, mode, language, region, cancellationToken));
            var selection = Evidence.Select(response);
            foreach (var warning in selection.Warnings)
                error.MarkupLineInterpolated($"[yellow]Warning:[/] {warning}");
            EvidenceDisplay.Render(claim, selection, output, DateTimeOffset.UtcNow);
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or AutoException)
        {
            error.MarkupLineInterpolated($"[red]Error:[/] {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine();
            error.MarkupLine("[yellow]Cancelled.[/]");
            return 130;
        }
        catch (IOException)
        {
            error.MarkupLine("[red]Error:[/] Could not read from or write to the terminal.");
            return 1;
        }
    }

}
