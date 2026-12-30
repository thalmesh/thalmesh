using Thalmesh.Agent.Receive;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Fakes;

/// <summary>Records what the receiver hands to LOCAL_IN; can refuse while Down.</summary>
internal sealed class FakeDelivery : ILocalDelivery
{
    public List<Body> Delivered { get; } = [];

    /// <summary>The signer key id handed over with each delivered Body.</summary>
    public List<string> SignerKeyIds { get; } = [];

    public bool Down { get; set; }

    /// <summary>When set, a delivery throws this (a crash or a broken connection).</summary>
    public Exception? Throw { get; set; }

    /// <summary>When set, deliveries beyond this many are refused.</summary>
    public int? AcceptOnly { get; set; }

    public Task<bool> DeliverAsync(string scope, string kind, string senderNode, string signerKeyId, string idHex, byte[] body, CancellationToken ct)
    {
        if (Throw is not null)
        {
            throw Throw;
        }

        if (Down || Delivered.Count >= AcceptOnly)
        {
            return Task.FromResult(false);
        }

        var parsed = Body.Parser.ParseFrom(body);
        Assert.Equal((scope, kind, senderNode, idHex), (parsed.Scope, parsed.Kind, parsed.Node, Convert.ToHexStringLower(parsed.EnvelopeId.Span)));
        Delivered.Add(parsed);
        SignerKeyIds.Add(signerKeyId);
        return Task.FromResult(true);
    }

    public List<ulong> Seqs => [.. Delivered.Select(b => b.Seq)];
}
