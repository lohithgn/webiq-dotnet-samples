# Movie Chat integration reference

Follow the [quick start](../README.md) first. Commands below are relative to the `movie-chat` directory. This is a port of the [upstream TypeScript sample](https://github.com/microsoft/webiq-samples/tree/main/samples/typescript/movie-chat).

## Architecture

The browser connects to one ASP.NET Core process via Blazor Interactive Server. Razor components call `MovieChatService` through dependency injection. The service owns the query planner, Web IQ Auto retrieval and bounded session history, then generates a cited answer with Azure OpenAI. There is no separate JSON chat or delete API; the Blazor circuit carries UI events and receives rendered output.

Tab `sessionStorage` stores an opaque session ID, not passages or a transcript. History and preferences live in a process-local sliding cache; the default inactivity TTL is 120 minutes, with up to 12 messages per session and a process cap of 1,024 entries. Turns sharing a session run one at a time so each turn sees the last completed update. Refresh discards the on-screen transcript but can resume the same server context until expiry. Starting a new conversation deletes the cache entry and clears the UI and tab identifier. Restarting discards server state; expiration does not retroactively clear already rendered metadata or logs.

## Prerequisites

- .NET 10 SDK
- Web IQ AppID enabled for Auto and mapped to a Microsoft Entra application
- Registered RSA certificate and its matching private key in a PEM file
- Azure OpenAI chat deployment supporting JSON-object responses and its API key

## Configure

Settings live in [`appsettings.json`](../src/WebIqMovieChat/appsettings.json). `WebIq` controls the HTTPS base URL and response and source caps. `AzureOpenAI` takes the resource endpoint, deployment name, and API version. `QueryPlanning` selects initial or iterative planning and sets the iteration and query ceilings. `Server` configures the port, inactivity TTL, and history count. The credential keys and `MOVIE_CHAT_LOG_RETRIEVAL_DETAILS` sit at the root.

The app reads `appsettings.json`, then .NET user secrets, then environment variables; later sources win. Keep `appsettings.json` free of real values: the endpoint and deployment are placeholders and the credential keys are empty. Set your values with `dotnet user-secrets set <key> "<value>" --project src/WebIqMovieChat`, using `:` for nested keys such as `AzureOpenAI:Endpoint`. Environment variables use `__` instead, such as `AzureOpenAI__Endpoint`. User secrets load only in the Development environment; `dotnet run` selects it through `Properties/launchSettings.json`. In other environments, use environment variables or your host's secret store.

### Web IQ authentication

`WebIqAuth` builds an explicit Azure Identity `ClientCertificateCredential` and requests `https://api.microsoft.ai/.default`. The credential manages token caching and refresh; the client asks for the current token on every outbound attempt and sends it as a bearer token. A token alone does not establish entitlement: check the app mapping and Auto access if Web IQ returns 401 or 403. The sample never falls back to Azure CLI sign-in, managed identity, client secrets, or a Web IQ API key.

```powershell
dotnet user-secrets set AZURE_TENANT_ID "<directory-tenant-id>" --project src/WebIqMovieChat
dotnet user-secrets set AZURE_CLIENT_ID "<application-client-id>" --project src/WebIqMovieChat
dotnet user-secrets set AZURE_CLIENT_CERTIFICATE_PATH "C:\path\to\webiq.pem" --project src/WebIqMovieChat
dotnet user-secrets set AZURE_OPENAI_API_KEY "<your Azure OpenAI API key>" --project src/WebIqMovieChat
dotnet user-secrets set MOVIE_CHAT_LOG_RETRIEVAL_DETAILS false --project src/WebIqMovieChat
```

The client ID is not the app registration's object ID. A public-only CER file is not enough. For an encrypted PEM, set the existing private-key password:

```powershell
dotnet user-secrets set AZURE_CLIENT_CERTIFICATE_PASSWORD "<existing PEM private-key password>" --project src/WebIqMovieChat
```

Leave that key empty for an unencrypted PEM. If converting a PFX, use an approved tool to produce an encrypted PEM outside the source tree, e.g. `openssl pkcs12 -in "C:\path\to\webiq.pfx" -out "C:\path\to\webiq.pem" -clcerts`. Do not strip the encryption or print the PEM. Remove the password when you no longer need it with `dotnet user-secrets remove AZURE_CLIENT_CERTIFICATE_PASSWORD --project src/WebIqMovieChat`. User secrets are stored unencrypted in your user profile, outside the repository. Do not commit any private keys, passwords, API keys, or tokens. Restrict key-file access and rotate the deployed private key and Entra certificate together. See [`ClientCertificateCredential` for .NET](https://learn.microsoft.com/dotnet/api/azure.identity.clientcertificatecredential).

## Install and run

Run `dotnet run --project src/WebIqMovieChat`, then visit `http://localhost:3000`. Restore is automatic. Missing settings show a setup notice; certificate and token failures surface when a request uses the credential. The app binds to loopback by default. `ASPNETCORE_URLS` can override the address and port.

Suggestions fill the composer without sending. **Enter** sends, **Shift+Enter** inserts a newline. While a response is pending, Send and New conversation are disabled. Editing, regeneration, and branching are out of scope.

## Build and run the compiled sample

```powershell
dotnet build
dotnet run --no-build --project src/WebIqMovieChat
```

Build and publish copy `appsettings.json` and the query guidance to the output directory, and the app reads them from there. After editing either file, rebuild (plain `dotnet run` does this automatically); `--no-build` and the compiled DLL keep the previous copies. User-secret and environment-variable changes need only a restart. Build mode does not change diagnostic behavior or add authentication. `dotnet run --no-build` still uses the Development launch profile; running the compiled DLL directly does not, so set `ASPNETCORE_ENVIRONMENT=Development` or use environment variables there.

## Example conversations

- I am in Seattle. What science-fiction movies are showing tonight?
- I liked Arrival and Ex Machina, but I don't like graphic horror. What should I watch next?
- Tell me about movies directed by Greta Gerwig and which one best fits my preferences.
- What are the latest movie announcements this week?
- Compare Arrival reviews from rogerebert.com and variety.com.
- Show me the Titanic poster and the trailer for Avengers: Doomsday.

The planner decides `use_stored_preferences` in its first model call, including for non-English requests, overrides, and opt-outs. A preference-only statement may produce no queries. Follow-up planning only receives stored preferences when the initial decision allows it; opting out doesn't erase old preferences. The answer model is instructed to update only explicitly stated or confirmed preferences. This is model behavior, not a consent boundary; Web IQ receives the planned query, which may contain personal details even though it doesn't receive a preference object or transcript.

## How grounding works

1. The planner receives the message, saved preferences, UTC date, and at most six prior messages clipped to 2,000 characters, using the [checked-in Web IQ guidance](../src/WebIqMovieChat/Prompts/webiq-query-guidance.txt). History resolves references, not factual claims.
2. The service validates and deduplicates planned queries, then issues `POST /v3/auto` with the selected mode and web, news, image, and video filters. It reads typed `results[].evidence` with their own `citations`, omitting unsafe, malformed, unsupported, or explicitly adult results.
3. Iterative planning can identify gaps and issue more queries with accumulated evidence. The server merges same-URL passages; up to eight distinct passages share a cap of 3,000 UTF-16 code units per URL. Truncation does not split surrogate pairs. The source retains each contributing query even when several return identical text. Evidence is ordered round-robin by query before applying the source cap. Passages are only used during this turn.
4. The answer model returns structured JSON with a message, citation IDs and updated preferences. The service checks the answer before committing it and only passes metadata into the UI. It retains cited sources and sources with media; Debug includes metadata for every source used.

### Rate limiting and retries

The client uses a process-wide two-query concurrency cap and a 60-second retrieval-batch deadline, including queueing, token acquisition, cooldown and retries. HTTP 429 and 500 receive up to three attempts with bounded exponential backoff and jitter; the client honors the longer valid `Retry-After` header or `retryAfter` body hint. The initial fallback is one second for 429 or 30 seconds for 500. A hint beyond the deadline fails promptly instead of retrying early. Throttle cooldown is shared across turns. Token failures and other HTTP/contract errors aren't retried. Daily quota exhaustion (`AuthUserDailyUsageExceeded`) fails immediately with a safe message and no retry.

Every dispatched attempt counts against the turn budget, and retries cannot use the reserved first attempts of other queries. A failed batch cancels siblings. If a follow-up fails transiently after earlier evidence was collected, only the retained earlier evidence is used and the reply displays an incomplete-retrieval notice. Initial failures and permanent follow-up failures remain errors rather than empty retrieval results.

### Retrieval planning

Use `lite` for focused queries and `advanced` for a coherent task across related entities. Changing Auto mode alone does not make an otherwise duplicate query useful. The planner sees the same bounded passage text as the answer model and the remaining search budget. Limit follow-ups to genuine gaps, not another round for every entity. The sample sends `contentType: "passage"` and `maxLength: 3000` for parity, but those aren't in the [published Auto reference](https://learn.microsoft.com/en-us/web-iq/reference/auto). A successful response does not prove they were honored or establish display rights.

### Answer-copying safeguard

The prompt directs the model to paraphrase, avoid quotations, cite sources, and respect stricter known source-owner limits. The app normalizes Unicode, case, punctuation, spacing, and numeric citations, then counts matching 40-character windows across all answer text. Overlapping matches count once, and fragments on the same document URL share a budget. More than 200 normalized matching characters from a document triggers one rewrite using the same evidence. A failed rewrite is withheld; neither the rejected text nor its preference update reaches the history.

This heuristic does not enforce an unknown source-owner restriction, detect every short or transformed excerpt, or verify factual claim support. It is not a compliance guarantee.

### Citation rendering

Markdown supports emphasis, lists, tables, code, and soft line breaks. Numeric citations in prose resolve against that answer's returned source IDs, not model-authored links. Adjacent known IDs share a domain pill; focus, hover, or tap reveals the full source links. Close, Escape, or an outside click dismisses the preview. Unknown IDs remain text; code is not rendered as citations. Raw model HTML and model-authored images are disabled. Links are limited to HTTP(S), and a matching citation ID does not prove that the linked page supports a claim. Specific-domain prompts are honored by guidance, not a returned-host allowlist.

### Images and video

Each answer can display up to three retrieved media cards. Posters use validated HTTPS image/thumbnail URLs and link back to the retrieved source. Only supported YouTube and Vimeo HTTPS embed paths can become sandboxed players, and only after the user presses **Play video**. If embedding is unavailable, the source link remains. The browser contacts third-party hosts directly; the server does not fetch or store media files. Provider restrictions and browser policies can still prevent playback. Display does not grant reuse rights.

### Diagnostics and logging

> [!WARNING]
> Debug metadata, queries, source URLs and generated summaries remain subject to the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal), including display and retention limits. A collapsed panel does not change those obligations.

Each answer has model-stage durations, Web IQ query/purpose/mode/attempt/status/duration, and metadata for model evidence (ID, type, title, source URL, queries and update date when available). No passages, media descriptions or trace IDs are rendered in the browser. Cumulative Web IQ time is not wall-clock latency because calls can overlap.

Structured `ILogger` JSON events share a per-turn request ID. `webiq_request` records upstream trace ID, status, duration, attempt, outcome and counts. `chat_request` records outcome and timings; `chat_citations` records deduplicated cited URLs and count after successful answering; `chat_retrieval_incomplete` records transient follow-up fallback. Exceptions are identified by type, not raw SDK messages, bodies, or headers. Because there is no HTTP chat API, the request ID is a logging scope rather than an `x-request-id` response header.

Query text and cited URLs may contain sensitive details. Set `MOVIE_CHAT_LOG_RETRIEVAL_DETAILS=false` in the server environment to omit them from logs. This keeps operational fields and does not redact the browser's evidence inspector. Disable detailed logging unless the retention is expressly permitted for your use.

### Query-planning modes

`iterative` (default) assesses gaps after the initial pass. `initial` makes a single plan and can dispatch multiple initial queries, but doesn't search for evidence discovered later. `QueryPlanning:MaxIterations` includes the initial pass (maximum 5); `MaxQueriesPerIteration` caps each pass (maximum 8). `MaxTotalQueries` defaults to 8, accepts 1 through 40, and applies to HTTP attempts including retries, not model calls. Hitting this limit adds a visible search-limit notice and stops follow-up planning. Start with one coherent advanced query where Auto can already perform the needed research and add external follow-ups only when they help.

## Data handling and usage constraints

Review the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal), your applicable agreement, source-owner restrictions and the [upstream integration guidance](https://github.com/microsoft/webiq-samples/blob/main/samples/typescript/movie-chat/docs/integration.md#data-handling-and-usage-constraints). The sample does not certify compliance.

- **Transient processing:** use retrieved passages only for the current LLM-initiated Atomic Action. No passage cache or raw evidence history is included. Answers and citation metadata survive in rendered output; review permitted display and retention separately.
- **Display and attribution:** Section 2.5 and Exhibit A restrict how grounding content can be used or shown. Review the lesser of 200 characters per source or the website owner's limit. The 3,000-character context ceiling is not a display allowance. Keep attribution and source navigation, and do not produce summaries that substitute for the source.
- **Content retention:** cited URLs can still be service Content. Avoid persistent logging, screenshots, traces, and exports unless expressly permitted. Sections 3.2.14 and 3.2.15 restrict training, evaluation, service-improvement uses and storage. Use synthetic fixtures for tests, not retrieved service Content.
- **Media and news:** review provider behavior, publisher rights, applicable news obligations and privacy terms. Use this sample for its stated non-safety-critical purpose.

## Scope and deployment limitations

There is no authentication, authorization, privacy notice, inbound rate limiter, or standard retention policy. Circuit events, random session IDs and disabled buttons are not security controls. Before hosting, restrict ingress, require TLS and appropriate authentication, control upstream quotas and abuse, and review processing, rights and retention requirements. Deployments with multiple processes need an intentional routing/session strategy and coordinated limits across replicas if required. Do not persist retrieved passages.

The sample shows a pending turn while planning, retrieving and generating; it renders the verified answer at once rather than showing unchecked model tokens. The browser no longer calls Express REST routes; the sample uses Blazor events with the same server-side session semantics.

## Commands

```powershell
dotnet build
dotnet test
dotnet run --project src/WebIqMovieChat
```
