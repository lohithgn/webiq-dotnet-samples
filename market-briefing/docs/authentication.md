# Microsoft Entra authentication

[Back to the sample](../README.md)

Use certificate authentication for Web IQ after configuring the sample's Azure OpenAI deployment.

## Provision the application

The application identity must map to exactly one Web IQ AppID with both **Web** and **News** entitlements. Acquiring a token does not verify the mapping or entitlements. Azure OpenAI still uses its own API key.

## Configure certificate authentication

The sample uses Azure Identity's [`ClientCertificateCredential`](https://learn.microsoft.com/en-us/dotnet/api/azure.identity.clientcertificatecredential) and the scope `https://api.microsoft.ai/.default`. It does not read `WEBIQ_API_KEY` or fall back to a managed identity, client secret, or Azure CLI session in Entra mode.

| Setting | Purpose |
| --- | --- |
| `AZURE_TENANT_ID` | App registration's directory ID |
| `AZURE_CLIENT_ID` | App registration's application ID, not its object ID |
| `AZURE_CLIENT_CERTIFICATE_PATH` | Private-key PFX/PKCS#12 or combined RSA certificate/key `.pem` file |
| `AZURE_CLIENT_CERTIFICATE_PASSWORD` | Existing password for an encrypted private-key file |
| `AZURE_OPENAI_API_KEY` | Separate key for report generation |

The sample reads these keys like its other settings: from `appsettings.json`, then .NET user secrets, then environment variables. The Azure OpenAI endpoint, deployment, and API version are still required; see [Get started](../README.md#get-started).

## Register a certificate and run locally

Follow your organization's issuance policy or Microsoft's [development certificate guide](https://learn.microsoft.com/en-us/entra/identity-platform/howto-create-self-signed-certificate) for local testing. Register only the public certificate with the Microsoft Entra application under **Certificates & secrets**. The private key remains on the machine running the CLI. For PEM, the sample expects the certificate and matching private key in the same `.pem` file; for PKCS#12, it expects a PFX file containing the private key.

For local development with an existing encrypted PFX, store the settings as user secrets from the sample directory in PowerShell:

```powershell
@{
  AZURE_TENANT_ID                   = "<directory-tenant-id>"
  AZURE_CLIENT_ID                   = "<application-client-id>"
  AZURE_CLIENT_CERTIFICATE_PATH     = Join-Path $env:USERPROFILE ".webiq-certs\webiq-dev.pfx"
  AZURE_CLIENT_CERTIFICATE_PASSWORD = (Read-Host "Existing PFX password" -MaskInput)
  AZURE_OPENAI_API_KEY              = (Read-Host "Azure OpenAI API key" -MaskInput)
} | ConvertTo-Json | dotnet user-secrets set --project .\src\WebIqMarketBriefing
dotnet run --project .\src\WebIqMarketBriefing -- "Energy market" --webiq-auth entra
```

User secrets are stored unencrypted in your user profile; they are a development convenience, not a secret vault. Alternatively, set the same names as environment variables for a single shell session.

Omit the password for an unencrypted private key. The certificate password is used to load the private key locally; it is not an Entra client secret. If loading fails, check the file path, private key, format, and existing password.

## Production certificate handling

Keep the certificate and credentials outside source control. For production, deliver the private key and password through your deployment's secret mechanism, restrict access to the workload, and rotate before expiry. Verify Web and News access with the replacement certificate before removing the old credential.
