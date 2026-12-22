// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace WebIqVendorQuestionnaire;

internal static class Cli
{
    private const string Usage = "Usage: WebIqVendorQuestionnaire [--vendor FILE] [--questions FILE] [--live-crawl]";
    private const string Help = """
        Pre-fill a vendor security questionnaire from the vendor's public pages
        with Web IQ Browse passages. No model is called and nothing is saved.

          -h, --help         Show this help and exit.
          --vendor FILE      Vendor name and public page URLs (default: vendor.json).
          --questions FILE   Questionnaire questions (default: questions.json).
          --live-crawl       Request a live crawl for pages not in the Web IQ index.
        """;
    private static readonly string[] OptionNames = ["--help", "--vendor", "--questions", "--live-crawl"];

    internal static async Task<int> RunAsync(string[] args, bool isInteractive, IConfiguration config,
        IAnsiConsole output, IAnsiConsole error, Func<HttpClient> createHttpClient, CancellationToken cancellationToken = default)
    {
        try
        {
            Options options;
            try
            {
                options = Parse(args);
            }
            catch (FormatException formatError)
            {
                error.WriteLine(Usage);
                WriteError(error, formatError.Message);
                return 2;
            }
            if (options.Help)
            {
                output.WriteLine(Usage);
                output.WriteLine();
                output.WriteLine(Help);
                return 0;
            }

            if (!isInteractive)
                throw new ArgumentException("Run in an interactive terminal. Redirecting or piping the output is " +
                    "disabled; this sample does not save results.");
            var apiKey = config[Settings.ApiKeyName];
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("Set WEBIQ_API_KEY to a Web IQ API key with Browse access, as a .NET user secret, an environment variable, or in appsettings.json.");
            var vendor = Config.LoadVendor(options.VendorPath);
            var questions = Config.LoadQuestions(options.QuestionsPath);
            Config.CheckRequestCount(vendor, questions);

            using var http = createHttpClient();
            var client = new BrowseClient(apiKey, http);
            var rows = await WithProgressAsync(error, progress => Questionnaire.CollectAsync(client, vendor,
                questions, options.LiveCrawl, progress, cancellationToken));
            var results = Questionnaire.BuildResults(questions, rows);
            cancellationToken.ThrowIfCancellationRequested();

            // For each answer, ModelInput.Build(answer.Question, answer.Pages) prepares your prompt.
            // If you add a model call here, use ModelInput.CheckAnswer before showing a draft.
            Display.Render(vendor, results, output, options.LiveCrawl);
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

    private static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i].Split('=', 2);
            var name = argument[0];
            var matches = name.Length > 2
                ? OptionNames.Where(option => option.StartsWith(name, StringComparison.Ordinal)).ToArray() : [];
            var resolved = name == "-h" ? "--help" : matches.Length == 1 ? matches[0] : "";
            switch (resolved)
            {
                case "--help" when argument.Length == 1:
                    return options with { Help = true };
                case "--live-crawl" when argument.Length == 1:
                    options = options with { LiveCrawl = true };
                    break;
                case "--vendor":
                case "--questions":
                    if (argument.Length == 1 && (i + 1 == args.Length || args[i + 1].StartsWith('-')))
                        throw new FormatException($"{resolved} expects a file path.");
                    var path = argument.Length == 2 ? argument[1] : args[++i];
                    options = resolved == "--vendor"
                        ? options with { VendorPath = path } : options with { QuestionsPath = path };
                    break;
                default:
                    throw new FormatException("Unrecognized arguments. Use --help to see the options.");
            }
        }
        return options;
    }

    private sealed record Options(string VendorPath = "vendor.json", string QuestionsPath = "questions.json",
        bool LiveCrawl = false, bool Help = false);
}
