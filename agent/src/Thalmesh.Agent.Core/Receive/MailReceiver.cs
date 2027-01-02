using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Messaging;
using Thalmesh.Messaging.Rules;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Receive;

/// <summary>
/// The receiving half of the node agent. For each message pulled from a mailbox it runs the receiver rules of
/// envelope.proto: 1-6 through the identity library's Open plus the subject checks, 7 expiry, 8 dedup by filing in
/// INBOX (a duplicate is acked again), 9 per-lane order with LANES floors and the gap wait, 10 unknown kinds filed
/// and acked but not delivered. A filed envelope goes to LOCAL_IN (in lane order) and is acked end to end. Acks
/// from others are applied to the outbox; any valid Body is its sender's sign of life.
/// </summary>
public sealed partial class MailReceiver(
    IRosters rosters,
    IEnvelopeCrypto crypto,
    InboxStore inbox,
    LaneStore lanes,
    ILocalDelivery delivery,
    AckBatcher acks,
    OutboxSender outbox,
    TimeProvider clock) : IMailHandler
{
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Totals since start.</summary>
    public ReceiverCounters Counters { get; } = new();

    /// <summary>
    /// Handles one mailbox message. Returns after the envelope is filed (or found to be a duplicate, an ack or
    /// dropped); the caller then acks the mailbox message. A storage error throws, and the caller leaves the
    /// message unacked so the hub delivers it again.
    /// </summary>
    public async Task<ReceiveOutcome> HandleAsync(string subject, byte[] data, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            var (body, signerKeyId, reject) = Check(subject, data);
            if (body is null)
            {
                Counters.Drop(reject);
                return ReceiveOutcome.Dropped;
            }

            if (body.Kind == Kinds.Ack)
            {
                await ApplyAckAsync(body, ct);
                return ReceiveOutcome.Ack;
            }

            await outbox.SignOfLifeAsync(body.Scope, body.Node, ct);
            try
            {
                return await FileAsync(body, signerKeyId, ct);
            }
            catch
            {
                // It may be filed and not delivered: INBOX may hold it although the answer to the create was lost.
                // The redelivery is only a duplicate, so take up from INBOX again what waits for LOCAL_IN.
                Forget();
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    // Rules 1-7 and the subject checks; returns the Body with the key that signed it, or the reason to drop it.
    private (Body? Body, string SignerKeyId, string Reject) Check(string subject, byte[] data)
    {
        var mail = MailSubject.Parse(subject);
        if (mail is null)
        {
            return Drop("bad subject");
        }

        Envelope envelope;
        try
        {
            envelope = Envelope.Parser.ParseFrom(data);
        }
        catch (Google.Protobuf.InvalidProtocolBufferException)
        {
            return Drop("malformed");
        }

        if (envelope.Header is null || envelope.Header.SchemaMajor != 1)
        {
            return Drop("schema");
        }

        var roster = rosters.For(mail.Scope);
        if (envelope.Header.Scope != mail.Scope || roster is null)
        {
            return Drop("scope");
        }

        var opened = crypto.Open(envelope, mail.Scope);
        if (opened.Body is null)
        {
            return Drop(opened.Reject);
        }

        var body = opened.Body;
        if (!Tokens.IsValidName(body.Lane))
        {
            return Drop("bad lane");
        }

        if (opened.SignerNode != body.Node)
        {
            return Drop("signer is not body.node");
        }

        if (!DestinationMatches(body.Destination, mail, roster))
        {
            return Drop("destination");
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return ReceiverRules.Expired(body.SentAtUnixMs, body.ExpiresAtUnixMs, now)
            ? Drop("expired")
            : (body, opened.SignerKeyId, string.Empty);
    }

    private static (Body? Body, string SignerKeyId, string Reject) Drop(string reason) => (null, string.Empty, reason);

    private static bool DestinationMatches(Destination? destination, MailSubject mail, IScopeRoster roster) => destination?.TargetCase switch
    {
        Destination.TargetOneofCase.Mailbox => mail.Mailbox is not null && destination.Mailbox == mail.Mailbox
            && roster.Node(roster.Self)?.Mailbox == mail.Mailbox,
        Destination.TargetOneofCase.Role => mail.Role is not null && destination.Role == mail.Role,
        _ => false,
    };

    private async Task ApplyAckAsync(Body body, CancellationToken ct)
    {
        DeliveryAck ack;
        try
        {
            ack = DeliveryAck.Parser.ParseFrom(body.Payload);
        }
        catch (Google.Protobuf.InvalidProtocolBufferException)
        {
            Counters.Drop("malformed ack");
            return;
        }

        Counters.Acks++;
        await outbox.AckAsync(body.Scope, body.Node, ack.EnvelopeIds.Select(id => Convert.ToHexStringLower(id.Span)), ct);
    }

    private async Task<ReceiveOutcome> FileAsync(Body body, string signerKeyId, CancellationToken ct)
    {
        var id = body.EnvelopeId.ToByteArray();
        var key = InboxStore.Key(body.Scope, body.Node, Convert.ToHexStringLower(id));
        if (await inbox.SeenAsync(key, ct))
        {
            return Duplicate(body, id);
        }

        var lane = body.Unordered ? null : await LaneAsync(body.Scope, body.Node, body.Lane, ct);
        if (lane is not null && (body.Seq <= lane.Tracker.Floor || lane.Waiting.ContainsKey(body.Seq)))
        {
            Counters.Drop(body.Seq <= lane.Tracker.Floor ? "below floor" : "seq reused");
            return ReceiveOutcome.Dropped;
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var record = new InboxRecord
        {
            FiledAtMs = now,
            Kind = body.Kind,
            Lane = body.Lane,
            Seq = body.Unordered ? 0 : body.Seq,
            DeadlineMs = ReceiverRules.Deadline(body.SentAtUnixMs, body.ExpiresAtUnixMs),
            SignerKeyId = signerKeyId,
            Body = body.ToByteArray(),
        };
        if (!await inbox.FileAsync(key, record, ct))
        {
            return Duplicate(body, id);
        }

        Counters.Filed++;
        await PlaceAsync(lane, key, record, now, ct);
        acks.Add(body.Scope, body.Node, id);
        return ReceiveOutcome.Filed;
    }

    private ReceiveOutcome Duplicate(Body body, byte[] id)
    {
        Counters.Duplicates++;
        acks.Add(body.Scope, body.Node, id);
        return ReceiveOutcome.Duplicate;
    }
}
