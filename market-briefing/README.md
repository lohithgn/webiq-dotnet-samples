# Web IQ Market Briefing (.NET)

Generate a cited Markdown market briefing from current web and news passages. The C# CLI retrieves evidence from Web IQ and sends the selected passages to Azure OpenAI to produce a briefing with clickable citations and a numbered Sources list. This is a .NET adaptation of the [Microsoft Web IQ market briefing sample](https://github.com/microsoft/webiq-samples/tree/main/samples/python/market-briefing).

Azure OpenAI is an example provider, not a Web IQ requirement. Switching providers requires changing the model request and response handling; model usage is billed separately from Web IQ.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Web IQ credentials](https://learn.microsoft.com/en-us/web-iq/get-started/quickstart) with both Web and News access, either an API key or a [provisioned Microsoft Entra application and certificate](docs/authentication.md)
- An Azure OpenAI resource with an API key and a chat deployment that supports `max_completion_tokens`

## Get started

From `market-briefing`, replace the placeholders in [config.json](config.json). Use your Azure OpenAI resource's HTTPS origin, the **deployment name** (which can differ from the model name), and a supported API version, such as `2024-10-21`. Do not store credentials in the config file.

PowerShell:

```powershell
$env:WEBIQ_API_KEY = "<your Web IQ API key>"
$env:AZURE_OPENAI_API_KEY = "<your Azure OpenAI API key>"
dotnet run --project .\src\WebIqMarketBriefing -- "North American energy market" --output .\reports\energy-briefing.md
```

Bash:

```bash
export WEBIQ_API_KEY="<your Web IQ API key>"
export AZURE_OPENAI_API_KEY="<your Azure OpenAI API key>"
dotnet run --project ./src/WebIqMarketBriefing -- "North American energy market" --output ./reports/energy-briefing.md
```

Optionally, store the keys once as [.NET user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) instead of setting them in each shell. Environment variables still take precedence. This option is a .NET addition to the upstream sample.

```powershell
@{
  WEBIQ_API_KEY        = (Read-Host "Web IQ API key" -MaskInput)
  AZURE_OPENAI_API_KEY = (Read-Host "Azure OpenAI API key" -MaskInput)
} | ConvertTo-Json | dotnet user-secrets set --project .\src\WebIqMarketBriefing
```

User secrets are stored unencrypted in your user profile, outside the repository; they are a development convenience, not a secret vault. The Entra settings in [docs/authentication.md](docs/authentication.md) can be stored the same way.

Open the resulting Markdown in your editor. The first run restores NuGet dependencies.

## How it works

1. Generates a set of date-bounded queries about developments, market conditions, and risks, or uses your explicit queries.
2. Uses `HttpClient` to call the Web IQ [Web Search](https://learn.microsoft.com/en-us/web-iq/reference/web-search) and [News Search](https://learn.microsoft.com/en-us/web-iq/reference/news-search) REST endpoints. It sets English, the requested region and result count, `contentFormat: passage`, and `maxLength: 3000`.
3. Selects up to 18 unique source URLs round-robin across searches, preserving rank within each result group. Empty and exhausted groups are skipped.
4. Uses the Azure OpenAI .NET SDK to ask the model to write from that evidence only. Checks that generation finished and that numeric citations refer to supplied evidence.
5. Writes a Markdown report with linked citations and a Sources list containing titles, URLs, and publisher and update metadata when provided. The Sources list does not include passage excerpts.

## Limitations

- Citation validation does not prove that every factual claim is cited or supported. Review the original sources before relying on a briefing.
- Passages are extracts, not full documents. Dates in generated queries do not guarantee results were published within the reporting window.
- Retrieved content and model responses are untrusted. The sample escapes displayed metadata and accepts square brackets in model text only for numeric citations, rejecting Markdown image syntax and reference definitions. These checks are not a general-purpose sanitizer.
- Diagnostics go to stderr and include full queries and source URLs. Review logs and reports for sensitive terms and parameters before sharing.
- Retries are bounded, but a run can take several minutes. Retrieval or generation failures leave an existing report unchanged.

## Options

Run `dotnet run --project src/WebIqMarketBriefing -- --help` for usage.

| Option | Purpose | Default |
| --- | --- | --- |
| `--lookback-days N` | Reporting window | `7` |
| `--max-results N` | Results per Web IQ search | `5` |
| `--query TEXT` | Override the generated queries; repeat for multiple queries | Generated queries |
| `--config PATH` | Settings file | `config.json` |
| `--region REGION` | Web IQ market region | `US` |
| `--webiq-auth MODE` | `api-key` or certificate-based `entra` | `api-key` |
| `--output PATH` | Markdown destination | `market-briefing.md` |

```text
dotnet run --project src/WebIqMarketBriefing -- "Energy market" --query "Natural gas price developments" --query "US electricity reliability"
```

## Contribute

Run `dotnet build` and `dotnet test` from this sample directory. Tests use fake service responses and don't require credentials.

## Further guidance

See [Microsoft Entra authentication](docs/authentication.md) and [troubleshooting](docs/troubleshooting.md) for credential setup, retry rules, and log capture.
