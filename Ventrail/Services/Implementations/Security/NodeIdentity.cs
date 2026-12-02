using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ventrail.Services.Implementations.Security;

/// <summary>
/// This computer's own certificate, used to encrypt sharing connections (TLS) and to prove which
/// computer is which. It is made once, on first use, and kept in the data folder, encrypted for the
/// current Windows user (DPAPI), so other users and other computers cannot read the private key.
/// </summary>
public sealed class NodeIdentity : IDisposable
{
    private const string FileName = "node-identity.bin";

    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256 of the certificate, as 64 lowercase hex characters.</summary>
    public string Fingerprint { get; }

    private NodeIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        Fingerprint = FingerprintOf(certificate);
    }

    public static string FingerprintOf(X509Certificate certificate)
    {
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).ToLowerInvariant();
    }

    /// <summary>Loads the saved certificate, or makes and saves a new one.</summary>
    public static NodeIdentity LoadOrCreate(string folder, string peerId)
    {
        string file = Path.Combine(folder, FileName);
        try
        {
            if (File.Exists(file))
            {
                byte[] pfx = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
                return new NodeIdentity(Import(pfx));
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Damaged, or copied from another user or computer: make a new one below.
            // Computers that paired with the old one will be asked to pair again.
        }

        byte[] created = CreatePfx(peerId);
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(file, ProtectedData.Protect(created, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't save: use this one for this run only.
        }
        return new NodeIdentity(Import(created));
    }

    // A self-signed certificate. Nobody else has to sign it: computers trust each other by
    // pairing (comparing a code), not through a certificate company.
    private static byte[] CreatePfx(string peerId)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=Ventrail {peerId}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2") }, critical: false));   // server + client

        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        return certificate.Export(X509ContentType.Pfx);
    }

    // Windows' TLS needs the private key in a key container, not only in memory.
    private static X509Certificate2 Import(byte[] pfx)
    {
        return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    public void Dispose()
    {
        Certificate.Dispose();
    }
}
