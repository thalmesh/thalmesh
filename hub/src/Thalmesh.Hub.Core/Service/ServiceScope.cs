namespace Thalmesh.Hub.Service;

/// <summary>The hub service's credentials and trust anchor for one scope. Paths only, no secrets.</summary>
public sealed record ServiceScope
{
    /// <summary>The scope id.</summary>
    public required string Scope { get; init; }

    /// <summary>The seed file ("SU...", mode 0600) of the service user in the scope account.</summary>
    public required string SeedFile { get; init; }

    /// <summary>The seed file of the state user in the hub-only account &lt;scope&gt;-hub.</summary>
    public required string StateSeedFile { get; init; }

    /// <summary>The scope root's public key, SEC1 uncompressed, base64: the trust anchor every record chains to.</summary>
    public required string RootPublicKey { get; init; }

    /// <summary>
    /// Optional: a file holding a serialized RosterChunk of signed records (the ScopeRecord, the AdminRecords, the
    /// hubs' NodeRecords) stored at start after verification, so the first config has its admins and hubs.
    /// </summary>
    public string? BootstrapRecords { get; init; }

    /// <summary>
    /// Optional: the seed file of this hub's peer user (its NodeRecord's peer_nats_user), with which the hub service
    /// reaches the scope's other hubs over wss for the hub-role lease. Without it the lease loop does not run.
    /// </summary>
    public string? PeerSeedFile { get; init; }

    /// <summary>
    /// A PEM file with the CA certificates the other hubs' wss certificates must chain to (pinned; the OS trust store
    /// is never used). Required with <see cref="PeerSeedFile"/>: without it the lease loop does not start.
    /// </summary>
    public string? PeerCaFile { get; init; }
}
