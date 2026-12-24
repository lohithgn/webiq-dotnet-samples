# Web IQ + Foundry Voice Agent (.NET)

Ask a question aloud or type it, hear a brief answer, and see the news sources behind it.
This Blazor Server app is a .NET 10 port of the
[Microsoft Web IQ Python sample](https://github.com/microsoft/webiq-samples/tree/main/samples/python/foundry-voice-agent).
Foundry decides whether to search live news; when it does, source selection happens **after** the browser confirms playback.

> Native voice agents and compatible models may require preview access. This loopback-only sample is not a production reference or an authenticated service.

## Sample output

A typed question about Microsoft Foundry news: the spoken answer's transcript, the Web IQ Auto tool call with its round-trip time, and the live sources.

![Voice agent answering a typed question with Web IQ tool activity and live sources](images/foundry-voice-agent.png)

## Architecture

```text
Browser: Blazor UI + AudioWorklet (24 kHz mono PCM16)
          | Interactive Server circuit (UI)
          | Dedicated WebSocket /ws (PCM, transcripts, tools, playback receipts)
          v
ASP.NET Core voice bridge ---- HTTPS + x-apikey ----> Web IQ Auto
          |
          | Azure.AI.Projects realtime session + Entra ID
          v
Microsoft Foundry native voice agent (kind=voice, store=false)
```

PCM bypasses the Blazor circuit: the browser sends binary microphone frames without a .NET interop call per frame.
The WebSocket also orders audio, interruption and playback receipts independently of UI rendering.
`Azure.AI.Projects` 3.0.0 connects through `AIProjectClient.ProjectsRealtimeClient.StartSessionAsync`,
the native Foundry voice-agent route; this does not use Voice Live as a fallback.
The app exchanges bounded JSON frames over the SDK's connected socket to preserve native protocol fields and event IDs.

| Path | Purpose |
|---|---|
| `src/FoundryVoiceAgent/Program.cs` | Loopback host, request boundary, WebSocket admission and lifecycle |
| `src/FoundryVoiceAgent/VoiceBridge.cs` | Turn, streaming, interruption, optional search and citation state |
| `src/FoundryVoiceAgent/FoundryVoice.cs` | Native client, agent definition and effective protocol helpers |
| `src/FoundryVoiceAgent/WebIqClient.cs` | Web IQ Auto request and result-scoped evidence |
| `src/FoundryVoiceAgent/Commands.cs` | Offline/online preflight, explicit setup and local validation cache |
| `src/FoundryVoiceAgent/Components/`, `wwwroot/` | Razor UI, Web Audio integration and styles |
| `tests/FoundryVoiceAgent.Tests/` | Offline xUnit tests |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), and a current browser with AudioWorklet support (Chrome or Edge recommended). No Python or Node install is needed.
- An existing [Microsoft Foundry project](https://learn.microsoft.com/azure/foundry/how-to/create-projects) with native voice access and a supported managed model, such as `gpt-realtime-1.5` if available. Use a user with Foundry User or equivalent project permissions.
- A [Web IQ key](https://webiq.microsoft.ai/profiles) whose AppID is enabled for Auto. Foundry access doesn't grant Web IQ access; see the [Web IQ quickstart](https://learn.microsoft.com/web-iq/get-started/quickstart).

### Choose the simplest path

Run the app on your own machine against your existing project. Setup creates only a version of the native agent; it doesn't provision a project, model deployment, application host, or monitoring resources. Foundry model usage and Web IQ queries can incur separate charges.

## Get started

Run from the repository's `foundry-voice-agent` directory:

```text
dotnet restore
dotnet build
```

### 1. Configure and check locally

Settings are read from [`appsettings.json`](src/FoundryVoiceAgent/appsettings.json), then .NET user secrets (Development only), then environment variables; later sources win.
The committed `appsettings.json` lists every key with its default, and leaves the key, the project endpoint and the optional overrides empty.
Don't put real values in it. This replaces the upstream sample's `.env` file; the app doesn't load `.env` files.
Blank values count as unset. Restart the app after changing settings.

| Key | Purpose | Default in `appsettings.json` |
|---|---|---|
| `FOUNDRY_PROJECT_ENDPOINT` | Foundry project URL, `https://<resource>.services.ai.azure.com/api/projects/<project>` | empty |
| `WEBIQ_API_KEY` | Required server-side Auto key. **Sensitive**; use user secrets or an environment variable | empty |
| `WEBIQ_ENDPOINT` | Only `https://api.microsoft.ai/v3/auto` is accepted | `https://api.microsoft.ai/v3/auto` |
| `AZURE_TENANT_ID` | Azure tenant selection when needed | empty |
| `FOUNDRY_VOICE_AGENT_NAME`, `FOUNDRY_VOICE_AGENT_VERSION` | Set both to override the local pin, or leave both empty | empty |
| `LOCAL_AGENT_VALIDATION_ENABLED` | `1` enables background validation; `0` forces per-session validation | `1` |
| `PERF_LOG_ENABLED` | `0` disables timing logs; `1` enables content-free timing | `0` |
| `PORT` | Loopback port, 1024–65535 | `8765` |

#### Local development: .NET user secrets

Store the key, and your project endpoint, as [user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) so they stay outside the repository.
As in any ASP.NET Core app, user secrets load only in the Development environment. `dotnet run` selects it through [`launchSettings.json`](src/FoundryVoiceAgent/Properties/launchSettings.json), including for the `preflight` and `setup-agent` commands. Paste in your own values:

```text
dotnet user-secrets set WEBIQ_API_KEY "<your-web-iq-api-key>" --project src/FoundryVoiceAgent
dotnet user-secrets set FOUNDRY_PROJECT_ENDPOINT "https://<resource>.services.ai.azure.com/api/projects/<project>" --project src/FoundryVoiceAgent
```

Add `AZURE_TENANT_ID` the same way when you need a specific tenant. Check what's set with `dotnet user-secrets list --project src/FoundryVoiceAgent`.

#### Alternative: environment variables

Environment variables override both files, for example `$env:WEBIQ_API_KEY = "<key>"` in PowerShell or `export WEBIQ_API_KEY="<key>"` in bash.
Avoid leaving keys in shell history or scripts.

```text
dotnet run --project src/FoundryVoiceAgent -- preflight
```

Offline preflight validates local settings without authenticating or calling either service. It can run before creating a voice agent.

### 2. Sign in to Azure

```text
az login
az account set --subscription <subscription-id>
```

Sign into the intended tenant (use `az login --tenant <tenant-id>` when necessary). Foundry uses Entra ID, not an Azure OpenAI key. Azure CLI manages its own login cache.

### 3. Create the voice agent once

```text
dotnet run --project src/FoundryVoiceAgent -- setup-agent --name webiq-voice --model gpt-realtime-1.5
```

The command is explicit, never invoked on server startup. It writes the resulting project, name and version to the ignored `.foundry/agent.json`. To publish a new version of that same agent, repeat with `--new-version` at the end. When switching projects, move the local pin aside or set both overrides for the new project; nothing deletes the old remote agent.

### 4. Verify service access without opening a conversation

```text
dotnet run --project src/FoundryVoiceAgent -- preflight --online
```

Online preflight checks that the latest version matches the pin and is a native voice agent with storage explicitly disabled. It doesn't submit a Web IQ search, verify Auto entitlement or model capacity, or open a voice connection.

### 5. Run

```text
dotnet run --project src/FoundryVoiceAgent
```

Open [http://127.0.0.1:8765](http://127.0.0.1:8765). Starting speech requires microphone permission; typed questions only require audio output. The server allows one conversation at a time, lasting up to ten minutes.

### First-run acceptance check (incurs usage)

| Try | Expect |
|---|---|
| Say or type a greeting | A direct answer can play without Web IQ. |
| Ask for current news about Microsoft Foundry | The model can call `search_web`; the tool panel shows the outcome and measured round trip. |
| Let the answer finish playing | Only then can selected references appear, with no second spoken answer. |
| Speak over the answer or press stop | Pending audio clears; Foundry receives truncation for the portion you heard. |
| End the session | The connection closes and the local slot becomes available. |

## How it works

The bridge waits for the native session's effective audio, VAD and tool settings. VAD identifies speech; the bridge, not VAD, requests each model response. One response can either speak directly or call the optional search tool, but not both. Auto returns generated evidence and result-scoped links, not complete articles or verified quotations. With tools disabled, an answer based on that evidence can stream; an empty or failed search is reported and the model is told not to invent current facts.

Playback receipts are correlated by turn and response. Barge-in cancels the active response; the bridge keeps the first playback receipt across overlapping interruptions and waits for the canceled response to finish before truncating to the heard audio. Late audio is counted for truncation but not played. After confirmed completion, a separate text-only pass makes `cite_sources` required and exposes no other tools. Only IDs from that turn are accepted. Selection is the model's judgment, not independent fact checking; open the original sources when accuracy matters.

### Timing and scope

The activity panel separates the backend Web IQ Auto HTTP round trip from local citation validation. It does not interpret either as model time, playback time or per-source latency. Optional timing diagnostics record bridge milestones without recording content.

### Faster session startup

A successful read-only agent check can be reused for 30 seconds from check start; the local server refreshes periodically. Cold or expired checks run inline; failures never extend a cached result. `LOCAL_AGENT_VALIDATION_ENABLED=0` removes background checks and the freshness tradeoff. The default does not keep a warm voice connection open. No search runs before the model asks for one.

The port uses Azure Identity and SDK credential handling rather than the Python token-wrapper implementation. It does not ship the Python rotating JSONL sink, offline performance-summary CLI, or full browser telemetry/diagnostic export.

## Validation

```text
dotnet build
dotnet test
```

Tests use fake credentials/transports or local configuration; they do not call Foundry or Web IQ. An unconfigured run should still render the app and report a configuration problem through `/health`.

### Enterprise gateway option (not wired in)

The [upstream APIM example](https://github.com/microsoft/webiq-samples/tree/main/samples/terraform/apim-managed-identity) illustrates a different topology. Do not send the sample's Auto key to a gateway or arbitrary endpoint. An enterprise deployment needs an explicit adapter and authentication, not a configuration change alone.

## Cleanup

End the session and stop the app with Ctrl+C. Local shutdown doesn't delete cloud resources. If you created an agent solely for the demo, remove it in the Foundry portal once you're finished. Remove any local pin you no longer need, and clear stored keys with `dotnet user-secrets clear --project src/FoundryVoiceAgent`.

## Privacy and safety

The agent definition and realtime connection both disable conversation storage. This doesn't override the services' own processing and retention policies. The app does not record audio or save transcripts; keys stay on the backend, and citation URLs are displayed rather than fetched by the bridge. The app checks loopback Host, peer address and WebSocket Origin; it isn't a substitute for production authentication. Don't expose it via port forwarding or a public tunnel.

### Telemetry

`PERF_LOG_ENABLED=1` enables content-free milestones in standard ASP.NET Core logging. The sample configures no application telemetry exporter and writes no performance files. It doesn't log queries, sources, transcripts, audio or credentials. Review the [Web IQ privacy guidance](https://learn.microsoft.com/web-iq/resources/faq#privacy-and-data-handling) and your organization's Foundry policies.

## Troubleshooting

| Symptom | Check |
|---|---|
| Missing or rejected configuration | Check `/health` and run offline preflight. Copy the project endpoint from Foundry's Overview page. |
| Missing user secrets, or Blazor script returns 404 or 500 | Start the app with `dotnet run` (without `--no-launch-profile`) so it runs in Development, which loads user secrets and the static-assets manifest. Elsewhere, use environment variables. |
| Foundry rejects access | Check `az login`, tenant, project role, model availability and voice preview access. |
| Agent version mismatch | Review the remote version before updating the local pin or creating a new version. |
| Web IQ 401, 403 or 429 | Check the key, Auto entitlement, or quota respectively. The app doesn't retry searches automatically. |
| No microphone or audio | Start with a browser click, allow microphone access and check the output device. Headphones can reduce accidental barge-in. |
| No citations | Direct replies don't get live citations; interrupted or unverified playback doesn't trigger selection. |
| Port in use | Set `PORT` in user secrets or the environment and use the exact resulting loopback URL. |

## Resources

- [Configure a Foundry voice agent](https://learn.microsoft.com/azure/foundry/agents/how-to/configure-voice-agent)
- [Native voice-agent .NET SDK example](https://github.com/Azure/azure-sdk-for-net/blob/Azure.AI.Projects_3.0.0/sdk/ai/Azure.AI.Projects/samples/Sample_VoiceAgent.md)
- [Web IQ Auto REST reference](https://learn.microsoft.com/web-iq/reference/auto)

## Contribute

Keep the sample self-contained and use offline fakes for changes to service or turn behavior. Include any live preview limitation in your change notes.
