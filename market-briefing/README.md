# Web IQ Market Briefing (.NET)

Generate a cited Markdown market briefing from current web and news passages. The C# CLI retrieves evidence from Web IQ and sends the selected passages to Azure OpenAI to produce a briefing with clickable citations and a numbered Sources list. This is a .NET adaptation of the [Microsoft Web IQ market briefing sample](https://github.com/microsoft/webiq-samples/tree/main/samples/python/market-briefing).

Azure OpenAI is an example provider, not a Web IQ requirement. Switching providers requires changing the model request and response handling; model usage is billed separately from Web IQ.

## Sample output

Output for `"North American energy market"`, with diagnostics redirected to a log file: the run settings, progress, the rendered briefing with numbered citations, and the sources.

![Market briefing output for "North American energy market"](images/market-briefing-output.png)

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Web IQ credentials](https://learn.microsoft.com/en-us/web-iq/get-started/quickstart) with both Web and News access, either an API key or a [provisioned Microsoft Entra application and certificate](docs/authentication.md)
- An Azure OpenAI resource with an API key and a chat deployment that supports `max_completion_tokens`

## Get started

Settings are read from [appsettings.json](src/WebIqMarketBriefing/appsettings.json), then .NET user secrets, then environment variables; later sources win. The committed `appsettings.json` lists every key with an empty value. Don't put real values or credentials in it. This replaces the upstream sample's `config.json`.

| Key | Purpose |
| --- | --- |
| `WEBIQ_API_KEY` | Web IQ API key (`api-key` mode) |
| `AZURE_OPENAI_API_KEY` | Azure OpenAI API key |
| `AZURE_OPENAI_ENDPOINT` | Your Azure OpenAI resource's HTTPS origin, such as `https://<your-resource-name>.openai.azure.com/` |
| `AZURE_OPENAI_DEPLOYMENT` | The **deployment name**, which can differ from the model name |
| `AZURE_OPENAI_API_VERSION` | A supported API version (default: `2024-10-21`) |
| `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_CERTIFICATE_PATH`, `AZURE_CLIENT_CERTIFICATE_PASSWORD` | Entra mode only. See [docs/authentication.md](docs/authentication.md) |

For local development, store the values once as [.NET user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets). From `market-briefing` in PowerShell:

```powershell
@{
  WEBIQ_API_KEY           = (Read-Host "Web IQ API key" -MaskInput)
  AZURE_OPENAI_API_KEY    = (Read-Host "Azure OpenAI API key" -MaskInput)
  AZURE_OPENAI_ENDPOINT   = "https://<your-resource-name>.openai.azure.com/"
  AZURE_OPENAI_DEPLOYMENT = "<your-deployment-name>"
} | ConvertTo-Json | dotnet user-secrets set --project .\src\WebIqMarketBriefing
dotnet run --project .\src\WebIqMarketBriefing -- "North American energy market" --output .\reports\energy-briefing.md
```

Bash:

```bash
dotnet user-secrets set WEBIQ_API_KEY "<your Web IQ API key>" --project ./src/WebIqMarketBriefing
dotnet user-secrets set AZURE_OPENAI_API_KEY "<your Azure OpenAI API key>" --project ./src/WebIqMarketBriefing
dotnet user-secrets set AZURE_OPENAI_ENDPOINT "https://<your-resource-name>.openai.azure.com/" --project ./src/WebIqMarketBriefing
dotnet user-secrets set AZURE_OPENAI_DEPLOYMENT "<your-deployment-name>" --project ./src/WebIqMarketBriefing
dotnet run --project ./src/WebIqMarketBriefing -- "North American energy market" --output ./reports/energy-briefing.md
```

User secrets are stored unencrypted in your user profile, outside the repository; they are a development convenience, not a secret vault. In CI or production, set the same keys as environment variables, for example `$env:WEBIQ_API_KEY = "..."` or `export WEBIQ_API_KEY="..."`. An environment variable that is set but blank overrides a user secret and is reported as missing.

The CLI shows a run summary and progress, renders the finished briefing in the terminal, and prints the report path. Open the Markdown file in your editor for clickable citations. The first run restores NuGet dependencies.

## How it works

1. Generates a set of date-bounded queries about developments, market conditions, and risks, or uses your explicit queries.
2. Uses `HttpClient` to call the Web IQ [Web Search](https://learn.microsoft.com/en-us/web-iq/reference/web-search) and [News Search](https://learn.microsoft.com/en-us/web-iq/reference/news-search) REST endpoints. It sets English, the requested region and result count, `contentFormat: passage`, and `maxLength: 3000`.
3. Selects up to 18 unique source URLs round-robin across searches, preserving rank within each result group. Empty and exhausted groups are skipped.
4. Uses the Azure OpenAI .NET SDK to ask the model to write from that evidence only. Checks that generation finished and that numeric citations refer to supplied evidence.
5. Writes a Markdown report with linked citations and a Sources list containing titles, URLs, and publisher and update metadata when provided. The Sources list does not include passage excerpts.
6. Renders the report in the terminal with [Spectre.Console](https://spectreconsole.net/) and the [MDView.Renderer](https://www.nuget.org/packages/MDView.Renderer) Markdown package, unless `--no-preview` is set. The preview omits the report's HTML source anchors; citation numbers still match the Sources list. The console output is a .NET addition to the upstream sample.

## Limitations

- Citation validation does not prove that every factual claim is cited or supported. Review the original sources before relying on a briefing.
- Passages are extracts, not full documents. Dates in generated queries do not guarantee results were published within the reporting window.
- Retrieved content and model responses are untrusted. The sample escapes displayed metadata and accepts square brackets in model text only for numeric citations, rejecting Markdown image syntax and reference definitions. These checks are not a general-purpose sanitizer.
- Diagnostics go to stderr and include full queries and source URLs. The progress spinner animates only when stderr is redirected, so diagnostics don't interleave with it. Review logs and reports for sensitive terms and parameters before sharing.
- Retries are bounded, but a run can take several minutes. Retrieval or generation failures leave an existing report unchanged.

## Options

Run `dotnet run --project src/WebIqMarketBriefing -- --help` for usage. Options are parsed with [System.CommandLine](https://learn.microsoft.com/dotnet/standard/commandline/), which also generates the help text and validation messages.

| Option | Purpose | Default |
| --- | --- | --- |
| `--lookback-days N` | Reporting window | `7` |
| `--max-results N` | Results per Web IQ search | `5` |
| `--query TEXT` | Override the generated queries; repeat for multiple queries | Generated queries |
| `--region REGION` | Web IQ market region | `US` |
| `--webiq-auth MODE` | `api-key` or certificate-based `entra` | `api-key` |
| `--output PATH` | Markdown destination | `market-briefing.md` |
| `--no-preview` | Write the report without rendering it in the terminal | Preview on |

```text
dotnet run --project src/WebIqMarketBriefing -- "Energy market" --query "Natural gas price developments" --query "US electricity reliability"
```

## Contribute

Run `dotnet build` and `dotnet test` from this sample directory. Tests use fake service responses and don't require credentials.

## Further guidance

See [Microsoft Entra authentication](docs/authentication.md) and [troubleshooting](docs/troubleshooting.md) for credential setup, retry rules, and log capture.
