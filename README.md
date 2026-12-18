# Web IQ .NET Samples

Runnable .NET examples for building applications with Microsoft Web IQ.

> [!NOTE]
> This is a community .NET port of [microsoft/webiq-samples](https://github.com/microsoft/webiq-samples).
> It is not an official Microsoft repository.

## Project status

This repository includes the runnable code listed below.
These are educational samples, not production-ready reference architectures.
Review each sample's security, cost, and operational requirements before use
or deployment. No third-party source code is vendored; the samples install
their dependencies separately.

## Samples

Each sample is a self-contained folder at the repository root:

```text
<sample-name>/
```

Each sample is self-contained and includes its own prerequisites, configuration,
run instructions, and validation steps.

| Sample | Language | Description | Telemetry and notices |
|---|---|---|---|
| [Movie Night](movie-chat/) | .NET 10 Blazor Server | Agent-planned Web IQ Auto queries, linked citations, and movie media in a Blazor Server chat UI. Certificate-based Entra authentication for Web IQ. Uses Azure OpenAI; model usage is a separate cost. | Structured `ILogger` logs include queries and cited URLs by default; set `MOVIE_CHAT_LOG_RETRIEVAL_DETAILS=false` to omit them. The Debug panel shows evidence metadata without retrieved passages. [Logging, retention, opt-out, and data-handling constraints](movie-chat/docs/integration.md#data-handling-and-usage-constraints). No telemetry is sent to repository maintainers. |
| [Web IQ + Foundry Voice Agent](foundry-voice-agent/) | .NET 10 Blazor Server | Native Microsoft Foundry voice agent that decides when to search Web IQ Auto web and news evidence and shows cited sources after speaking. Choose a compatible model; model usage is a separate cost. | Content-free performance milestones in standard ASP.NET Core logging are disabled by default; set `PERF_LOG_ENABLED=1` to enable. No telemetry exporter is configured and no audio or transcripts are saved. [Privacy and retention guidance](foundry-voice-agent/README.md#telemetry). No telemetry is sent to repository maintainers. |
| [Market briefing](market-briefing/) | .NET 10 / C# console | Uses Web IQ web and news passages to generate a cited Markdown briefing. Azure OpenAI is the example model provider; other chat models require small integration changes. Model usage is a separate cost. Supports API-key or certificate-based Microsoft Entra authentication for Web IQ. | Local stderr diagnostics include search queries and returned URLs; [review and redact before sharing](market-briefing/docs/troubleshooting.md#share-diagnostics-safely). |
| [Vendor security questionnaire](vendor-questionnaire/) | .NET 10 / C# console | Uses Web IQ Browse passages to pre-fill a vendor security questionnaire from the vendor's public pages, with short quotes, links, and crawl dates. Prepares the passages as input for your own model without calling one. | No telemetry. Nothing is written to files or logs, and the app refuses to run when output is redirected. [Data handling](vendor-questionnaire/README.md#data-handling). |
| [Auto claim check](claim-check/) | .NET 10 / C# console | Calls the Auto REST API once for a statement and shows web and news evidence with each item's sources and their freshness, for human review before publishing. No model and no saved results. | No telemetry, logs, or saved output; evidence is shown in the terminal only. [Data handling](claim-check/README.md#data-handling). |
| [Named scopes](named-scopes/) | .NET 10 / C# console | Manage scopes through the Web IQ management API and consume scoped web search with `HttpClient`, certificate-based Entra authentication, or a runtime API key. Includes offline contract tests and links to Learn setup guidance. | No custom telemetry. Management commands print account/scope data to stdout; [review and redact before sharing](named-scopes/README.md#errors-privacy-and-validation). |

The official repository's [agent skills](https://github.com/microsoft/webiq-samples/tree/main/agent-skills) and Terraform samples ([APIM managed identity gateway](https://github.com/microsoft/webiq-samples/tree/main/samples/terraform/apim-managed-identity), [Web IQ resource](https://github.com/microsoft/webiq-samples/tree/main/samples/terraform/webiq-resource)) are not ported to this repository.

Web IQ service-side data handling is separate from sample diagnostics; see the
[Web IQ privacy guidance](https://learn.microsoft.com/en-us/web-iq/resources/faq#privacy-and-data-handling).

## Contributing

See [CONTRIBUTING.md](https://github.com/microsoft/webiq-samples/blob/main/CONTRIBUTING.md) for repository structure, sample
requirements, validation expectations, and public-content restrictions.

This project has adopted the [Microsoft Open Source Code of Conduct](https://github.com/microsoft/webiq-samples/blob/main/CODE_OF_CONDUCT.md).

## Support

See [SUPPORT.md](https://github.com/microsoft/webiq-samples/blob/main/SUPPORT.md) for questions, bug reports, and feature requests.

## Security

Do not report security vulnerabilities through public GitHub issues. See
[SECURITY.md](https://github.com/microsoft/webiq-samples/blob/main/SECURITY.md) for reporting guidance.

## License

This project is licensed under the [MIT License](LICENSE). The samples are derived from
[microsoft/webiq-samples](https://github.com/microsoft/webiq-samples), Copyright (c) Microsoft Corporation,
licensed under the [MIT License](https://github.com/microsoft/webiq-samples/blob/main/LICENSE.txt).

## Trademarks

This project may contain trademarks or logos for projects, products, or services.
Authorized use of Microsoft trademarks or logos is subject to and must follow
[Microsoft's Trademark & Brand Guidelines](https://www.microsoft.com/legal/intellectualproperty/trademarks).
Use of Microsoft trademarks or logos in modified versions of this project must
not cause confusion or imply Microsoft sponsorship. Any use of third-party
trademarks or logos are subject to those third-party's policies.
