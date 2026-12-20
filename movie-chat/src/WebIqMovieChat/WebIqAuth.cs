using Azure.Core;
using Azure.Identity;
using System.Security.Cryptography.X509Certificates;

namespace WebIqMovieChat;

public sealed class WebIqAuth : IDisposable
{
    public const string Scope = "https://api.microsoft.ai/.default";
    private readonly X509Certificate2 certificate;
    private readonly ClientCertificateCredential credential;

    public WebIqAuth(Func<string, string?> settings)
    {
        var tenant = AppConfig.Required(settings, "AZURE_TENANT_ID");
        var client = AppConfig.Required(settings, "AZURE_CLIENT_ID");
        var path = AppConfig.Required(settings, "AZURE_CLIENT_CERTIFICATE_PATH");
        // appsettings.json ships an empty password; treat it as an unencrypted PEM.
        var password = settings("AZURE_CLIENT_CERTIFICATE_PASSWORD") is { Length: > 0 } value ? value : null;
        var pem = password is null ? X509Certificate2.CreateFromPemFile(path) :
            X509Certificate2.CreateFromEncryptedPemFile(path, password);
        using (pem)
        {
            // Reimport for compatibility with the Windows private-key provider.
            var pfx = pem.Export(X509ContentType.Pkcs12);
            try
            {
                certificate = X509CertificateLoader.LoadPkcs12(pfx, null);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(pfx);
            }
        }
        try
        {
            credential = new ClientCertificateCredential(tenant, client, certificate);
        }
        catch (ArgumentException)
        {
            certificate.Dispose();
            throw;
        }
    }

    public async ValueTask<string> GetTokenAsync(CancellationToken cancellationToken) =>
        (await credential.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken)).Token;

    public void Dispose() => certificate.Dispose();
}
