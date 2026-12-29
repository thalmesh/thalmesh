using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Thalmesh.Hub.Config;

namespace Thalmesh.Hub.Tests.Nats;

/// <summary>A throwaway CA and a server certificate for 127.0.0.1 and localhost, written as PEM files to a temp dir.</summary>
internal sealed class TestCa : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("thalmesh-hub-ca-");

    public TestCa()
    {
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caReq = new CertificateRequest("CN=thalmesh test ca", caKey, HashAlgorithmName.SHA256);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var ca = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddDays(2));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = req.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(8));

        CaFile = Write("ca.pem", ca.ExportCertificatePem());
        Tls = new TlsSettings { Cert = Write("cert.pem", cert.ExportCertificatePem()), Key = Write("key.pem", key.ExportECPrivateKeyPem()) };
    }

    public string CaFile { get; }

    public TlsSettings Tls { get; }

    public void Dispose() => dir.Delete(recursive: true);

    private string Write(string name, string pem)
    {
        var path = Path.Combine(dir.FullName, name);
        File.WriteAllText(path, pem);
        return path;
    }
}
