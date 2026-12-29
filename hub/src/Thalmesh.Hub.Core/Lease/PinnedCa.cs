using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// Validates a peer hub's wss certificate against a pinned CA file only (never the OS trust store, never skipped):
/// the chain must end at one of the file's certificates and the name must match the URL's host.
/// </summary>
public sealed class PinnedCa
{
    private readonly X509Certificate2Collection roots = [];

    /// <summary>Loads the PEM CA certificates from the file.</summary>
    public PinnedCa(string caFile)
    {
        roots.ImportFromPemFile(caFile);
        if (roots.Count == 0)
        {
            throw new InvalidOperationException($"no CA certificate in {caFile}");
        }
    }

    /// <summary>A RemoteCertificateValidationCallback that accepts only a chain to the pinned CA with a matching name.</summary>
    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return false;
        }

        using var leaf = new X509Certificate2(certificate);
        using var pinned = new X509Chain();
        pinned.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        pinned.ChainPolicy.CustomTrustStore.AddRange(roots);
        pinned.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            foreach (var e in chain.ChainElements)
            {
                pinned.ChainPolicy.ExtraStore.Add(e.Certificate);
            }
        }

        return pinned.Build(leaf);
    }
}
