namespace Thalmesh.Hub.Config;

/// <summary>The server's certificate and key. Wave 1 does no client-certificate verification; nkeys authenticate.</summary>
public sealed record TlsSettings
{
    /// <summary>The certificate file.</summary>
    public required string Cert { get; init; }

    /// <summary>The private key file.</summary>
    public required string Key { get; init; }
}
