namespace WebIqClaimCheck;

internal static class ClaimCheckCli
{
    private const string Usage = "Usage: webiq-claim-check [--mode lite|advanced] [--language CODE] [--region CODE] [claim]";

    public static async Task<int> RunAsync(
        string[] args, TextReader input, TextWriter output, TextWriter error, bool interactive,
        Func<string?> getApiKey, AutoClient client, CancellationToken cancellationToken = default)
    {
        string? claim = null;
        var mode = "lite";
        var language = "en";
        var region = "US";
        var positionalOnly = false;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!positionalOnly && arg == "--")
            {
                positionalOnly = true;
                continue;
            }

            if (!positionalOnly && arg is "--help" or "-h")
            {
                output.WriteLine(Usage);
                output.WriteLine("""

                    Inspect current Auto evidence for a claim without a model or saved results.
                      claim       A statement to inspect; omitted means prompt for it.
                      --mode      lite prioritizes speed; advanced prioritizes comprehensiveness (default: lite).
                      --language  Two-letter interface language (default: en).
                      --region    Two-letter market region (default: US).
                    """);
                return 0;
            }

            if (!positionalOnly && arg.StartsWith('-') && arg != "-")
            {
                var separator = arg.IndexOf('=');
                var option = separator < 0 ? arg : arg[..separator];
                if (option is not ("--mode" or "--language" or "--region"))
                    return OptionError(error, $"Unrecognized option: {option}");
                if (separator < 0 && (i + 1 == args.Length || args[i + 1].StartsWith('-')))
                    return OptionError(error, $"{option} requires a value.");
                var value = separator < 0 ? args[++i] : arg[(separator + 1)..];
                switch (option)
                {
                    case "--mode":
                        if (value is not ("lite" or "advanced"))
                            return OptionError(error, "Mode must be lite or advanced.");
                        mode = value;
                        break;
                    case "--language":
                        language = value;
                        break;
                    case "--region":
                        region = value;
                        break;
                }
            }
            else if (claim is null)
            {
                claim = arg;
            }
            else
            {
                return OptionError(error, "Enter only one claim.");
            }
        }

        try
        {
            if (!interactive)
                throw new ArgumentException("Run in an interactive terminal. Redirecting or piping retrieved evidence is disabled; this sample does not save results.");
            var apiKey = getApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException(AutoClient.MissingKey);
            if (claim is null)
            {
                output.Write("Paste one claim (1-1,000 characters): ");
                output.Flush();
                // Console.In can block synchronously even through ReadLineAsync.
                claim = await Task.Run(input.ReadLine, cancellationToken).WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (claim is null)
                    throw new ArgumentException("No claim was entered. Run again in an interactive terminal.");
            }

            var response = await client.SearchAsync(apiKey, claim, mode, language, region, cancellationToken);
            var selection = Evidence.Select(response);
            foreach (var warning in selection.Warnings)
                error.WriteLine($"Warning: {warning}");
            EvidenceDisplay.Render(claim, selection, output, DateTimeOffset.UtcNow);
            return 0;
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
        catch (AutoException ex)
        {
            error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("\nCancelled.");
            return 130;
        }
        catch (IOException)
        {
            error.WriteLine("Error: Could not read from or write to the terminal.");
            return 1;
        }
    }

    private static int OptionError(TextWriter error, string message)
    {
        error.WriteLine(Usage);
        error.WriteLine($"Error: {message}");
        return 2;
    }
}
