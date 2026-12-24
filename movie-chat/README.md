# Web IQ Movie Chat

Movie Night is a .NET 10 port of the [Microsoft Web IQ TypeScript movie-chat sample](https://github.com/microsoft/webiq-samples/tree/main/samples/typescript/movie-chat). A single Blazor Web App uses Interactive Server rendering for chat and Web IQ Auto to ground movie facts, recommendations, reviews, showtimes, posters, and trailers.

> [!WARNING]
> Read the [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal) and [data-handling constraints](docs/integration.md#data-handling-and-usage-constraints) before making live requests. Retrieved passages stay on the server for the current turn. Queries and cited URLs can contain sensitive information and are logged by default. This sample has no user authentication or authorization. Do not expose it directly to an untrusted network.

## Sample output

Movie Night answering "I liked Arrival and Ex Machina. What should I watch next?", with citation pills, the extracted session preferences, and the debug summary.

![Movie Night chat answering a recommendation request with citation pills](images/movie-chat.png)

## Quick start

You need the **.NET 10 SDK**, a Web IQ Auto-enabled AppID mapped to a Microsoft Entra application with a registered RSA certificate, and an Azure OpenAI deployment and API key.

1. Set your settings with .NET user secrets from `movie-chat`. Use a PEM containing the registered public certificate and its private key. Keep it outside the repository. See [certificate setup](docs/integration.md#web-iq-authentication) for encrypted PEMs.

   ```powershell
   dotnet user-secrets set "AzureOpenAI:Endpoint" "https://<your-resource>.openai.azure.com/" --project src/WebIqMovieChat
   dotnet user-secrets set "AzureOpenAI:Deployment" "<your-chat-deployment>" --project src/WebIqMovieChat
   dotnet user-secrets set AZURE_OPENAI_API_KEY "<your Azure OpenAI API key>" --project src/WebIqMovieChat
   dotnet user-secrets set AZURE_TENANT_ID "<directory-tenant-id>" --project src/WebIqMovieChat
   dotnet user-secrets set AZURE_CLIENT_ID "<application-client-id>" --project src/WebIqMovieChat
   dotnet user-secrets set AZURE_CLIENT_CERTIFICATE_PATH "C:\path\to\webiq.pem" --project src/WebIqMovieChat
   dotnet user-secrets set MOVIE_CHAT_LOG_RETRIEVAL_DETAILS false --project src/WebIqMovieChat
   ```

   Check what's set with `dotnet user-secrets list --project src/WebIqMovieChat`. Environment variables work too and override user secrets, for example `$env:AZURE_OPENAI_API_KEY = "<key>"` or `$env:AzureOpenAI__Endpoint = "<endpoint>"`.

2. Run `dotnet run --project src/WebIqMovieChat` from `movie-chat` and open `http://localhost:3000`. Blazor and the backend share one URL; there's no Vite proxy. Without configuration the page displays a setup notice.

Settings are read from [`appsettings.json`](src/WebIqMovieChat/appsettings.json), then user secrets, then environment variables; later sources win. The committed `appsettings.json` holds the defaults, Azure OpenAI placeholders, and empty credential keys. Don't put real values or credentials in it. This replaces the upstream sample's `config.json`. User secrets load in the Development environment, which `dotnet run` selects through [`launchSettings.json`](src/WebIqMovieChat/Properties/launchSettings.json).

The logging opt-out keeps request IDs, upstream trace IDs, status, attempts, timing and counts, while omitting query text and cited URL lists. It does not remove browser diagnostics or establish compliance.

## Try it

- I liked Arrival and Ex Machina. What should I watch next?
- Compare Arrival reviews from rogerebert.com and variety.com.
- Show me the Titanic movie poster.
- Show me the trailer for Avengers: Doomsday.

Citation pills reveal source links. **Debug** shows model and Web IQ calls, timings and evidence metadata without retrieved passages. **New conversation** clears the transcript and preferences and removes the server session.

## Integration patterns

- **Plan:** validate the model's structured query plan and its per-turn personalization decision.
- **Retrieve:** call Auto with bounded concurrency, targeted follow-ups, 429/500 retry handling, and an eight-attempt default budget per turn.
- **Answer:** use retrieved evidence, citations, and a copied-text check. Transient follow-up failures can produce a marked partial answer from earlier evidence. Daily quota exhaustion remains an error.
- **Observe:** correlate turns, upstream attempts and citation counts without logging evidence bodies.

Grounding and citations do not guarantee accuracy, consent or legal compliance. Confirm showtimes with the theater.

## Commands

```powershell
dotnet build
dotnet test
dotnet run --project src/WebIqMovieChat
```

## Detailed guidance

See the [integration reference](docs/integration.md) for authentication, configuration, planner behavior, citation and media rendering, retries, diagnostics, data handling, and hosting limitations.
