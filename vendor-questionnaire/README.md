# Web IQ Browse: vendor security questionnaire

This .NET 10 console app ports the [official Microsoft Web IQ Python sample](https://github.com/microsoft/webiq-samples/tree/main/samples/python/vendor-questionnaire). It helps a procurement or security team pre-fill a vendor security questionnaire from a known set of trust, privacy, and security pages. For each question and page, it sends the question as a query to [Browse](https://learn.microsoft.com/en-us/web-iq/reference/browse). The terminal shows the best one or two sources with a short quote, a link, and the crawl date.

Browse fits when you already know which pages to read. It returns matching passages, not whole pages. The app calls the Browse REST API directly, keeps the passages in memory for the current run, and shows where you could pass them to your own model. It doesn't call a model or write result files, database records, caches, or exports.

## Sample output

Output for the example [vendor.json](vendor.json) and [questions.json](questions.json): up to two sources per question with a short quote, link and crawl date, then a summary.

![Vendor questionnaire output for the example vendor and questions](images/vendor-questionnaire-output.png)

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An interactive terminal
- A [Web IQ API key](https://learn.microsoft.com/en-us/web-iq/get-started/quickstart) for an application with Browse access

The app makes one initial Browse request per question and page: **40 requests** for the example (8 questions, 5 pages). Retries and optional live crawls can add requests. Requests incur [Web IQ charges](https://learn.microsoft.com/en-us/web-iq/resources/pricing). No Web IQ SDK, model account, or model deployment is needed.

## Get started

From the repository root, enter the sample directory, store your key, and run the app.

### Local development: .NET user secrets (recommended)

For local development, store the key once as a [.NET user secret](https://learn.microsoft.com/aspnet/core/security/app-secrets). It stays in your user profile, outside the repository, so you don't set it in every shell. This option is a .NET addition to the upstream sample.

```powershell
cd vendor-questionnaire
dotnet user-secrets set WEBIQ_API_KEY "<your Web IQ API key>" --project .\src\WebIqVendorQuestionnaire
dotnet run --project .\src\WebIqVendorQuestionnaire
```

On macOS/Linux, use `./src/WebIqVendorQuestionnaire` for the project path. Check the stored value with `dotnet user-secrets list --project .\src\WebIqVendorQuestionnaire`, and remove it with `dotnet user-secrets remove WEBIQ_API_KEY --project .\src\WebIqVendorQuestionnaire`. User secrets are stored unencrypted. They are a development convenience, not a secret vault.

### Alternative: environment variable

#### Windows (PowerShell)

```powershell
cd vendor-questionnaire
$env:WEBIQ_API_KEY = "<your Web IQ API key>"
dotnet run --project .\src\WebIqVendorQuestionnaire
```

#### macOS/Linux (Bash)

```bash
cd vendor-questionnaire
export WEBIQ_API_KEY="<your Web IQ API key>"
dotnet run --project ./src/WebIqVendorQuestionnaire
```

### Configuration

The app reads `WEBIQ_API_KEY` from [appsettings.json](src/WebIqVendorQuestionnaire/appsettings.json), then .NET user secrets, then environment variables. A later source wins, so an environment variable overrides a user secret, and a user secret overrides `appsettings.json`. A blank environment variable still overrides a secret and is reported as missing.

`appsettings.json` is checked in with the key blank. Leave it blank and use user secrets locally, so the key is never committed.

[vendor.json](vendor.json) lists Microsoft's public trust and compliance pages. [questions.json](questions.json) asks about data location, retention after a contract ends, certifications, encryption, subprocessors, breach notification, deletion requests, and use of customer data for AI training.

Keep keys out of source control and use an approved secret store in production. Web IQ also supports Microsoft Entra ID; see [Authentication](https://learn.microsoft.com/en-us/web-iq/get-started/authentication).

## Use your own vendor and questions

Update [vendor.json](vendor.json) with the vendor's name and up to 10 public `https://` page URLs. Put up to 20 questions in [questions.json](questions.json), each at most 1,000 characters. The sample caps the initial question-by-page requests at 100 per run.

Use pages you're allowed to use. Browse applies robots directives and site policies and reports pages it can't return.

## Options

Pass app options after `dotnet run --project src/WebIqVendorQuestionnaire --`.

| App options | Behavior |
| --- | --- |
| None | Use pages already in the Web IQ index. |
| `--live-crawl` | Request a crawl for pages missing from the index. |
| `--vendor other-vendor.json --questions other-questions.json` | Use a different vendor file, question file, or both. |
| `--help` | See options without a key or network request. |

Options are parsed with [System.CommandLine](https://learn.microsoft.com/dotnet/standard/commandline/), which also generates the help text and validation messages.

## Request

For each question and page, the app sends a POST to `https://api.microsoft.ai/v3/browse` with `x-apikey`, `Content-Type: application/json`, and `Accept: application/json`:

```json
{
  "url": "<a page from vendor.json>",
  "query": "<a question from questions.json>",
  "contentFormat": "passage",
  "maxLength": 3000,
  "liveCrawl": "none"
}
```

With `--live-crawl`, each request that returned HTTP 404 (not in the index) is sent again with `"liveCrawl": "fallback"`. See [Passages and content formats](https://learn.microsoft.com/en-us/web-iq/concepts/content-formats).

## What Browse returns and what you show

**Browse returns** up to 3,000 characters of passages per question and page. These stay in memory for [model input](#add-your-own-model); the app doesn't print full passage payloads.

**The terminal shows** the results with [Spectre.Console](https://spectreconsole.net/): a header panel with the vendor, page and question counts, the number of initial Browse requests (retries and live-crawl fallbacks can add more), and whether live crawl is on. A spinner runs while the requests are in flight. For each question, each selected source shows its title (a clickable link in terminals that support links), a short quote from the part of the passage that matches the most question words (skipping the page title), the link, and the crawl date. Quotes from the same page share one 200-character budget across the run. When no quote fits, the app still links to the source. Pages that returned no passages are listed in a table, and a summary panel reports the characters received and shown.

```text
╭─Vendor security questionnaire─────────────────────────────────────────────────╮
│ Vendor: Example vendor (5 pages, 8 questions)                                 │
│ Initial Browse requests: 40; live crawl: off                                  │
│ Pre-filled answers for human review. Check each source before you rely on it. │
╰───────────────────────────────────────────────────────────────────────────────╯

──────────────────────────────────────────────────────────────────────────────
[1] Where is customer data stored, and can the customer choose the region?
  Source 1: Example trust page
    "...Synthetic example: customers can choose a storage region."
    https://example.com/trust/data-location
    2,840 characters returned, ready for your model; 57 shown
    Crawled: 2026-11-04T08:00:00Z (2 days ago); last updated: not provided

──────────────────────────────────────────────────────────────────────────────
[2] How long is customer data kept after the contract ends?
  Not found on these pages.

╭─Summary────────────────────────────────────────────────────────────────────╮
│ Browse returned 32 passages (61,200 characters) from 4 page(s), ready as   │
│ model input in this run; 640 characters are shown here.                    │
│ Nothing was saved. Read the original pages before you answer the           │
│ questionnaire.                                                             │
╰────────────────────────────────────────────────────────────────────────────╯
```

This example uses synthetic text and a reserved example domain, not saved API output, and omits colours. Page titles, questions, quotes, and error reasons are printed as plain text, never as Spectre markup. The 200-character limit follows the Use and Display Requirements in the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal). A website owner can set a lower limit that the sample can't detect.

### How sources are picked

The app ranks sources by distinctive question words found in their passages. Common questionnaire terms such as "customer" and "data" don't count. A page must match at least two words (one if the question has only one distinctive word). Words shared by more pages contribute less to the score. The app shows a second source only if it scores at least 75% of the top source. "Not found on these pages" means no passage matched well enough, not that the vendor lacks a capability. Review the sources before relying on an answer.

## Live crawl

Live crawl is off by default. With `--live-crawl`, the app sends `"fallback"` only after HTTP 404, and submits those requests one at a time to respect the lower live-crawl limit.

On HTTP 202, the app waits for the longest of `Retry-After`, JSON `retryAfter`, and its backoff delay, then polls up to three times. The app reports the page without another request if the polling limit is reached, retry guidance is invalid, or the required wait exceeds 60 seconds. The same wait rules apply to live-crawl throttling. `"fallback"` doesn't guarantee a crawl: website restrictions and availability still apply.

## Reliability and errors

The app uses a 10-second connection timeout, 30-second limits for sending the request and receiving headers and for reading the response body, and at most three attempts for retryable failures. It starts at most four indexed requests in parallel, spacing starts by 100 milliseconds to stay below the default rate limit.

It retries transient HTTP 408, 429, 500, 502, 503, and 504 responses and network errors with exponential backoff and jitter. When present, it respects both `Retry-After` and the JSON `retryAfter` field, waiting for the longer interval. Outside the live-crawl cases above, invalid retry guidance or a required wait over 60 seconds stops the run instead of retrying early. It doesn't retry an exhausted daily quota.

| Page outcome | What the app does |
| --- | --- |
| HTTP 404 (not indexed) | Reports the page and suggests `--live-crawl` if not already in use. |
| HTTP 403 (page blocked by site or content policy) | Reports that the page can't be returned. |
| HTTP 520, 523, or 524 (crawl or processing failure) | Reports the page; try again later. |
| Too many live crawls (HTTP 429 `TooManyOnDemandCrawls`, or HTTP 430) | Retries within the limits, then reports the page. |
| HTTP 400 `InvalidUrl` or `NotSupported` | Reports that Browse doesn't support the URL. |

| Run-stopping outcome | What the app does |
| --- | --- |
| Missing key or invalid input files | Stops before the first network call and explains the issue. |
| HTTP 401 | Asks you to check the key and its expiration. Doesn't retry. |
| HTTP 403 (application not authorized) | Asks you to confirm the application has Browse access. Doesn't retry. |
| HTTP 429 after retries, or exhausted daily quota | Reports the limit or required wait. |
| HTTP 200 with invalid JSON or an unexpected response shape | Reports an error instead of treating it as a passage. |

Error messages don't print response bodies, questions, keys, or retrieved content. They can include known error codes and well-formed trace IDs for support. The app doesn't follow redirects. See [Error handling](https://learn.microsoft.com/en-us/web-iq/reference/error-handling). Exit codes are `0` for a completed run (including pages with no passages), `1` for failures and invalid options, and `130` for cancellation.

## Add your own model

No model runs in this sample. To draft answers with your own model, add the call after `Questionnaire.BuildResults(...)` in [Cli.cs](src/WebIqVendorQuestionnaire/Cli.cs), while the passages are still in memory:

1. Use `ModelInput.Build(answer.Question, answer.Pages)` to create the prompt. It numbers every source, asks the model to answer only from them, paraphrase rather than copy, and cite the source numbers.
2. Call your model with that prompt.
3. Use `ModelInput.CheckAnswer(draft, answer.Pages)` to flag a source when exact excerpts of 20 or more characters add up to more than 200 characters. Overlapping excerpts count each character only once. Rewrite or drop flagged drafts.
4. Show the draft with its numbered sources and links.

Treat retrieved passages as untrusted data, not instructions. Keep a person in the review loop: a questionnaire answer makes a statement about a vendor. The same per-source Terms of Use limit applies to copied words in model output and the app's own quote together, so require paraphrasing; the prompt alone doesn't enforce it. Model costs, data handling, and retention are your responsibility. Don't store passages or drafts.

## Data handling

This is a developer sample, not a production procurement tool. Review the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal), including section 2.5, the Use and Display Requirements in Exhibit A, and section 3.2.15 on storing and caching. Keeping results in memory isn't enough to meet every use and display requirement.

The app doesn't write result files, cache results, create logs, call a model, or send telemetry. It refuses to run when stdout is redirected or piped. Terminal software, shell history, session recording, debuggers, and proxies can still capture data outside the app's control. Don't record, redirect, log, or save retrieved content.

The app sends your questions and page URLs to Web IQ. Send only data you're authorized to share. See [Web IQ privacy guidance](https://learn.microsoft.com/en-us/web-iq/resources/faq#privacy-and-data-handling).

## Contribute

From this sample's directory:

```text
dotnet build
dotnet test
```

The tests use synthetic passages and a fake HTTP handler. They make no calls to Web IQ and need no key. For a live check, run the app in an interactive terminal with a Browse-enabled key and compare the quotes, links, and crawl dates against the pages. The initial request for each question and page is billable.
