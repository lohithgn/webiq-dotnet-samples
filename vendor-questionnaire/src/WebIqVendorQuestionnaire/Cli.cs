// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace WebIqVendorQuestionnaire;

internal static class Cli
{
    internal static Task<int> RunAsync(string[] args, bool isInteractive, IConfiguration config,
        IAnsiConsole output, IAnsiConsole error, Func<HttpClient> createHttpClient, CancellationToken cancellationToken = default)
    {
        var vendor = new Option<string>("--vendor")
        {
            Description = "Vendor name and public page URLs.",
            HelpName = "FILE",
            DefaultValueFactory = _ => "vendor.json"
        };
        var questions = new Option<string>("--questions")
        {
            Description = "Questionnaire questions.",
            HelpName = "FILE",
            DefaultValueFactory = _ => "questions.json"
        };
        var liveCrawl = new Option<bool>("--live-crawl")
        {
            Description = "Request a live crawl for pages not in the Web IQ index."
        };
        var command = new RootCommand("""
            Pre-fill a vendor security questionnaire from the vendor's public pages
            with Web IQ Browse passages. No model is called and nothing is saved.
            """)
        {
            vendor, questions, liveCrawl
        };
        command.SetAction((result, token) => FillAsync(result.GetValue(vendor)!, result.GetValue(questions)!,
            result.GetValue(liveCrawl), isInteractive, config, output, error, createHttpClient, token));

        var parsed = command.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (InputError(parsed) is { } message)
        {
            WriteError(error, message);
            return Task.FromResult(1);
        }
        var invocation = new InvocationConfiguration { Output = output.Profile.Out.Writer, Error = error.Profile.Out.Writer };
        return parsed.InvokeAsync(invocation, cancellationToken);
    }

    // System.CommandLine takes an unknown "--typo" as an argument and lets an option without a value consume
    // the next flag. Like the original parser, treat "--" tokens before a "--" separator as options and
    // require each use of a value option to have its own value.
    private static string? InputError(ParseResult result)
    {
        var tokens = result.Tokens.TakeWhile(token => token.Type != TokenType.DoubleDash).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == TokenType.Argument && tokens[i].Value.StartsWith("--", StringComparison.Ordinal))
                return "Unrecognized option or missing option value. Use --help to see the options.";
            var option = result.CommandResult.Command.Options.FirstOrDefault(option => option.Name == tokens[i].Value);
            if (tokens[i].Type == TokenType.Option && option?.Arity.MinimumNumberOfValues > 0 &&
                (i + 1 == tokens.Count || tokens[i + 1].Type != TokenType.Argument))
                return $"{option.Name} expects a file path.";
        }
        return null;
    }

    private static async Task<int> FillAsync(string vendorPath, string questionsPath, bool liveCrawl, bool isInteractive,
        IConfiguration config, IAnsiConsole output, IAnsiConsole error, Func<HttpClient> createHttpClient,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!isInteractive)
                throw new ArgumentException("Run in an interactive terminal. Redirecting or piping the output is " +
                    "disabled; this sample does not save results.");
            var apiKey = config[Settings.ApiKeyName];
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("Set WEBIQ_API_KEY to a Web IQ API key with Browse access, as a .NET user secret, an environment variable, or in appsettings.json.");
            var vendor = Config.LoadVendor(vendorPath);
            var questions = Config.LoadQuestions(questionsPath);
            Config.CheckRequestCount(vendor, questions);

            using var http = createHttpClient();
            var client = new BrowseClient(apiKey, http);
            var rows = await WithProgressAsync(error, progress => Questionnaire.CollectAsync(client, vendor,
                questions, liveCrawl, progress, cancellationToken));
            var results = Questionnaire.BuildResults(questions, rows);
            cancellationToken.ThrowIfCancellationRequested();

            // For each answer, ModelInput.Build(answer.Question, answer.Pages) prepares your prompt.
            // If you add a model call here, use ModelInput.CheckAnswer before showing a draft.
            Display.Render(vendor, results, output, liveCrawl);
            return 0;
        }
        catch (Exception exception) when (exception is BrowseException or ArgumentException)
        {
            WriteError(error, exception.Message);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine();
            error.WriteLine("Cancelled.");
            return 130;
        }
        catch (IOException)
        {
            return 1; // The terminal output stream is no longer available.
        }
    }

    // An interactive terminal gets a spinner; otherwise each progress message is written on its own line.
    private static async Task<T> WithProgressAsync<T>(IAnsiConsole console, Func<Action<string>, Task<T>> work)
    {
        if (!console.Profile.Capabilities.Interactive)
            return await work(message => console.Write(new Text(message + Environment.NewLine, Color.Grey)));

        return await console.Status().Spinner(Spinner.Known.Dots).SpinnerStyle(Style.Parse("blue"))
            .StartAsync("Preparing Browse requests...", context =>
                work(message => context.Status(Markup.Escape(message))));
    }

    internal static void WriteError(IAnsiConsole console, string message)
    {
        var line = new Paragraph();
        line.Append("Error: ", new Style(Color.Red, decoration: Decoration.Bold));
        line.Append(message + Environment.NewLine);
        console.Write(line);
    }

}
