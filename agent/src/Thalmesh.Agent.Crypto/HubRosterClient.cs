using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The hub service's roster API on a scope's connection (contracts 3.3): paged get, put, and the watch subject.
/// Requests reach whichever hub the node's leaf is on; replies come back on the connection's _INBOX_ prefix.
/// </summary>
public sealed class HubRosterClient(INatsConnection connection, string scope, TimeSpan timeout) : IHubRoster
{
    private static readonly NatsRawSerializer<byte[]> Raw = NatsRawSerializer<byte[]>.Default;

    /// <summary>All current records of the scope, one chunk at a time as each arrives (<see cref="RosterPager"/>).</summary>
    public IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync(CancellationToken ct) => RosterPager.GetAsync(
        (after, token) => RequestAsync(Subjects.HubRosterGet(scope), new RosterGet { AfterRevision = after }.ToByteArray(), token),
        TimeProvider.System,
        ct);

    /// <summary>Submits a record; throws when the hub refuses it or does not answer.</summary>
    public async Task PutAsync(SignedRecord record, CancellationToken ct)
    {
        var result = PutResult.Parser.ParseFrom(await RequestAsync(Subjects.HubRosterPut(scope), record.ToByteArray(), ct));
        if (!result.Ok)
        {
            throw new InvalidDataException("hub refused the record: " + result.Reason);
        }
    }

    /// <summary>Each record the hub stores from now on.</summary>
    public async IAsyncEnumerable<SignedRecord> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var msg in connection.SubscribeAsync(Subjects.HubRosterWatch(scope), serializer: Raw, cancellationToken: ct))
        {
            SignedRecord? record = null;
            try
            {
                record = SignedRecord.Parser.ParseFrom(msg.Data ?? []);
            }
            catch (InvalidProtocolBufferException)
            {
                // Not a record; the copy verifies everything anyway.
            }

            if (record is not null)
            {
                yield return record;
            }
        }
    }

    private async Task<byte[]> RequestAsync(string subject, byte[] request, CancellationToken ct)
    {
        var reply = await connection.RequestAsync(subject, request, requestSerializer: Raw, replySerializer: Raw, replyOpts: new NatsSubOpts { Timeout = timeout }, cancellationToken: ct);
        return reply.Data ?? [];
    }
}
