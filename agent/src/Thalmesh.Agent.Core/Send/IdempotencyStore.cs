using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Send;

/// <summary>
/// The OUTBOX_IDEM bucket: "&lt;scope&gt;.&lt;hex sha256(idempotency key)&gt;" → envelope_id (16 bytes) and seq
/// (8 bytes, big endian) of the first request with that key. The bucket's max age (7 days) ages keys out.
/// </summary>
public sealed class IdempotencyStore(IKvBucket bucket)
{
    /// <summary>The first result for this key hash, or null.</summary>
    public async Task<SendReply?> GetAsync(string scope, string hash, CancellationToken ct = default)
    {
        var entry = await bucket.GetAsync(Key(scope, hash), ct);
        if (entry is null || entry.Value.Length != 24)
        {
            return null;
        }

        return new SendReply(entry.Value[..16], BinaryPrimitives.ReadUInt64BigEndian(entry.Value.AsSpan(16)), SendState.Queued, string.Empty);
    }

    /// <summary>Remembers the result of the first request with this key hash.</summary>
    public Task PutAsync(string scope, string hash, SendReply reply, CancellationToken ct = default)
    {
        var value = new byte[24];
        reply.EnvelopeId.CopyTo(value, 0);
        BinaryPrimitives.WriteUInt64BigEndian(value.AsSpan(16), reply.Seq);
        return bucket.PutAsync(Key(scope, hash), value, ct);
    }

    /// <summary>Remembers a key hash for this envelope when nothing is remembered for it yet.</summary>
    public async Task KeepAsync(string scope, string hash, byte[] envelopeId, ulong seq, CancellationToken ct = default)
    {
        if (await GetAsync(scope, hash, ct) is null)
        {
            await PutAsync(scope, hash, new SendReply(envelopeId, seq, SendState.Queued, string.Empty), ct);
        }
    }

    /// <summary>Forgets a key hash, but only while it still names this envelope.</summary>
    public async Task ForgetAsync(string scope, string hash, byte[] envelopeId, CancellationToken ct = default)
    {
        if (await GetAsync(scope, hash, ct) is { } held && held.EnvelopeId.AsSpan().SequenceEqual(envelopeId))
        {
            await bucket.DeleteAsync(Key(scope, hash), ct);
        }
    }

    /// <summary>Lowercase hex SHA-256 of an idempotency key.</summary>
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>The bucket key of a key hash.</summary>
    public static string Key(string scope, string hash) => scope + "." + hash;
}
