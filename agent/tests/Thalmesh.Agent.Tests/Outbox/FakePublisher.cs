using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>Records every publish; can fail the next n publishes, or always fail given ids.</summary>
internal sealed class FakePublisher : IEnvelopePublisher
{
    public List<(string Subject, string MsgId)> Calls { get; } = [];

    public List<string> Stored { get; } = [];

    public List<(string Subject, string MsgId, byte[] Envelope)> Sent { get; } = [];

    public int FailNext { get; set; }

    public HashSet<string> AlwaysFail { get; } = [];

    public HashSet<string> Final { get; } = [];

    public Task<PublishOutcome> PublishAsync(string subject, string msgId, byte[] envelope, CancellationToken ct)
    {
        Calls.Add((subject, msgId));
        if (Final.Contains(msgId))
        {
            return Task.FromResult(PublishOutcome.Final);
        }

        if (FailNext > 0 || AlwaysFail.Contains(msgId))
        {
            FailNext = Math.Max(0, FailNext - 1);
            return Task.FromResult(PublishOutcome.Failed);
        }

        Stored.Add(msgId);
        Sent.Add((subject, msgId, envelope));
        return Task.FromResult(PublishOutcome.Stored);
    }

    public int StoredOf(string id) => Stored.Count(s => s == id);

    public int CallsOf(string id) => Calls.Count(c => c.MsgId == id);
}
