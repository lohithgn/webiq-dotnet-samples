using System.CommandLine;
using System.CommandLine.Parsing;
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
        var mode = new Option<string>("--mode")
        {
            Description = "lite prioritizes speed; advanced prioritizes comprehensiveness.",
            HelpName = "lite|advanced",
            DefaultValueFactory = _ => "lite"
        };
        // A fixed message, because the rejected value could be a misplaced claim.
        mode.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string>() is not ("lite" or "advanced"))
                result.AddError("Mode must be lite or advanced.");
        });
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
        // Unmatched words are reported by InputError, which doesn't echo them.
        command.TreatUnmatchedTokensAsErrors = false;
        command.SetAction((result, token) => InspectAsync(
            result.GetValue(claim), result.GetValue(mode)!, result.GetValue(language)!, result.GetValue(region)!,
            output, error, interactive, config, client, token));

        var parsed = command.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (InputError(parsed) is { } message)
        {
            error.MarkupLineInterpolated($"[red]Error:[/] {message}");
            return Task.FromResult(1);
        }
        var invocation = new InvocationConfiguration { Output = output.Profile.Out.Writer, Error = error.Profile.Out.Writer };
        return parsed.InvokeAsync(invocation, cancellationToken);
    }

    // System.CommandLine takes an unknown "--typo" as an argument and lets an option without a value consume
    // the next flag. Like the original parser, treat "-" tokens (other than a lone "-") before a "--" separator
    // as options and require each use of a value option to have its own value. Messages never echo the claim.
    private static string? InputError(ParseResult result)
    {
        var tokens = result.Tokens.TakeWhile(token => token.Type != TokenType.DoubleDash).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == TokenType.Argument && tokens[i].Value.StartsWith('-') && tokens[i].Value != "-")
                return "Unrecognized option or missing option value. Use --help to see the options.";
            var option = result.CommandResult.Command.Options.FirstOrDefault(option => option.Name == tokens[i].Value);
            if (tokens[i].Type == TokenType.Option && option?.Arity.MinimumNumberOfValues > 0 &&
                (i + 1 == tokens.Count || tokens[i + 1].Type != TokenType.Argument))
                return $"{option.Name} requires a value.";
        }
        return result.UnmatchedTokens.Count > 0
            ? "Enter only one claim. Put quotes around a claim that contains spaces."
            : null;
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
