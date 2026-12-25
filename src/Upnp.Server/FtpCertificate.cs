using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace Upnp.Server;

/// <summary>The certificate the FTP server shows: made once and kept, so that a client can remember it.</summary>
internal static class FtpCertificate
{
    public static X509Certificate2 LoadOrCreate(string directory, ILogger logger)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "ftp-certificate.pfx");
        if (File.Exists(file))
        {
            try
            {
                var kept = X509CertificateLoader.LoadPkcs12FromFile(file, null);
                if (kept.NotAfter > DateTime.Now.AddDays(1)) return kept;
                kept.Dispose();
            }
            catch (CryptographicException e)
            {
                logger.LogWarning(e, "{Path} cannot be read; a new certificate is made", file);
            }
        }
        using var key = RSA.Create(3072);
        var request = new CertificateRequest($"CN={Environment.MachineName}", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
        var bytes = made.Export(X509ContentType.Pkcs12);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        // The key is in it: nobody else on the machine may read it.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(file, options)) stream.Write(bytes);
        // Loaded from the bytes: Windows cannot serve TLS with the key as it was just made.
        return X509CertificateLoader.LoadPkcs12(bytes, null);
    }
}
