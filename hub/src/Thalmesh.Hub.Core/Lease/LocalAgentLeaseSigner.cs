using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// Asks the host's node agent to sign a LeaseRecord: a request on local.v1.ctl.lease.sign in the node server's LOCAL
/// account, as the local user hub (reply prefix _INBOX_hub, the only inbox that user may use). The agent sets
/// renewed_at from its own clock and signs only leases for its own scope and node id and a role its NodeRecord
/// allows. The answer is checked like any record from a reply: exactly the lease asked for, signed by this hub
/// node's own identity key, with a renewed_at near this host's clock.
/// </summary>
public sealed class LocalAgentLeaseSigner : ILeaseSigner
{
    /// <summary>The local request subject (thalmesh-messaging subjects.yaml, local_ctl_lease_sign).</summary>
    public const string Subject = "local.v1.ctl.lease.sign";

    /// <summary>The reply prefix of the local user hub on the node server.</summary>
    public const string InboxPrefix = "_INBOX_hub";

    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);
    private readonly INatsConnection local;
    private readonly string scope;
    private readonly string node;
    private readonly Func<byte[]?> ownKey;
    private readonly IRecordVerifier verifier;
    private readonly TimeProvider clock;

    /// <summary>
    /// Creates a signer on a LOCAL-account connection to the host's node server. ownKey gives this hub node's identity
    /// key (SEC1 point) from its valid NodeRecord, or null while there is none.
    /// </summary>
    public LocalAgentLeaseSigner(INatsConnection local, string scope, string node, Func<byte[]?> ownKey, IRecordVerifier verifier, TimeProvider clock)
    {
        this.local = local;
        this.scope = scope;
        this.node = node;
        this.ownKey = ownKey;
        this.verifier = verifier;
        this.clock = clock;
    }

    /// <inheritdoc />
    public async Task<SignedRecord> SignAsync(string role, ulong epoch, CancellationToken ct = default)
    {
        var key = ownKey() ?? throw new InvalidOperationException("this hub node has no valid NodeRecord to check the signature against");
        var request = new LeaseRecord { Scope = scope, Role = role, HolderNode = node, Epoch = epoch };
        var reply = await local.RequestAsync<byte[], byte[]>(
            Subject,
            request.ToByteArray(),
            replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(5) },
            cancellationToken: ct);
        var signed = Parse(reply.Data);
        var lease = signed?.Type == RecordType.Lease ? LeaseRecord.Parser.ParseFrom(signed.Record) : null;
        if (signed is null || lease is null || lease.Scope != scope || lease.Role != role || lease.HolderNode != node || lease.Epoch != epoch)
        {
            throw new InvalidOperationException("the agent did not sign the lease that was asked for");
        }

        if (!verifier.SignedBy(signed, key))
        {
            throw new InvalidOperationException("the lease is not signed by this hub node's identity key");
        }

        var renewed = DateTimeOffset.FromUnixTimeMilliseconds(lease.RenewedAtUnixMs);
        if ((renewed - clock.GetUtcNow()).Duration() > Skew)
        {
            throw new InvalidOperationException("the lease's renewed_at is not near this host's clock");
        }

        return signed;
    }

    private static SignedRecord? Parse(byte[]? data)
    {
        try
        {
            return data is { Length: > 0 } ? SignedRecord.Parser.ParseFrom(data) : null;
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }
}
