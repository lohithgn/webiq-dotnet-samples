# Troubleshooting Market Briefing

[Back to the sample](../README.md)

| Symptom | Action |
| --- | --- |
| `AuthAppIdSelectionRequired` | Use an identity mapped to one Web IQ AppID. See [Web IQ error handling](https://learn.microsoft.com/en-us/web-iq/reference/error-handling). |
| HTTP 401 or 403 | Check which service reported the error. Verify Web IQ Web and News access or check the separate Azure OpenAI endpoint and key. |
| Certificate load or authentication failure | Check the certificate path, confirm the file includes the private key, verify the existing password, and ensure the corresponding public certificate is registered. |
| Model returned no report, invalid citations, or a non-`stop` finish reason | Check the deployment and its token limits. The CLI did not replace an older report at the same path. |

## Capture diagnostics

Timestamped request diagnostics go to stderr and progress goes to stdout. Create the log directory before redirecting stderr:

```powershell
New-Item -ItemType Directory -Path reports -Force | Out-Null
dotnet run --project .\src\WebIqMarketBriefing -- "Energy market" --output .\reports\briefing.md 2> .\reports\diagnostics.log
```

### What the logs contain

Web IQ logs each Web and News query and every returned source URL, including duplicates and excluded results. Queries and URLs are JSON-quoted to keep each entry on one line. Each Web IQ attempt logs HTTP status, available request and trace IDs, and a machine-readable error code; retry entries include the delay. Azure OpenAI logs the final request ID, status and error code when available.

### Share diagnostics safely

When contacting support, include the service, time, status, error code, request or trace ID if available, and retry history. Full queries and URLs can contain sensitive terms and parameters. Review and redact logs and reports before sharing. Do not share keys, tokens, private keys, or HTTP wire logs.

## Retries

Web IQ requests have a 30-second timeout and at most two retries for connection failures, timeouts, and HTTP 408/429/430/500/502/503/504. The CLI uses exponential backoff with jitter and honors longer `Retry-After` header or `retryAfter` body guidance. Guidance over 60 seconds stops the run instead of retrying early.

Azure OpenAI uses the SDK retry pipeline with a 60-second network timeout and up to two retries for transient errors, including HTTP 408/409/429/5xx. These are per-operation limits, not an overall deadline.
