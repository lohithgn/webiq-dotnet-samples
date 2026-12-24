# Web IQ Auto: claim check

Paste a claim from an article or product page and use [Web IQ Auto](https://learn.microsoft.com/en-us/web-iq/reference/auto) to find evidence before publishing. The console keeps each item next to its sources so you can judge what the sources actually say and how current they are.

This .NET port of the [official Microsoft Python sample](https://github.com/microsoft/webiq-samples/tree/main/samples/python/claim-check) calls the Auto REST API directly. It runs no model, gives no true/false verdict, and keeps results only in memory during the run.

## Sample output

Output for the claim `The Eiffel Tower is taller than 300 metres.`: each evidence item with its source, URL, last-updated date and crawl date, followed by a summary.

![Claim Check output for "The Eiffel Tower is taller than 300 metres."](images/claim-check-output.png)

## What the user does

1. Paste one statement of up to 1,000 characters.
2. Read the web and news evidence alongside the citations for each item.
3. Check source titles, URLs, `lastUpdatedAt`, and `crawledAt`, then open the original sources before publishing.

No evidence does not mean the claim is false. A recent crawl does not establish that the source is up to date, accurate, or relevant to the claim.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An interactive terminal
- A [Web IQ API key](https://learn.microsoft.com/en-us/web-iq/get-started/quickstart) for an application enabled for Auto with web and news access

[Web IQ charges](https://learn.microsoft.com/en-us/web-iq/resources/pricing) apply to requests. No Web IQ SDK, model account, or model deployment is required.

## Get started

Run the commands from this sample's directory.

### Local development: .NET user secrets (recommended)

For local development, store the key once as a [.NET user secret](https://learn.microsoft.com/aspnet/core/security/app-secrets). It stays in your user profile, outside the repository, so you don't set it in every shell. This option is a .NET addition to the upstream sample.

```powershell
dotnet user-secrets set WEBIQ_API_KEY "<your Web IQ API key>" --project src/WebIqClaimCheck
dotnet run --project src/WebIqClaimCheck
```

The key appears in the command line, so it is visible to other processes while the command runs and your shell may save it in its history. To keep it out of both, read it with a masked prompt and pass it to `dotnet user-secrets set` through standard input:

```powershell
# Windows (PowerShell)
$key = [Net.NetworkCredential]::new('', (Read-Host "Web IQ API key" -AsSecureString)).Password
@{ WEBIQ_API_KEY = $key } | ConvertTo-Json | dotnet user-secrets set --project src/WebIqClaimCheck
Remove-Variable key
```

```bash
# macOS/Linux (Bash)
read -rsp "Web IQ API key: " key; echo
key=${key//\\/\\\\}; key=${key//\"/\\\"}  # escape \ and " for JSON
printf '{"WEBIQ_API_KEY":"%s"}' "$key" | dotnet user-secrets set --project src/WebIqClaimCheck
unset key
```

Check the stored value with `dotnet user-secrets list --project src/WebIqClaimCheck`, and remove it with `dotnet user-secrets remove WEBIQ_API_KEY --project src/WebIqClaimCheck`. User secrets are stored unencrypted in your user profile (`%APPDATA%\Microsoft\UserSecrets` on Windows, `~/.microsoft/usersecrets` on macOS/Linux). They stay out of source control but are a development convenience, not a secret vault.

### Alternative: environment variable

```powershell
# Windows (PowerShell)
$env:WEBIQ_API_KEY = "<your Web IQ API key>"
dotnet run --project src/WebIqClaimCheck
```

```bash
# macOS/Linux (Bash)
export WEBIQ_API_KEY="<your Web IQ API key>"
dotnet run --project src/WebIqClaimCheck
```

### Configuration

The app reads `WEBIQ_API_KEY` from [appsettings.json](src/WebIqClaimCheck/appsettings.json), then .NET user secrets, then environment variables. A later source wins, so an environment variable overrides a user secret, and a user secret overrides `appsettings.json`. A blank environment variable still overrides a secret and is reported as missing.

`appsettings.json` is checked in with the key blank. Leave it blank and use user secrets locally, so the key is never committed. The file is copied to the build output, so rebuild after editing it.

When prompted, enter a public claim, such as `The Eiffel Tower is taller than 300 metres.` Use the prompt instead of a command-line argument for sensitive draft text; your shell may save arguments in its history. Keep keys out of source control and use an approved secret store in production.

## Options

| Arguments after `dotnet run --project src/WebIqClaimCheck` | Purpose |
| --- | --- |
| None | Prompt for a claim and use `lite` mode, which prioritizes speed. |
| `-- --mode advanced` | Search more comprehensively when latency is less important. |
| `-- --language en --region US` | Set the interface language and market; these are the defaults. |
| `-- --help` | See options without an API key or network request. |

You can optionally pass a single quoted public claim after `--` instead of entering it at the prompt. Neither mode verifies the claim, switches modes automatically, or calls a model.

Options are parsed with [System.CommandLine](https://learn.microsoft.com/dotnet/standard/commandline/), which also generates the help text and validation messages.

## Request

The app sends one logical `POST` to `https://api.microsoft.ai/v3/auto` with the `x-apikey` header and JSON `Content-Type` and `Accept` headers. The default body is:

```json
{
  "query": "<the statement entered for this run>",
  "mode": "lite",
  "language": "en",
  "region": "US",
  "maxResponseLength": 30000,
  "responseFilter": ["web", "news"]
}
```

`maxResponseLength` budgets the full response; it does not guarantee a particular source count or amount of text per source.

## What the sample keeps and what it shows

**In memory:** The app processes results in service order, keeping up to 10 distinct source URLs and 3,000 characters per source. A passage with multiple sources counts against each of those sources. The app preserves the entire citation group, or warns and skips the item if any citation is unusable or the group will not fit.

**In the terminal:** The app shows up to 200 excerpt characters per source, cutting at a word boundary when possible. A shared excerpt counts toward every cited source. Each item reports the amount of text returned and shown; the final summary also reports the amount kept in memory.

The .NET port renders the report with [Spectre.Console](https://spectreconsole.net/): each evidence item is a panel with its citations, source URLs are clickable in terminals that support hyperlinks, and freshness labels are colored (green under 30 days, yellow under a year, red for older or future timestamps, grey when unknown). Retrieved text is always rendered literally, never as markup.

```text
╭─[1] Evidence (25 characters returned, 25 shown)─────────────────────────────╮
│ "Short synthetic evidence."                                                 │
│                                                                             │
│ Source 1        Example source                                              │
│ URL             https://example.com/synthetic-source                        │
│ Content source  web                                                         │
│ Last updated    2026-11-05T12:00:00Z (1 day ago)                            │
│ Crawled         2026-11-06T06:00:00Z (6 hours ago)                          │
╰─────────────────────────────────────────────────────────────────────────────╯

╭─Summary─────────────────────────────────────────────────────────────────────╮
│ Auto returned 25 characters of evidence from 1 source(s). This sample keeps │
│ 25 for a model in this run (up to 3,000 per source) and shows 25.           │
│ Review the original sources before publishing. ...                          │
╰─────────────────────────────────────────────────────────────────────────────╯
```

This example uses invented text and a reserved domain, not saved API results. The example run time is `2026-11-06T12:00:00Z`. The 200-character limit comes from the Use and Display Requirements in the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal). Website owners can set a lower limit that the sample cannot detect.

## Freshness

`lastUpdatedAt` and `crawledAt` have separate labels and ages. Missing or unrecognized values are labeled unknown, a timestamp without a time zone gets no age, and a future date is flagged. Neither field is assumed to be a publication date.

## Reliability and errors

The .NET client allows 10 seconds to connect and 30 seconds for an HTTP attempt, with at most three attempts. It retries network failures and HTTP 408, 429, 500, 502, 503, and 504 with exponential backoff and jitter. When the service supplies `Retry-After` or the JSON `retryAfter` field, the client uses the longest applicable delay. Invalid guidance or a wait over 60 seconds ends the run instead of retrying early. It does not retry an exhausted daily quota or follow redirects.

| Outcome | Behavior |
| --- | --- |
| Missing key or invalid input | Explains the issue before contacting the service. |
| HTTP 401 | Advises checking the key and its expiry; no retry. |
| HTTP 403 | Advises checking the application's Auto access; no retry. |
| HTTP 429 | Retries within the above limits, or reports why it stopped. |
| Invalid JSON or response shape | Reports an error instead of showing evidence. |
| Empty result | Reports no usable evidence without giving a verdict. |
| Unsupported evidence or unusable citations | Warns and skips the entire item. |

Errors do not echo keys, claims, retrieved content, or raw response bodies. The client can report a recognized error code and a well-formed trace ID for support. Exit codes: `0` for success (including empty results), `1` for errors and invalid command-line options, and `130` for cancellation.

## Add your own model

To ground your own model, pass `selection.Items` to it just after `Evidence.Select(response)` in `ClaimCheckCli.cs`. Keep the citations attached to each item, and treat retrieved text as untrusted data rather than instructions. Ask for grounded references, handle conflicting or missing evidence, and keep human review. Your application is responsible for model costs, data handling, and retention. Do not store the evidence.

## Data handling

This is a developer sample, not a fact-checking product. Read the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal) before adapting it, including section 2.5, the Use and Display Requirements in Exhibit A, and section 3.2.15 on storing and caching. Avoiding storage alone does not meet every requirement.

The app writes no result files, database records, caches, exports, or logs. It calls no model and sends no telemetry. It refuses to retrieve content when output is redirected or piped. Terminal software, shell history, session recording, debuggers, and proxies may still retain data independently. Do not record, redirect, log, or save the returned evidence.

Claims are sent to Web IQ; use only text you are authorized to send. See the [Web IQ privacy guidance](https://learn.microsoft.com/en-us/web-iq/resources/faq#privacy-and-data-handling) for how the service handles requests.

## Contribute

From this directory, build and run the offline xUnit tests. After NuGet restore, these tests use synthetic data and a fake HTTP handler and need no key or network access.

```text
dotnet build
dotnet test
```

For a live check, run the app interactively with an Auto-enabled key, enter a public claim, and review the sources and freshness labels. Live requests in either mode are billable.
