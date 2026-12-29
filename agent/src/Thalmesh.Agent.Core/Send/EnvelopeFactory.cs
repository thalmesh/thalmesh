using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Messaging;
using Thalmesh.Messaging.Rules;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Send;

/// <summary>
/// Turns a local client's Body into a sealed envelope and its OUTBOX entry: validates what the client set, stamps
/// what the agent owns (envelope_id, node, seq, sent_at, scope), resolves the destination in that scope's roster
/// only, and seals to the recipient's current epoch key of that scope (contracts 1.7 scope binding, 2.2).
/// </summary>
public sealed class EnvelopeFactory(IRosters rosters, IEnvelopeCrypto crypto, SendCounter counter, TimeProvider clock, OutboxOptions? options = null)
{
    private readonly OutboxOptions opts = options ?? new OutboxOptions();

    /// <summary>Largest serialized client Body accepted: the 64 KiB bucket less room for stamps, signature and framing.</summary>
    public const int MaxBodyBytes = (64 * 1024) - 512;

    /// <summary>The entry to file and the reply to give, or a rejecting reply and no entry.</summary>
    public async Task<(OutboxEntry? Entry, SendReply Reply)> CreateAsync(SendRequest request, CancellationToken ct = default)
    {
        var roster = rosters.For(request.Scope);
        var reject = roster is null ? "unknown scope" : Validate(request);
        if (reject.Length > 0)
        {
            return (null, SendReply.Reject(reject));
        }

        var (recipient, key, why) = Address(roster!, request);
        if (recipient is null || key is null)
        {
            return (null, SendReply.Reject(why));
        }

        // The seq is reserved last, after every check that can refuse the Body, so a refusal leaves no gap.
        var body = request.Body.Clone();
        var seq = await counter.ReserveAsync(request.Scope, body.Lane, body.Unordered, ct);
        if (seq is null)
        {
            return (null, SendReply.Reject(body.Unordered ? "lane is ordered" : "lane is unordered"));
        }

        body.Seq = seq.Value;
        Stamp(body, request.Scope, roster!.Self);
        return SealEntry(body, recipient, key);
    }

    // Resolves the destination in the request scope's roster only, and enforces the scope binding of its key.
    private static (Recipient? Recipient, EpochPublicKey? Key, string Reject) Address(IScopeRoster roster, SendRequest request)
    {
        var (recipient, why) = Recipient.Resolve(roster, request.Body.Destination);
        if (recipient is null)
        {
            return (null, null, why);
        }

        var key = roster.CurrentEpochKey(recipient.Node.Id);
        if (key is null)
        {
            return (null, null, "no epoch key for destination");
        }

        if (key.Scope != request.Scope || key.NodeId != recipient.Node.Id || roster.Scope != request.Scope)
        {
            return (null, null, "scope policy");
        }

        return (recipient, key, string.Empty);
    }

    /// <summary>
    /// An end-to-end ack (kind ack, unordered lane "ack") for ids filed from node, sealed to node's current epoch
    /// key of scope. It is published directly, never filed in OUTBOX. Null when node has no mailbox or epoch key.
    /// </summary>
    public OutboxEntry? CreateAck(string scope, string node, IEnumerable<byte[]> ids)
    {
        var roster = rosters.For(scope);
        var to = roster?.Node(node);
        var key = to is null ? null : roster!.CurrentEpochKey(to.Id);
        if (to is null || key is null || key.Scope != scope || key.NodeId != to.Id)
        {
            return null;
        }

        var ack = new DeliveryAck();
        ack.EnvelopeIds.AddRange(ids.Select(ByteString.CopyFrom));
        var body = new Body
        {
            Kind = Kinds.Ack,
            Lane = "ack",
            Unordered = true,
            MessageClass = MessageClass.Ack,
            Destination = new Destination { Mailbox = to.Mailbox },
            Payload = ack.ToByteString(),
        };
        Stamp(body, scope, roster!.Self);
        return SealEntry(body, new Recipient(Subjects.NodeMailbox(scope, to.Mailbox), to.Id, to), key).Entry;
    }

    private string Validate(SendRequest request)
    {
        var body = request.Body;
        if (!body.EnvelopeId.IsEmpty || body.Seq != 0)
        {
            return "envelope_id and seq are assigned by the agent";
        }

        if (body.Kind != request.Kind || !Subjects.IsValidKind(body.Kind) || body.Kind == Kinds.Ack)
        {
            return "unknown kind";
        }

        if (body.CalculateSize() > MaxBodyBytes)
        {
            return "too large";
        }

        try
        {
            if (Kinds.Parse(body.Kind, body.Payload) is null)
            {
                return "unknown kind";
            }
        }
        catch (InvalidProtocolBufferException)
        {
            return "bad payload";
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (body.ExpiresAtUnixMs < 0 || (body.ExpiresAtUnixMs != 0 && body.ExpiresAtUnixMs <= now))
        {
            return "bad expiry";
        }

        return Tokens.IsValidName(body.Lane) ? string.Empty : "bad lane";
    }

    private void Stamp(Body body, string scope, string self)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        body.EnvelopeId = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(16));
        body.Scope = scope;
        body.Node = self;
        body.SentAtUnixMs = now;
        if (body.Once)
        {
            var onceDeadline = now + (long)opts.OnceLifetime.TotalMilliseconds;
            body.ExpiresAtUnixMs = body.ExpiresAtUnixMs == 0 ? onceDeadline : Math.Min(body.ExpiresAtUnixMs, onceDeadline);
        }
    }

    private (OutboxEntry? Entry, SendReply Reply) SealEntry(Body body, Recipient recipient, EpochPublicKey key)
    {
        var header = new RoutingHeader
        {
            SchemaMajor = 1,
            Scope = body.Scope,
            EnvelopeId = body.EnvelopeId,
            Once = body.Once,
            ExpiresAtUnixMs = RoundUpToMinute(body.ExpiresAtUnixMs),
        };
        Envelope envelope;
        try
        {
            envelope = crypto.Seal(new SealInput(body.Scope, body.ToByteArray(), header, [key]));
        }
        catch (SealTooLargeException)
        {
            return (null, SendReply.Reject("too large"));
        }
        catch (ArgumentException e)
        {
            return (null, SendReply.Reject("refused by the seal: " + e.Message));
        }

        var id = Convert.ToHexStringLower(body.EnvelopeId.Span);
        var entry = new OutboxEntry
        {
            Id = id,
            Scope = body.Scope,
            Subject = recipient.Subject,
            Lane = body.Lane,
            Seq = body.Seq,
            Kind = body.Kind,
            Envelope = envelope.ToByteArray(),
            AddressedTo = recipient.AddressedTo,
            EnqueuedAtMs = body.SentAtUnixMs,
            DeadlineMs = ReceiverRules.Deadline(body.SentAtUnixMs, body.ExpiresAtUnixMs),
            Once = body.Once,
        };
        return (entry, new SendReply(body.EnvelopeId.ToByteArray(), body.Seq, SendState.Queued, string.Empty));
    }

    private static long RoundUpToMinute(long ms) => ms <= 0 ? 0 : (ms + 59_999) / 60_000 * 60_000;
}
