using Google.Protobuf;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Leases;

/// <summary>A hub's lease store without its rules: it keeps what is put, unless told otherwise.</summary>
internal sealed class FakeHubLeases : IHubLeases
{
    public Dictionary<string, SignedRecord> Stored { get; } = [];

    /// <summary>No hub answers.</summary>
    public bool Down { get; set; }

    /// <summary>The hub refuses every put with this reason.</summary>
    public string? Refuse { get; set; }

    /// <summary>The put is stored, but its reply and every later answer are lost.</summary>
    public bool GoesDownAfterPut { get; set; }

    /// <summary>The put is stored, but its reply is lost.</summary>
    public bool LosePutReply { get; set; }

    public int Puts { get; private set; }

    public Task<byte[]?> GetAsync(string role, CancellationToken ct) =>
        Task.FromResult(Down ? null : Stored.TryGetValue(role, out var record) ? record.ToByteArray() : (byte[]?)[]);

    public Task<PutResult?> PutAsync(SignedRecord lease, CancellationToken ct)
    {
        Puts++;
        if (Down)
        {
            return Task.FromResult<PutResult?>(null);
        }

        if (Refuse is not null)
        {
            return Task.FromResult<PutResult?>(new PutResult { Ok = false, Reason = Refuse });
        }

        Stored[LeaseRecord.Parser.ParseFrom(lease.Record).Role] = lease;
        Down = GoesDownAfterPut;
        return Task.FromResult(GoesDownAfterPut || LosePutReply ? null : new PutResult { Ok = true });
    }
}
