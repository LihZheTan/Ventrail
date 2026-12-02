using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

/// <summary>
/// A bare-bones client for Ventrail's TCP port, for protocol tests: it sets up the same mutual TLS
/// as Ventrail, with a throwaway certificate (so it is never a paired computer), then reads and
/// writes raw lines.
/// </summary>
sealed class TlsTestClient : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly X509Certificate2 _certificate = Throwaway();
    private SslStream? _ssl;
    private StreamReader? _reader;

    public static async Task<TlsTestClient> ConnectAsync(int port)
    {
        var client = new TlsTestClient();
        await client._tcp.ConnectAsync(IPAddress.Loopback, port);
        client._ssl = new SslStream(client._tcp.GetStream(), false);
        await client._ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "ventrail",
            ClientCertificates = new X509CertificateCollection { client._certificate },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => client._certificate,
            RemoteCertificateValidationCallback = (_, cert, _, _) => cert != null,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        }).WaitAsync(TimeSpan.FromSeconds(10));
        client._reader = new StreamReader(client._ssl, Encoding.UTF8);
        return client;
    }

    public X509Certificate? ServerCertificate => _ssl?.RemoteCertificate;

    public async Task<string?> ReadLineAsync()
    {
        return await _reader!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async Task WriteLineAsync(string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        await _ssl!.WriteAsync(bytes);
        await _ssl.FlushAsync();
    }

    private static X509Certificate2 Throwaway()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Ventrail test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    public void Dispose()
    {
        _reader?.Dispose();
        _ssl?.Dispose();
        _tcp.Dispose();
        _certificate.Dispose();
    }
}
