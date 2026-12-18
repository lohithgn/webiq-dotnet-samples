using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class CertificateFile
{
    internal static X509Certificate2 Load(string path, string? password)
    {
        var certificate = Path.GetExtension(path).Equals(".pem", StringComparison.OrdinalIgnoreCase)
            ? string.IsNullOrEmpty(password) ? X509Certificate2.CreateFromPemFile(path)
                : X509Certificate2.CreateFromEncryptedPemFile(path, password)
            : X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);

        using var key = certificate.GetRSAPrivateKey();
        if (key is not null)
            return certificate;

        certificate.Dispose();
        throw new CryptographicException("The certificate must contain its RSA private key.");
    }
}
